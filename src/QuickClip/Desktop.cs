using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace QuickClip;

/// <summary>Questions about what's on screen right now.</summary>
public static class Desktop
{
    /// <summary>A readable name for whatever is in front, used as the clip's folder.</summary>
    public static string ForegroundAppName()
    {
        try
        {
            var window = GetForegroundWindow();
            GetWindowThreadProcessId(window, out var pid);
            if (pid == 0) return "Desktop";
            using var process = Process.GetProcessById((int)pid);
            var exe = process.ProcessName;
            if (exe.Equals("explorer", StringComparison.OrdinalIgnoreCase) || pid == Environment.ProcessId) return "Desktop";
            if (exe.Equals("RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase)) return "Roblox";
            if (exe.Equals("javaw", StringComparison.OrdinalIgnoreCase)) return process.MainWindowTitle.StartsWith("Minecraft") ? "Minecraft" : "Java";
            string? name = null;
            // Anti-cheat often blocks this one; the program's file name is good enough then.
            try { name = process.MainModule?.FileVersionInfo is { } v ? v.ProductName ?? v.FileDescription : null; }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException) { }
            return string.IsNullOrWhiteSpace(name) || name.Contains("Windows® Operating System") || name == "UnrealEngine" ? exe : name;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return "Desktop"; }
    }

    /// <summary>True during games, films and presentations: not the time to restart the recorder.</summary>
    public static bool IsFullscreenBusy()
    {
        if (SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4) return true;
        var window = GetForegroundWindow();
        if (window == 0 || window == GetShellWindow() || !GetWindowRect(window, out var r)) return false;
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref info)) return false;
        var m = info.Monitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom && ForegroundAppName() != "Desktop";
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out RECT rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
}
