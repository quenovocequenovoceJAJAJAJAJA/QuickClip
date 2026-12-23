using System.Reflection;
using Microsoft.Win32;

namespace QuickClip;

public static class AppInfo
{
    public const string Name = "QuickClip";

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";

    /// <summary>Set while building, on purpose: nothing on a friend's PC can redirect where updates come from.</summary>
    public static string UpdateSource { get; } =
        typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateSource")?.Value ?? "";
}

public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Set(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(AppInfo.Name, $"\"{Environment.ProcessPath}\" --background");
            else key.DeleteValue(AppInfo.Name, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            Engine.Log.Write($"Could not change startup setting: {e.Message}");
        }
    }
}
