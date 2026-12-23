using System.Net;
using System.Text;
using QuickClip.Engine;

/// <summary>Checks sharing with generated video, against a pretend host on this PC.</summary>
internal static class LinkTest
{
    public static async Task<int> Run(string folder)
    {
        var failed = 0;
        void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "pass" : "FAIL")}  {what}"); if (!ok) failed++; }
        Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "Secret Game 2026.mp4");
        var small = Path.Combine(folder, "small.mp4");
        await Ffmpeg.RunAsync(["-f", "lavfi", "-i", "testsrc2=s=5120x1440:r=120:d=6", "-f", "lavfi", "-i", "sine=440:d=6", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-metadata", "title=SECRET", "-shortest", source], TimeSpan.FromMinutes(1));
        await ClipLink.ShrinkAsync(source, 1, 3.5, small, default);
        var (_, info) = await Ffmpeg.RunAsync(["-i", small, "-c", "copy", "-f", "null", "-"], TimeSpan.FromSeconds(20));
        Console.WriteLine($"      {new FileInfo(small).Length / 1024} KB, {Mp4.ReadLength(small):0.00}s");
        Check("length kept", Math.Abs((Mp4.ReadLength(small) ?? 0) - 3.5) < 0.05);
        Check("ultrawide fits 2560 wide, H.264, 60 fps", info.Contains("2560x720") && info.Contains("Video: h264") && info.Contains("60 fps"));
        Check("no hidden details", !info.Contains("SECRET"));
        Check("starts playing before it's fully loaded", Encoding.Latin1.GetString(File.ReadAllBytes(small), 0, 64).Contains("moov"));

        Check("only host links accepted", ClipLink.IsVideoLink("https://litter.catbox.moe/ab12cd.mp4") && ClipLink.IsVideoLink("https://files.catbox.moe/ab12cd.mp4")
            && new[] { "http://files.catbox.moe/a.mp4", "https://evilcatbox.moe/a.mp4", "https://evil.com/a.mp4", "https://files.catbox.moe/a.exe", "Error", "", "https://files.catbox.moe/a.mp4\nx" }.All(x => !ClipLink.IsVideoLink(x)));

        // Only looks, uploads nothing.
        Check("real host: missing video noticed", !await ClipLink.StillWorksAsync("https://files.catbox.moe/this-file-does-not-exist-0000.mp4"));
        if (Environment.GetEnvironmentVariable("QUICKCLIP_TEST_LINK") is { } live) Check("real host: working link kept", await ClipLink.StillWorksAsync(live));

        using var host = new HttpListener();
        host.Prefixes.Add("http://localhost:48731/");
        host.Start();
        (int Status, string Text) reply = (200, "https://files.catbox.moe/ab12cd.mp4");
        var received = "";
        _ = Task.Run(async () =>
        {
            while (host.IsListening)
            {
                var c = await host.GetContextAsync();
                using var m = new MemoryStream();
                await c.Request.InputStream.CopyToAsync(m);
                received = c.Request.RawUrl + "\n" + Encoding.Latin1.GetString(m.ToArray());
                c.Response.StatusCode = reply.Status;
                c.Response.Close(Encoding.UTF8.GetBytes(reply.Text), false);
            }
        });
        ClipLink.Host = new Uri("http://localhost:48731/api");
        async Task<string> Try(string account, CancellationToken ct = default)
        {
            try { return await ClipLink.UploadAsync(small, account, null, ct); }
            catch (ClipException e) { return "told: " + e.Message; }
            catch (OperationCanceledException) { return "cancelled"; }
        }
        Check("upload", await Try("") == reply.Text && received.StartsWith("/api") && received.Contains("\r\nfileupload\r\n") && !received.Contains("userhash"));
        Check("whole video sent", received.Contains(Encoding.Latin1.GetString(File.ReadAllBytes(small))));
        Check("file name stays private", received.Contains("clip.mp4") && !received.Contains("Secret") && !received.Contains("small"));
        Check("with account", await Try("hash123") == reply.Text && received.Contains("name=userhash") && received.Contains("\r\nhash123\r\n"));
        reply = (200, "Files successfully deleted.");
        Check("take links down", await ClipLink.DeleteAsync(["https://files.catbox.moe/a1.mp4", "https://files.catbox.moe/b2.mp4"], "hash123") && received.Contains("\r\ndeletefiles\r\n") && received.Contains("\r\na1.mp4 b2.mp4\r\n"));
        reply = (404, ""); Check("dead link noticed", !await ClipLink.StillWorksAsync("http://localhost:48731/a.mp4"));
        reply = (200, "<html>not found</html>"); Check("missing video dressed up as OK noticed", !await ClipLink.StillWorksAsync("http://localhost:48731/a.mp4"));
        reply = (503, ""); Check("host trouble keeps the link", await ClipLink.StillWorksAsync("http://localhost:48731/a.mp4"));
        reply = (200, "\0\0\0 ftypisom...."); Check("working link kept", await ClipLink.StillWorksAsync("http://localhost:48731/a.mp4"));
        reply = (200, "https://evil.example/x.mp4"); Check("strange answer refused", (await Try("")).StartsWith("told"));
        reply = (413, "too big"); Check("too big explained", (await Try("")).Contains("too big"));
        reply = (500, "oops"); Check("host trouble explained", (await Try("")).StartsWith("told"));
        Check("cancel works", await Try("", new CancellationToken(true)) == "cancelled");
        host.Stop();
        Check("offline keeps the link", await ClipLink.StillWorksAsync("http://localhost:48731/a.mp4"));
        Check("offline explained", (await Try("")).Contains("Couldn't reach"));
        var file = Path.Combine(folder, "links.json");
        File.Delete(file);
        new LinkStore(file).Add("a.mp4|10", new SavedLink("https://files.catbox.moe/1.mp4", 0, 10, false));
        new LinkStore(file).Add("a.mp4|10", new SavedLink("https://files.catbox.moe/2.mp4", 2, 5, true));
        var store = new LinkStore(file);
        Check("links remembered per part of a clip", store.Find("a.mp4|10", 0, 10.02)?.Url.EndsWith("1.mp4") == true && store.Find("a.mp4|10", 2, 5)?.CanDelete == true && store.Find("a.mp4|10", 3, 5) == null && store.Find("a.mp4|11", 0, 10) == null);
        store.Remove("a.mp4|10");
        Check("forgotten after delete", new LinkStore(file).For("a.mp4|10").Count == 0);
        Check("account stored encrypted", Secret.Unprotect(Secret.Protect("hash123")) == "hash123" && !Secret.Protect("hash123").Contains("hash123") && Secret.Unprotect("junk") == "");
        Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
        return failed;
    }
}
