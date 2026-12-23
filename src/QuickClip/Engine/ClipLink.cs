using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace QuickClip.Engine;

/// <summary>Turns part of a clip into a link that plays inside Discord.</summary>
public static class ClipLink
{
    // Small enough for Discord to show as a player and for slow connections to upload.
    private const double TargetMegabits = 45 * 8;

    // Keeps files until nobody has opened them for 2 years. Files uploaded with an account can be deleted again.
    public static Uri Host { get; set; } = new("https://catbox.moe/user/api.php");

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("QuickClip", "1"));
        return http;
    }

    /// <summary>Makes a Discord-friendly copy: H.264, at most 1080p, about 45 MB at most, and with no hidden details about the PC.</summary>
    public static async Task ShrinkAsync(string clip, double start, double length, string output, CancellationToken ct)
    {
        var kbps = (int)Math.Clamp(TargetMegabits * 1000 / Math.Max(1, length) - 160, 500, 8000);
        var height = kbps >= 3000 ? 1080 : 720;
        var width = height * 64 / 27; // room for ultrawide screens
        string N(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);
        var (code, error) = await Ffmpeg.RunAsync(
        [
            "-loglevel", "error", "-ss", N(start), "-i", clip, "-t", N(length), "-map", "0:v:0", "-map", "0:a:0?", "-map_metadata", "-1",
            "-vf", $"scale=w='min(iw,{width})':h='min(ih,{height})':force_original_aspect_ratio=decrease:force_divisible_by=2,fps='min(source_fps,60)'",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-maxrate", $"{kbps}k", "-bufsize", $"{kbps}k", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", "-f", "mp4", output,
        ], TimeSpan.FromMinutes(20), ct);
        if (code == 0) return;
        Log.Write($"Preparing a clip for sharing failed: {error}");
        throw new ClipException("The clip could not be prepared. See the log for details.");
    }

    /// <summary>Uploads the file and returns its address. <paramref name="progress"/> goes from 0 to 1.</summary>
    public static async Task<string> UploadAsync(string file, string account, IProgress<double>? progress, CancellationToken ct)
    {
        try
        {
            await using var stream = File.OpenRead(file);
            using var form = new MultipartFormDataContent { { new StringContent("fileupload"), "reqtype" } };
            if (account != "") form.Add(new StringContent(account), "userhash");
            var video = new ProgressContent(stream, progress);
            video.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            form.Add(video, "fileToUpload", "clip.mp4"); // never the real name: it holds the game and the time

            using var response = await Http.PostAsync(Host, form, ct);
            var text = (await response.Content.ReadAsStringAsync(ct)).Trim();
            if (response.IsSuccessStatusCode && IsVideoLink(text)) return text;

            Log.Write($"Upload refused ({(int)response.StatusCode}): {(text.Length > 200 ? text[..200] : text)}");
            throw new ClipException(response.StatusCode switch
            {
                HttpStatusCode.RequestEntityTooLarge => "The clip is too big for the video host. Trim it and try again.",
                HttpStatusCode.TooManyRequests => "Too many uploads right now. Try again in a few minutes.",
                _ => "The video host didn't accept the clip. Try again later.",
            });
        }
        catch (HttpRequestException e)
        {
            Log.Write($"Upload failed: {e.Message}");
            throw new ClipException("Couldn't reach the video host. Check your internet. Some internet providers block it.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ClipException("The upload took too long. Trim the clip and try again.");
        }
    }

    /// <summary>Takes videos off the host. Only works for uploads made with this account.</summary>
    public static async Task<bool> DeleteAsync(IReadOnlyList<string> links, string account)
    {
        try
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent("deletefiles"), "reqtype" },
                { new StringContent(account), "userhash" },
                { new StringContent(string.Join(' ', links.Select(l => new Uri(l).Segments[^1]))), "files" },
            };
            using var response = await Http.PostAsync(Host, form);
            var answer = (await response.Content.ReadAsStringAsync()).Trim();
            if (response.IsSuccessStatusCode && answer.Contains("success", StringComparison.OrdinalIgnoreCase)) return true;
            // Unclear answer: see for ourselves.
            if ((await Task.WhenAll(links.Select(StillWorksAsync))).All(works => !works)) return true;
            Log.Write($"Taking a link down failed ({(int)response.StatusCode}): {(answer.Length > 200 ? answer[..200] : answer)}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Log.Write($"Taking a link down failed: {e.Message}"); }
        return false;
    }

    /// <summary>
    /// False only if the video is gone. When offline, the link gets the benefit of the doubt.
    /// Catbox answers "OK, video" with a web page for missing files, so this looks at the first bytes instead.
    /// </summary>
    public static async Task<bool> StillWorksAsync(string link)
    {
        try
        {
            using var timeout = new CancellationTokenSource(4000);
            using var request = new HttpRequestMessage(HttpMethod.Get, link) { Headers = { Range = new RangeHeaderValue(0, 11) } };
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return false;
            if (!response.IsSuccessStatusCode) return true; // trouble at the host, not a missing video
            var start = new byte[12];
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            var n = await body.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, timeout.Token);
            return n == start.Length && start.AsSpan(4, 4).SequenceEqual("ftyp"u8);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { return true; }
    }

    /// <summary>Only a real video address from the host may end up on the clipboard, whatever the server answers.</summary>
    public static bool IsVideoLink(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.EndsWith(".catbox.moe", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && uri.Query == "";

    private sealed class ProgressContent(Stream source, IProgress<double>? progress) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context) => CopyAsync(target, default);
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context, CancellationToken ct) => CopyAsync(target, ct);

        private async Task CopyAsync(Stream target, CancellationToken ct)
        {
            var buffer = new byte[64 * 1024];
            long sent = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, n), ct);
                sent += n;
                progress?.Report((double)sent / source.Length);
            }
        }

        protected override bool TryComputeLength(out long length) { length = source.Length; return true; }
    }
}
