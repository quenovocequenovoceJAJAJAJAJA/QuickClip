using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QuickClip.Engine;

public static class Ffmpeg
{
    private static readonly nint Job = CreateKillOnCloseJob();

    /// <summary>Starts FFmpeg tied to this app: if the app crashes, Windows ends FFmpeg too, so nothing keeps recording unseen.</summary>
    public static Process Start(IEnumerable<string> args, Action<string>? onOutput, Action<string>? onError)
    {
        var info = new ProcessStartInfo(AppPaths.Ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in (string[])["-hide_banner", "-nostdin", "-y"]) info.ArgumentList.Add(a);
        foreach (var a in args) info.ArgumentList.Add(a);

        var p = new Process { StartInfo = info, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) onError?.Invoke(e.Data); };
        p.Start();
        AssignProcessToJobObject(Job, p.Handle);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    public static async Task<(int ExitCode, string Error)> RunAsync(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        var tail = new LineTail(40);
        using var p = Start(args, null, tail.Add);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(p);
            ct.ThrowIfCancellationRequested();
            return (-1, "Timed out. " + tail);
        }
        return (p.ExitCode, tail.ToString());
    }

    public static void Kill(Process p)
    {
        try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static nint CreateKillOnCloseJob()
    {
        var job = CreateJobObject(0, null);
        var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(limits));
        return job;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateJobObject(nint attr, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(nint job, int cls, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(nint job, nint process);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION Basic;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
}

/// <summary>Keeps only the last few lines of a chatty output.</summary>
public sealed class LineTail(int max)
{
    private readonly Queue<string> _lines = new();
    public void Add(string line)
    {
        lock (_lines) { _lines.Enqueue(line); if (_lines.Count > max) _lines.Dequeue(); }
    }
    public override string ToString() { lock (_lines) return string.Join(Environment.NewLine, _lines); }
}
