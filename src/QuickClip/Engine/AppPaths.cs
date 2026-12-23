using System.IO;

namespace QuickClip.Engine;

public static class AppPaths
{
    // Not %LocalAppData%\QuickClip: that is the install folder, which an uninstall wipes.
    public static string Data { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuickClip");

    public static string BufferRoot { get; } = Path.Combine(Path.GetTempPath(), "QuickClipBuffer");

    public static string DefaultClips { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "QuickClip");

    public static string Ffmpeg { get; set; } = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
}
