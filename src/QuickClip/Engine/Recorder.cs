using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace QuickClip.Engine;

public enum RecorderState { Stopped, Starting, Recording, Trouble }

/// <summary>
/// Keeps the last few minutes of the screen on disk as one-second pieces, and the sound in memory.
/// Saving a clip joins the pieces without re-encoding, so it costs next to nothing.
/// </summary>
public sealed partial class Recorder : IDisposable
{
    private sealed class Session
    {
        public required string Folder;
        public required CapturePlan Plan;
        public double? StartTime;
        public readonly List<Piece> Pieces = [];
    }

    private readonly record struct Piece(string Path, double Start, double End);

    private readonly Settings _settings;
    private readonly string _folder;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, int> _earlyDeaths = [];
    private readonly AudioRing? _systemRing, _micRing;
    private readonly AudioCapture? _system, _mic;
    private readonly Task _loop;
    private Session? _session;
    private bool _saving;
    private int _sessionCount;

    public RecorderState State { get; private set; } = RecorderState.Starting;
    public string Detail { get; private set; } = "Starting...";
    public CapturePlan? Plan { get; private set; }
    public double LastClipStart { get; private set; }
    public double SoundArrivalDelay => _system?.ArrivalDelay ?? 0;
    public event Action? Changed;

    /// <summary>The plan that worked last time, tried first so startup is quick.</summary>
    public static string? RememberedPlan { get; set; }

    public Recorder(Settings settings)
    {
        _settings = settings.Clone();
        _folder = Path.Combine(AppPaths.BufferRoot, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_folder);
        var ring = _settings.ClipSeconds + 20;
        if (_settings.RecordSystemAudio) _system = new AudioCapture(true, "", _systemRing = new AudioRing(ring));
        if (_settings.RecordMic) _mic = new AudioCapture(false, _settings.MicDevice, _micRing = new AudioRing(ring));
        _loop = Task.Run(() => LoopAsync(_stop.Token));
    }

    /// <summary>Removes leftovers from a crash or power cut.</summary>
    public static void CleanOldBuffers()
    {
        if (!Directory.Exists(AppPaths.BufferRoot)) return;
        foreach (var dir in Directory.GetDirectories(AppPaths.BufferRoot)) TryDelete(dir);
    }

    private void Set(RecorderState state, string detail)
    {
        if (State == state && Detail == detail) return;
        (State, Detail) = (state, detail);
        Log.Write($"[{state}] {detail}");
        Changed?.Invoke();
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        CapturePlan? plan = null;
        var quickFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (displays, vendors) = Displays.Query();
                var display = Displays.Pick(displays, _settings.Display);
                if (display == null)
                {
                    Set(RecorderState.Trouble, "No screen found. Trying again soon.");
                    await Task.Delay(5000, ct);
                    continue;
                }
                if (FreeSpace(_folder) < 1_000_000_000)
                {
                    Set(RecorderState.Trouble, "Less than 1 GB free on this drive. Recording starts again when there is room.");
                    await Task.Delay(15000, ct);
                    continue;
                }

                // Rebuilt every time: a monitor may have been unplugged or changed resolution since.
                var candidates = CapturePlan.Candidates(_settings, display, vendors);
                plan = plan != null && quickFailures < 3 ? candidates.FirstOrDefault(c => c.Name == plan.Name) : null;
                if (plan == null)
                {
                    Set(RecorderState.Starting, "Finding the best way to record on this PC...");
                    plan = await FindWorkingPlanAsync(candidates, ct);
                    quickFailures = 0;
                    if (plan == null)
                    {
                        Set(RecorderState.Trouble, "Can't record the screen right now (locked screen, or a graphics driver problem). Trying again soon.");
                        await Task.Delay(10000, ct);
                        continue;
                    }
                }

                Plan = plan;
                var started = Clock.Now;
                var (gotVideo, error) = await RecordAsync(plan, ct);
                if (ct.IsCancellationRequested) break;

                Log.Write($"Recording stopped after {Clock.Now - started:0}s: {error}");
                if (gotVideo && Clock.Now - started > 15)
                {
                    quickFailures = 0;
                }
                else if (++quickFailures >= 3)
                {
                    _earlyDeaths[plan.Name] = _earlyDeaths.GetValueOrDefault(plan.Name) + 1;
                }
                Set(RecorderState.Starting, "Restarting recording...");
                await Task.Delay(quickFailures == 0 ? 300 : 1500, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                Log.Write($"Recorder error: {e}");
                Set(RecorderState.Trouble, "Something went wrong. Trying again soon.");
                try { await Task.Delay(5000, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task<CapturePlan?> FindWorkingPlanAsync(List<CapturePlan> candidates, CancellationToken ct)
    {
        // Looks fine in a test run but keeps dying for real: leave it out.
        var list = candidates.Where(c => _earlyDeaths.GetValueOrDefault(c.Name) < 2).ToList();
        if (list.Count == 0) { _earlyDeaths.Clear(); list = candidates; }
        if (RememberedPlan is { } name && list.FirstOrDefault(c => c.Name == name) is { } known)
        {
            list.Remove(known);
            list.Insert(0, known);
        }

        CapturePlan? tooSlow = null;
        foreach (var plan in list)
        {
            var result = await TestAsync(plan, ct);
            Log.Write($"Test {plan.Name}: {result}");
            if (result == "ok") { RememberedPlan = plan.Name; return plan; }
            if (result.StartsWith("too slow", StringComparison.Ordinal)) tooSlow = plan; // the later, the lighter
        }
        return tooSlow; // choppy beats nothing
    }

    /// <summary>Really records and encodes a moment of video. Returns "ok", "too slow..." or the reason it failed.</summary>
    public static async Task<string> TestAsync(CapturePlan plan, CancellationToken ct = default)
    {
        var frames = plan.Fps * 3 / 2;
        double? first = null;
        var tail = new LineTail(12);
        string[] args = ["-loglevel", "info", "-nostats", .. plan.Args, "-frames:v", $"{frames}", "-f", "null", "-"];
        using var p = Ffmpeg.Start(args, null, line => { tail.Add(line); first ??= ParseFirstFrame(line); });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(9000);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            Ffmpeg.Kill(p);
            ct.ThrowIfCancellationRequested();
            return first == null ? "no picture within 9s" : "too slow (did not finish)";
        }
        if (p.ExitCode != 0 || first == null) return "failed: " + FirstError(tail.ToString());
        var took = Clock.Now - first.Value;
        return took > 1.5 * 1.4 + 0.4 ? $"too slow ({took:0.0}s for 1.5s of video)" : "ok";
    }

    private static string FirstError(string output)
    {
        var line = output.Split('\n').FirstOrDefault(l => ErrorWords().IsMatch(l)) ?? output.Split('\n').FirstOrDefault() ?? "";
        return line.Trim() is { Length: > 200 } t ? t[..200] : line.Trim();
    }

    [GeneratedRegex("error|fail|not support|doesn't|exceeds|could not|cannot|no capable", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorWords();

    [GeneratedRegex(@"^\[Eval @ \w+\] (\d{9,}\.\d+)")]
    private static partial Regex FirstFrameLine();

    private static double? ParseFirstFrame(string line) =>
        FirstFrameLine().Match(line) is { Success: true } m
            ? Clock.FromUnixSeconds(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) : null;

    private async Task<(bool GotVideo, string Error)> RecordAsync(CapturePlan plan, CancellationToken ct)
    {
        var folder = Path.Combine(_folder, $"{++_sessionCount}");
        Directory.CreateDirectory(folder);
        var session = new Session { Folder = folder, Plan = plan };
        var tail = new LineTail(15);

        string[] args =
        [
            "-loglevel", "info", "-nostats", .. plan.Args,
            "-f", "segment", "-segment_time", "1", "-segment_format", "matroska", "-reset_timestamps", "1",
            "-segment_list", "pipe:1", "-segment_list_type", "csv", Path.Combine(folder, "p_%07d.mkv"),
        ];
        using var process = Ffmpeg.Start(args,
            line => OnPiece(session, line),
            line => { if (!line.Contains("Opening '")) tail.Add(line); if (session.StartTime == null && ParseFirstFrame(line) is { } t) lock (_gate) session.StartTime = t; });
        // Keep up even when the game wants the whole processor.
        try { process.PriorityClass = plan.IsSoftware ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.AboveNormal; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }

        lock (_gate) _session = session;
        try { await process.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { }
        Ffmpeg.Kill(process);
        return (session.Pieces.Count > 0, tail.ToString());
    }

    private void OnPiece(Session session, string csv)
    {
        // "p_0000012.mkv,12.000000,13.000000"
        var parts = csv.Split(',');
        if (parts.Length != 3) return;
        List<string> expired = [];
        lock (_gate)
        {
            if (session.StartTime is not { } t0) return;
            session.Pieces.Add(new Piece(Path.Combine(session.Folder, parts[0]),
                t0 + double.Parse(parts[1], CultureInfo.InvariantCulture),
                t0 + double.Parse(parts[2], CultureInfo.InvariantCulture)));
            if (!_saving)
            {
                var keepFrom = session.Pieces[^1].End - _settings.ClipSeconds - 6;
                while (session.Pieces.Count > 1 && session.Pieces[0].End < keepFrom)
                {
                    expired.Add(session.Pieces[0].Path);
                    session.Pieces.RemoveAt(0);
                }
            }
        }
        foreach (var path in expired) TryDelete(path);
        if (session.Pieces.Count == 1) TryDeleteOldSessions(session);
        Set(RecorderState.Recording, "Recording");
    }

    private void TryDeleteOldSessions(Session current)
    {
        lock (_gate) if (_saving) return;
        foreach (var dir in Directory.GetDirectories(_folder))
            if (dir != current.Folder && int.TryParse(Path.GetFileName(dir), out _)) TryDelete(dir);
    }

    /// <summary>Saves everything up to this moment, at most the chosen clip length. Returns the new file.</summary>
    public async Task<string> SaveClipAsync(string gameName)
    {
        var pressed = Clock.Now;
        if (!await _saveLock.WaitAsync(0)) throw new ClipException("Still saving the last clip.");
        var work = Path.Combine(_folder, "save");
        try
        {
            List<Piece> pieces;
            Session? session;
            lock (_gate) { _saving = true; session = _session; }
            if (session == null) throw new ClipException("Not recording yet. Give it a few seconds.");

            // The current one-second piece is still being written: wait for it so the clip runs right up to the key press.
            while (true)
            {
                lock (_gate) if (session.Pieces.Count > 0 && session.Pieces[^1].End >= pressed) break;
                if (Clock.Now - pressed > 4) break;
                await Task.Delay(50);
            }
            lock (_gate)
                pieces = session.Pieces.Where(p => p.End > pressed - _settings.ClipSeconds && p.Start < pressed).ToList();
            if (pieces.Count == 0) throw new ClipException("Nothing recorded yet. Give it a few seconds.");

            var start = pieces[0].Start;
            var length = Math.Min(pressed, pieces[^1].End) - start;
            if (length < 0.5) throw new ClipException("Nothing recorded yet. Give it a few seconds.");

            Directory.CreateDirectory(work);
            var list = Path.Combine(work, "list.txt");
            await File.WriteAllLinesAsync(list, pieces.SelectMany(p => new[]
            {
                $"file '{p.Path.Replace('\\', '/').Replace("'", @"'\''")}'",
                string.Create(CultureInfo.InvariantCulture, $"duration {p.End - p.Start:0.000000}"),
            }));

            var args = new List<string> { "-loglevel", "error", "-f", "concat", "-safe", "0", "-i", list };
            if (_systemRing != null || _micRing != null)
            {
                var wav = Path.Combine(work, "sound.wav");
                WriteMix(wav, start, length);
                args.AddRange(["-i", wav, "-map", "0:v", "-map", "1:a", "-c:a", "aac", "-b:a", "192k"]);
            }
            args.AddRange(["-c:v", "copy"]);
            if (session.Plan.Name.Contains("HEVC")) args.AddRange(["-tag:v", "hvc1"]);

            var game = CleanName(gameName);
            var folder = Path.Combine(_settings.ClipsFolder, game);
            Directory.CreateDirectory(folder);
            if (FreeSpace(folder) < 300_000_000) throw new ClipException("The drive with your clips folder is full.");
            var target = Unique(Path.Combine(folder, $"{game} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mp4"));
            var partial = target + ".part";
            args.AddRange(["-t", length.ToString("0.000", CultureInfo.InvariantCulture), "-movflags", "+faststart", "-f", "mp4", partial]);

            var (code, error) = await Ffmpeg.RunAsync(args, TimeSpan.FromMinutes(3));
            if (code != 0)
            {
                TryDelete(partial);
                Log.Write($"Saving failed ({code}): {error}");
                throw new ClipException("The clip could not be saved. See the log for details.");
            }
            File.Move(partial, target);
            LastClipStart = start;
            Log.Write($"Saved {length:0.0}s clip in {Clock.Now - pressed:0.0}s");
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Saving failed: {e}");
            throw new ClipException("Can't write to the clips folder. Check it in Settings.");
        }
        finally
        {
            lock (_gate) _saving = false;
            TryDelete(work);
            _saveLock.Release();
        }
    }

    public bool IsSaving => _saveLock.CurrentCount == 0;

    private void WriteMix(string path, double start, double length)
    {
        var mix = new float[(int)(length * AudioRing.Rate) * 2];
        _systemRing?.MixInto(start, mix, _settings.SystemVolume / 100f);
        _micRing?.MixInto(start, mix, _settings.MicVolume / 100f);
        using var w = new BinaryWriter(File.Create(path));
        var bytes = mix.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)2); w.Write(AudioRing.Rate); w.Write(AudioRing.Rate * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        foreach (var sample in mix)
        {
            // Game and voice together can go over the top: squash the peaks instead of letting them crackle.
            var x = sample / 32768f;
            var a = Math.Abs(x);
            if (a > 0.8f) x = Math.Sign(x) * (0.8f + 0.2f * MathF.Tanh((a - 0.8f) / 0.2f));
            w.Write((short)(x * 32767f));
        }
    }

    public static string CleanName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => bad.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        clean = string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (clean.Length > 60) clean = clean[..60].Trim('.', ' ');
        return clean.Length == 0 || ReservedName().IsMatch(clean) ? "Desktop" : clean;
    }

    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedName();

    public static string Unique(string path)
    {
        var (dir, name, ext) = (Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{name} ({i}){ext}");
        return path;
    }

    private static long FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return long.MaxValue; } // network folder: just try
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _loop.Wait(5000);
        _saveLock.Wait(20000); // let a clip that is being saved finish
        _system?.Dispose();
        _mic?.Dispose();
        TryDelete(_folder);
        Set(RecorderState.Stopped, "Paused");
    }
}

/// <summary>A problem worth showing to the person, in plain words.</summary>
public sealed class ClipException(string message) : Exception(message);
