using System.Globalization;

namespace QuickClip.Engine;

/// <summary>One complete way of recording the screen: how to grab it, how to encode it, and at what size.</summary>
public sealed record CapturePlan(string Name, bool IsSoftware, int Width, int Height, int Fps, string[] Args)
{
    /// <summary>Prints the wall-clock time of the first frame, which is how sound gets lined up with video.</summary>
    private const string StampFirstFrame = "setpts='PTS-STARTPTS+0*if(eq(N,0),print(time(0)),0)'";

    private enum Grab { DuplicationGpu, GraphicsCaptureGpu, DuplicationCpu, GraphicsCaptureCpu, Gdi }

    /// <summary>
    /// Every way that could work on this PC, best first. Nothing here is trusted: the recorder test-runs
    /// each plan and keeps the first that really produces video, so an unusual PC just lands further down.
    /// </summary>
    public static List<CapturePlan> Candidates(Settings s, DisplayInfo d, IReadOnlyList<GpuVendor> vendors)
    {
        var plans = new List<CapturePlan>();
        var fps = Math.Min(s.Fps, Math.Max(d.RefreshRate, 30));

        // Not every graphics card can do HEVC, so H.264 follows as a fallback.
        VideoCodec[] codecs = s.Codec == VideoCodec.Hevc ? [VideoCodec.Hevc, VideoCodec.H264] : [VideoCodec.H264];

        if (!s.ForceCpuEncoding)
        {
            foreach (var codec in codecs)
            {
                var (w, h) = TargetSize(d, s.MaxHeight, codec);
                var resize = w != d.Width || h != d.Height;

                // 1. The picture never leaves the graphics card: almost no effect on the game.
                if (GpuEncoder(d.Vendor) is { } own)
                {
                    if (!resize && !d.IsRotated) plans.Add(Build(Grab.DuplicationGpu, own, codec, s, d, w, h, fps));
                    plans.Add(Build(Grab.GraphicsCaptureGpu, own, codec, s, d, w, h, fps));
                }

                // 2. Copied through normal memory: works when the screen and the encoder are on different cards.
                var encoders = vendors.OrderBy(v => v == d.Vendor ? 0 : 1).Select(GpuEncoder).OfType<string>().Append("mf");
                foreach (var enc in encoders)
                {
                    if (!d.IsRotated) plans.Add(Build(Grab.DuplicationCpu, enc, codec, s, d, w, h, fps));
                    plans.Add(Build(Grab.GraphicsCaptureCpu, enc, codec, s, d, w, h, fps));
                }
            }
        }

        // 3. No usable graphics card: the processor does it, easing off until it can keep up.
        (int MaxHeight, int Fps, string Preset)[] steps =
        [
            (Smaller(s.MaxHeight, 1080), Math.Min(fps, 60), "veryfast"),
            (Smaller(s.MaxHeight, 1080), Math.Min(fps, 60), "ultrafast"),
            (Smaller(s.MaxHeight, 720), Math.Min(fps, 30), "ultrafast"),
            (Smaller(s.MaxHeight, 480), Math.Min(fps, 30), "ultrafast"),
        ];
        foreach (var step in steps)
        {
            var (w, h) = TargetSize(d, step.MaxHeight, VideoCodec.H264);
            if (!d.IsRotated) plans.Add(Build(Grab.DuplicationCpu, step.Preset, VideoCodec.H264, s, d, w, h, step.Fps));
            plans.Add(Build(Grab.GraphicsCaptureCpu, step.Preset, VideoCodec.H264, s, d, w, h, step.Fps));
            plans.Add(Build(Grab.Gdi, step.Preset, VideoCodec.H264, s, d, w, h, step.Fps));
        }
        return plans;
    }

    private static int Smaller(int a, int b) => a == 0 ? b : Math.Min(a, b);

    private static string? GpuEncoder(GpuVendor v) => v switch
    {
        GpuVendor.Nvidia => "nvenc",
        GpuVendor.Amd => "amf",
        GpuVendor.Intel => "qsv",
        _ => null,
    };

    /// <summary>Hardware H.264 stops at 4096 pixels, so ultrawide and 5K+ screens have to be scaled down.</summary>
    public static (int W, int H) TargetSize(DisplayInfo d, int maxHeight, VideoCodec codec)
    {
        double limit = codec == VideoCodec.Hevc ? 8192 : 4096;
        var scale = Math.Min(1.0, Math.Min(limit / d.Width, limit / d.Height));
        if (maxHeight > 0)
        {
            // "1080p" on a portrait screen means 1080 wide.
            scale = Math.Min(scale, (double)maxHeight / Math.Min(d.Width, d.Height));
        }
        return (Even(d.Width * scale), Even(d.Height * scale));
        static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2, MidpointRounding.ToZero) * 2);
    }

    private static CapturePlan Build(Grab grab, string encoder, VideoCodec codec, Settings s, DisplayInfo d, int w, int h, int fps)
    {
        var args = new List<string>();
        var resize = w != d.Width || h != d.Height;
        var onGpu = grab is Grab.DuplicationGpu or Grab.GraphicsCaptureGpu;
        string source;

        switch (grab)
        {
            case Grab.DuplicationGpu or Grab.DuplicationCpu:
                args.AddRange(["-init_hw_device", $"d3d11va=cap:{d.AdapterIndex}", "-filter_hw_device", "cap"]);
                source = $"ddagrab={d.OutputIndex}:framerate={fps}";
                break;
            case Grab.GraphicsCaptureGpu or Grab.GraphicsCaptureCpu:
                source = $"gfxcapture=hmonitor={(ulong)d.Monitor}:max_framerate={fps}";
                if (resize) source += $":width={w}:height={h}:resize_mode=scale";
                break;
            default:
                args.AddRange(["-f", "gdigrab", "-framerate", $"{fps}",
                    "-offset_x", $"{d.X}", "-offset_y", $"{d.Y}", "-video_size", $"{d.Width}x{d.Height}", "-i", "desktop"]);
                source = "[0:v]null";
                break;
        }

        var filter = $"{source},{StampFirstFrame}";
        if (onGpu)
        {
            if (encoder == "qsv") filter += ",hwmap=derive_device=qsv,format=qsv,vpp_qsv=format=nv12";
        }
        else
        {
            if (grab != Grab.Gdi) filter += ",hwdownload,format=bgra";
            var size = grab == Grab.GraphicsCaptureCpu ? "" : $"{w}:{h}:";
            filter += $",scale={size}flags=fast_bilinear:out_color_matrix=bt709:out_range=tv,format=nv12";
        }

        args.AddRange(["-filter_complex", filter + "[v]", "-map", "[v]", "-fps_mode", "cfr", "-r", $"{fps}"]);
        args.AddRange(EncoderArgs(encoder, codec, s.Quality, w, h, fps));
        args.AddRange(["-g", $"{fps}", "-bf", "0"]); // a full frame each second, so clips can start on any second
        if (!onGpu)
            args.AddRange(["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv"]);

        var software = encoder is "veryfast" or "ultrafast";
        var name = $"{grab} + {(software ? $"x264 {encoder}" : $"{(codec == VideoCodec.Hevc ? "HEVC" : "H.264")} {encoder}")} {w}x{h}@{fps}";
        return new CapturePlan(name, software, w, h, fps, [.. args]);
    }

    private static string[] EncoderArgs(string encoder, VideoCodec codec, Quality q, int w, int h, int fps)
    {
        var bitsPerPixel = q switch { Quality.Small => 0.045, Quality.High => 0.13, _ => 0.08 };
        if (codec == VideoCodec.Hevc) bitsPerPixel *= 0.7;
        // Bits needed grow slower than the frame rate, since neighbouring frames get more alike.
        var pixelRate = (double)w * h * (fps <= 60 ? fps : 60 + (fps - 60) * 0.5);
        var kbps = (int)Math.Clamp(pixelRate * bitsPerPixel / 1000, 2_000, 100_000);
        string[] rate = ["-b:v", $"{kbps}k", "-maxrate", $"{kbps * 3 / 2}k", "-bufsize", $"{kbps * 2}k"];
        var name = codec == VideoCodec.Hevc ? "hevc" : "h264";
        var crf = (q switch { Quality.Small => 27, Quality.High => 19, _ => 23 }).ToString(CultureInfo.InvariantCulture);

        return encoder switch
        {
            "nvenc" => ["-c:v", $"{name}_nvenc", "-preset", "p4", "-rc", "vbr", .. rate],
            "amf" => ["-c:v", $"{name}_amf", "-quality", "balanced", "-rc", "vbr_peak", .. rate],
            "qsv" => ["-c:v", $"{name}_qsv", "-preset", "veryfast", .. rate],
            "mf" => ["-c:v", $"{name}_mf", "-hw_encoding", "1", .. rate],
            _ => ["-c:v", "libx264", "-preset", encoder, "-crf", crf, "-maxrate", $"{kbps * 3 / 2}k", "-bufsize", $"{kbps * 2}k"],
        };
    }
}
