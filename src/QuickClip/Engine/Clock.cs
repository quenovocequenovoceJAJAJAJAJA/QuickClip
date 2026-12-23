using System.Diagnostics;

namespace QuickClip.Engine;

/// <summary>One steady timeline (seconds) shared by video and audio. Unaffected by changes to the Windows clock.</summary>
public static class Clock
{
    public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>Turns a recent wall-clock time (Unix seconds, as FFmpeg prints) into this timeline.</summary>
    public static double FromUnixSeconds(double unix) =>
        Now - ((DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds - unix);
}
