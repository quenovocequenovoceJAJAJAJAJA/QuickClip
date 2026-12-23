using System.IO;

namespace QuickClip.Engine;

/// <summary>Small rolling text log, for "something went wrong" reports from friends.</summary>
public static class Log
{
    private static readonly object Gate = new();
    public static string FilePath { get; private set; } = Path.Combine(AppPaths.Data, "log.txt");

    public static void UseFile(string path) => FilePath = path;

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 1_000_000)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
