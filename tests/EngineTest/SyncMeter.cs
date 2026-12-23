using System.Diagnostics;
using QuickClip.Engine;

/// <summary>Finds the flashes and beeps in a saved test clip and reports how far apart they are.</summary>
internal static class SyncMeter
{
    public static int Measure(string clip, List<double> shown)
    {
        // Brightness of the corner square, per frame, at a steady 60 a second.
        var video = Decode(clip, "-map", "0:v", "-vf", "fps=60,crop=iw/32:ih/16:iw/64:0,scale=1:1:flags=area,format=gray", "-f", "rawvideo");
        var flashes = Enumerable.Range(1, video.Length - 1).Where(n => video[n] > 128 && video[n - 1] <= 128).Select(n => n / 60.0).ToList();

        // Strength of the 15 kHz tone (too high for music to get in the way) in 5 ms steps.
        var raw = Decode(clip, "-map", "0:a", "-ac", "1", "-ar", "48000", "-f", "s16le");
        const int step = 240;
        var beeps = new List<double>();
        var before = 0.0;
        for (var b = 0; b < raw.Length / 2 / step; b++)
        {
            double re = 0, im = 0;
            for (var i = 0; i < step; i++)
            {
                var s = BitConverter.ToInt16(raw, (b * step + i) * 2);
                var w = 2 * Math.PI * i * 15 / 48;
                re += s * Math.Cos(w);
                im += s * Math.Sin(w);
            }
            var tone = Math.Sqrt(re * re + im * im) * 2 / step;
            if (tone > 400 && before <= 400 && (beeps.Count == 0 || b * 0.005 - beeps[^1] > 0.5)) beeps.Add(b * 0.005);
            before = tone;
        }

        Console.WriteLine($"{video.Length} frames, {raw.Length / 96000.0:0.00}s sound, flashes at [{List(flashes)}], beeps at [{List(beeps)}]");
        if (flashes.Count < 3 || beeps.Count < 3) { Console.WriteLine("FAIL: flashes or beeps missing"); return 1; }
        // Compare both with the moment the square was really drawn. Windows itself takes 50-150 ms to start a sound.
        var picture = shown.Select(s => flashes.Select(f => f - s).MinBy(Math.Abs)).ToList();
        var gaps = shown.Select(s => beeps.Select(b => b - s).MinBy(Math.Abs)).ToList();
        Console.WriteLine("Picture after draw call: " + string.Join(" ", picture.Select(g => (g * 1000).ToString("0") + "ms")));
        Console.WriteLine("Sound after play call: " + string.Join(" ", gaps.Select(g => (g * 1000).ToString("0") + "ms")));
        var ok = picture.All(g => g is > -0.04 and < 0.06) && gaps.All(g => g is > -0.02 and < 0.2);
        Console.WriteLine(ok ? "pass" : "FAIL");
        return ok ? 0 : 1;
    }

    private static string List(IEnumerable<double> times) => string.Join(" ", times.Select(t => t.ToString("0.000")));

    private static byte[] Decode(string clip, params string[] args)
    {
        var info = new ProcessStartInfo(AppPaths.Ffmpeg) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in (string[])["-v", "error", "-i", clip, .. args, "-"]) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        using var m = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(m);
        p.WaitForExit();
        return m.ToArray();
    }
}
