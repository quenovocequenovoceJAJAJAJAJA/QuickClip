using System.Diagnostics;
using System.Globalization;
using System.Media;
using System.Text;
using QuickClip.Engine;

// EngineTest plans <ffmpeg>              try every way of recording on this PC
// EngineTest sync  <ffmpeg> <out folder> record a flash + very high beep, save a clip, measure how well they line up
// EngineTest link  <ffmpeg> <out folder> check sharing against a pretend host
// EngineTest unit                        checks that need no screen
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE"); // decimal commas must not break FFmpeg arguments
Console.OutputEncoding = Encoding.UTF8;
var mode = args.ElementAtOrDefault(0);
if (args.Length > 1) AppPaths.Ffmpeg = args[1];
Log.UseFile(Path.Combine(Path.GetTempPath(), "QuickClipTest", "log.txt"));

switch (mode)
{
    case "plans": return await Plans();
    case "sync": return await Sync(args[2], args.Contains("--hevc"), args.Contains("--cpu"));
    case "link": return await LinkTest.Run(args[2]);
    case "unit": return Unit();
    default: Console.WriteLine("plans | sync | unit"); return 2;
}

async Task<int> Plans()
{
    var (displays, vendors) = Displays.Query();
    Console.WriteLine($"Cards: {string.Join(", ", vendors)}");
    foreach (var d in displays) Console.WriteLine($"{d.Label}  on {d.AdapterName}, output {d.AdapterIndex}/{d.OutputIndex}");
    var worked = 0;
    foreach (var d in displays)
    {
        Console.WriteLine($"--- {d.Label}");
        foreach (var plan in CapturePlan.Candidates(new Settings { Codec = VideoCodec.Hevc }, d, vendors).Where(p => p.Name.StartsWith(args.ElementAtOrDefault(2) ?? "")))
        {
            var r = await Recorder.TestAsync(plan);
            if (r == "ok") worked++;
            Console.WriteLine($"{plan.Name,-58} {r}");
        }
    }
    return worked > 0 ? 0 : 1;
}

async Task<int> Sync(string output, bool hevc, bool cpu)
{
    var settings = new Settings { ClipSeconds = 10, ClipsFolder = output, ForceCpuEncoding = cpu, Codec = hevc ? VideoCodec.Hevc : VideoCodec.H264, Display = args.SkipWhile(a => a != "--display").Skip(1).FirstOrDefault() ?? "" };
    using var recorder = new Recorder(settings);
    var waited = Stopwatch.StartNew();
    while (recorder.State != RecorderState.Recording && waited.Elapsed.TotalSeconds < 60) await Task.Delay(100);
    Console.WriteLine($"Recording after {waited.Elapsed.TotalSeconds:0.0}s with {recorder.Plan?.Name}");

    var (displays, _) = Displays.Query();
    var d = Displays.Pick(displays, settings.Display)!;
    var shown = new List<double>();
    var ui = new Thread(() =>
    {
        // Small black square that turns white exactly when the beep is started.
        using var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, TopMost = true, ShowInTaskbar = false,
            BackColor = Color.Black, Bounds = new Rectangle(d.X, d.Y, d.Width / 16, d.Height / 8),
        };
        form.Shown += async (_, _) =>
        {
            using var player = new SoundPlayer(new MemoryStream(Beep()));
            player.Load();
            await Task.Delay(3000);
            for (var i = 0; i < 4; i++)
            {
                form.BackColor = Color.White; form.Refresh(); shown.Add(Clock.Now);
                player.Play();
                await Task.Delay(150);
                form.BackColor = Color.Black; form.Refresh();
                await Task.Delay(1650);
            }
            form.Close();
        };
        Application.Run(form);
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    ui.Join();

    var clip = await recorder.SaveClipAsync("Sync: test?");
    Console.WriteLine($"Clip {Path.GetFileName(clip)} {new FileInfo(clip).Length / 1024} KB");
    Console.WriteLine($"Sound reached the app {recorder.SoundArrivalDelay * 1000:0}ms after being heard");
    return SyncMeter.Measure(clip, shown.Select(t => t - recorder.LastClipStart).ToList());
}

static byte[] Beep()
{
    using var m = new MemoryStream();
    using var w = new BinaryWriter(m);
    const int rate = 48000, n = rate * 3 / 20;
    w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
    w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
    for (var i = 0; i < n; i++) w.Write((short)(Math.Sin(i * 2 * Math.PI * 15000 / rate) * 1600));
    return m.ToArray();
}

static int Unit()
{
    var failed = 0;
    void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "pass" : "FAIL")}  {what}"); if (!ok) failed++; }
    static DisplayInfo Screen(int w, int h, int hz = 60, GpuVendor v = GpuVendor.Nvidia, bool rotated = false) =>
        new(@"\\.\DISPLAY1", 0, 0, w, h, hz, true, rotated, 1, 0, 0, v, "Test");

    Check("5120 wide fits H.264", CapturePlan.TargetSize(Screen(5120, 1440), 0, VideoCodec.H264) == (4096, 1152));
    Check("5120 wide stays full in HEVC", CapturePlan.TargetSize(Screen(5120, 1440), 0, VideoCodec.Hevc) == (5120, 1440));
    Check("odd sizes become even", CapturePlan.TargetSize(Screen(1367, 769), 0, VideoCodec.H264) == (1366, 768));
    Check("never scales up", CapturePlan.TargetSize(Screen(1280, 720), 1080, VideoCodec.H264) == (1280, 720));
    Check("portrait 1080p", CapturePlan.TargetSize(Screen(1440, 2560), 1080, VideoCodec.H264) == (1080, 1920));

    foreach (var v in Enum.GetValues<GpuVendor>())
    {
        var plans = CapturePlan.Candidates(new Settings(), Screen(1920, 1080, 144, v), [v]);
        var expected = v switch { GpuVendor.Nvidia => "nvenc", GpuVendor.Amd => "amf", GpuVendor.Intel => "qsv", _ => "mf" };
        Check($"{v}: tries {expected} first, ends on CPU", plans[0].Name.Contains(expected) && plans[^1].IsSoftware);
        Check($"{v}: no duplicate plans", plans.Select(p => p.Name).Distinct().Count() == plans.Count);
    }
    var laptop = CapturePlan.Candidates(new Settings(), Screen(1920, 1080, 60, GpuVendor.Intel), [GpuVendor.Nvidia, GpuVendor.Intel]);
    Check("two-card laptop tries both", laptop[0].Name.Contains("qsv") && laptop.Any(p => p.Name.Contains("nvenc")));
    Check("no card at all still has plans", CapturePlan.Candidates(new Settings(), Screen(1024, 768, 60, GpuVendor.Other), []).Any(p => p.IsSoftware));
    Check("rotated screen avoids sideways capture", CapturePlan.Candidates(new Settings(), Screen(1080, 1920, rotated: true), [GpuVendor.Nvidia]).All(p => !p.Name.StartsWith("Duplication")));

    Check("bad file names cleaned", Recorder.CleanName("Tom Clancy's: \"R6\"?.") == "Tom Clancy's R6" && Recorder.CleanName("???") == "Desktop" && Recorder.CleanName("CON") == "Desktop");

    var ring = new AudioRing(2);
    short[] one = [1000, -1000];
    ring.Write(100, Enumerable.Repeat(one, 480).SelectMany(x => x).ToArray());
    ring.Write(101, Enumerable.Repeat(one, 480).SelectMany(x => x).ToArray());
    var mix = new float[AudioRing.Rate * 2 * 2];
    ring.MixInto(99.5, mix, 0.5f);
    float At(double t) => mix[(int)Math.Round((t - 99.5) * AudioRing.Rate) * 2];
    Check("sound lands at its time", At(100.005) == 500 && At(101.005) == 500);
    Check("gaps are silent", At(99.8) == 0 && At(100.5) == 0 && At(101.2) == 0);
    ring.Write(150, Enumerable.Repeat(one, 480).SelectMany(x => x).ToArray());
    Array.Clear(mix);
    ring.MixInto(148.5, mix, 1);
    Check("long silence clears old sound", mix[(int)(1.0 * AudioRing.Rate) * 2] == 0 && mix[(int)Math.Round(1.505 * AudioRing.Rate) * 2] == 1000);

    Console.WriteLine(failed == 0 ? "all passed" : $"{failed} failed");
    return failed;
}
