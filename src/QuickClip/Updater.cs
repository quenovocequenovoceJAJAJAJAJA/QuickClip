using System.IO;
using QuickClip.Engine;
using Velopack;
using Velopack.Sources;

namespace QuickClip;

/// <summary>Looks for a newer release, downloads it quietly, and installs it when the person isn't in the middle of something.</summary>
public sealed class Updater
{
    private readonly UpdateManager? _manager;
    private readonly SemaphoreSlim _busy = new(1, 1);

    public VelopackAsset? Ready { get; private set; }

    public Updater()
    {
        var source = AppInfo.UpdateSource;
        if (source == "") return;
        try
        {
            IUpdateSource from = source.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
                ? new GithubSource(source, null, false)
                : Directory.Exists(source) ? new SimpleFileSource(new DirectoryInfo(source)) : new SimpleWebSource(source);
            var manager = new UpdateManager(from);
            if (!manager.IsInstalled) return; // running straight from a build folder
            _manager = manager;
            Ready = manager.UpdatePendingRestart;
        }
        catch (Exception e) { Log.Write($"Updates unavailable: {e.Message}"); }
    }

    public bool Enabled => _manager != null;

    /// <summary>Returns a short message for the person who clicked "Check for updates".</summary>
    public async Task<string> CheckAsync()
    {
        if (_manager == null) return "This copy wasn't installed with the installer, so it can't update itself.";
        if (!await _busy.WaitAsync(0)) return "Already checking for updates.";
        try
        {
            var update = await _manager.CheckForUpdatesAsync();
            if (update == null) return Ready != null ? $"Version {Ready.Version} is ready to install." : "You have the newest version.";
            Log.Write($"Downloading version {update.TargetFullRelease.Version}");
            await _manager.DownloadUpdatesAsync(update);
            Ready = update.TargetFullRelease;
            Log.Write($"Version {Ready.Version} downloaded");
            return $"Version {Ready.Version} is ready to install.";
        }
        catch (Exception e)
        {
            // Offline, GitHub down, disk full... Never worth bothering anyone: it tries again later.
            Log.Write($"Update check failed: {e.Message}");
            return "Couldn't check for updates. Are you online?";
        }
        finally { _busy.Release(); }
    }

    /// <summary>Hands over to the updater, which waits for this app to close, swaps the files and starts it again.</summary>
    public bool InstallAfterExit()
    {
        if (_manager == null || Ready == null) return false;
        try
        {
            _manager.WaitExitThenApplyUpdates(Ready, silent: true, restart: true, restartArgs: ["--background", "--updated"]);
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"Could not start the update: {e.Message}");
            Ready = null;
            return false;
        }
    }
}
