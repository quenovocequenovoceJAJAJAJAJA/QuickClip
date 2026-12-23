using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using QuickClip.Engine;
using QuickClip.UI;
using WinForms = System.Windows.Forms;

namespace QuickClip;

/// <summary>Ties it together: tray icon, save key, recorder, windows and updates.</summary>
public sealed class AppController(bool background, bool justUpdated) : IDisposable
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly Updater _updater = new();
    private Settings _settings = Settings.Load();
    private Recorder? _recorder;
    private Hotkey _hotkey = null!;
    private WinForms.NotifyIcon _tray = null!;
    private WinForms.ToolStripMenuItem _saveItem = null!, _pauseItem = null!, _updateItem = null!;
    private DispatcherTimer _updateTimer = null!;
    private DateTime _nextUpdateCheck = DateTime.UtcNow.AddSeconds(20);
    private ClipsWindow? _clips;
    private SettingsWindow? _settingsWindow;
    private bool _paused, _disposed, _waitingLogged;

    public void Start()
    {
        Recorder.CleanOldBuffers();
        BuildTray();
        _hotkey = new Hotkey();
        _hotkey.Pressed += SaveClip;

        if (_settings.IsFirstRun)
        {
            // Nothing is recorded until the person has seen what the app does.
            ShowSettings();
        }
        else
        {
            Autostart.Set(_settings.StartWithWindows && _updater.Enabled); // installed copies only
            Apply();
            if (justUpdated) Toast.Show($"Updated to version {AppInfo.Version}", "You're on the newest version.");
            else if (!background) ShowClips();
        }

        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _updateTimer.Tick += async (_, _) => await UpdateTickAsync();
        _updateTimer.Start();
    }

    private void Apply()
    {
        if (!_hotkey.Register(_settings.HotkeyModifiers, _settings.HotkeyVirtualKey))
            Toast.Show($"{KeyName} is used by another app", "Pick a different save key in Settings.", isError: true);
        RestartRecorder();
        UpdateTray();
    }

    private string KeyName => Hotkey.Describe(_settings.HotkeyModifiers, _settings.HotkeyVirtualKey);

    private void RestartRecorder()
    {
        _recorder?.Dispose();
        _recorder = null;
        if (_paused) return;
        _recorder = new Recorder(_settings);
        _recorder.Changed += () => _ui.BeginInvoke(UpdateTray);
    }

    private async void SaveClip()
    {
        if (_recorder is not { } recorder)
        {
            Toast.Show("Recording is paused", "Right-click the tray icon to turn it back on.", isError: true);
            return;
        }
        var game = Desktop.ForegroundAppName();
        try
        {
            var path = await Task.Run(() => recorder.SaveClipAsync(game));
            if (_settings.PlaySound) Chime.Play();
            Toast.Show("Clip saved", Path.GetFileNameWithoutExtension(path));
            _clips?.Reload(null); // shows up in the list without interrupting an edit
        }
        catch (ClipException e) { Toast.Show("Clip not saved", e.Message, isError: true); }
        catch (Exception e)
        {
            Log.Write($"Saving failed: {e}");
            Toast.Show("Clip not saved", "Something went wrong. See the log for details.", isError: true);
        }
    }

    public void ShowClips()
    {
        if (_settings.IsFirstRun) { ShowSettings(); return; }
        if (_clips == null)
        {
            _clips = new ClipsWindow(_settings, ShowSettings);
            _clips.Closed += (_, _) => _clips = null;
        }
        Front(_clips);
    }

    private void ShowSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(_settings);
            _settingsWindow.Closed += (_, _) =>
            {
                var chosen = _settingsWindow.Result;
                _settingsWindow = null;
                var firstRun = _settings.IsFirstRun;
                if (chosen == null && !firstRun) { Apply(); return; }
                _settings = chosen ?? _settings;
                try { _settings.Save(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"Settings not saved: {e.Message}"); }
                Autostart.Set(_settings.StartWithWindows && _updater.Enabled); // installed copies only
                Apply();
                _clips?.Close();
                if (firstRun) Toast.Show("QuickClip is running", $"Press {KeyName} to save the last {_settings.ClipSeconds} seconds.");
            };
            _hotkey.Unregister(); // so the save key can be typed into the key box
        }
        Front(_settingsWindow);
    }

    private static void Front(Window w)
    {
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    private void BuildTray()
    {
        var menu = new WinForms.ContextMenuStrip();
        WinForms.ToolStripMenuItem Item(string text, Action click)
        {
            var item = new WinForms.ToolStripMenuItem(text);
            item.Click += (_, _) => click();
            menu.Items.Add(item);
            return item;
        }
        _saveItem = Item("Save clip", SaveClip);
        Item("Clips and editor", ShowClips).Font = new Font(menu.Font, System.Drawing.FontStyle.Bold);
        Item("Open clips folder", () => { Directory.CreateDirectory(_settings.ClipsFolder); Program.OpenInShell(_settings.ClipsFolder); });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        _pauseItem = Item("Pause recording", () => { _paused = !_paused; RestartRecorder(); UpdateTray(); });
        Item("Settings", ShowSettings);
        _updateItem = Item("Check for updates", CheckForUpdatesNow);
        Item("View log", () => Program.OpenInShell(Log.FilePath));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        Item("Exit", () => Application.Current.Shutdown());

        _tray = new WinForms.NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowClips();
        UpdateTray();
    }

    private void UpdateTray()
    {
        if (_disposed) return;
        var state = _paused ? RecorderState.Stopped : _recorder?.State ?? RecorderState.Stopped;
        var color = state switch
        {
            RecorderState.Recording => Color.FromArgb(235, 64, 64),
            RecorderState.Starting => Color.FromArgb(150, 150, 150),
            RecorderState.Trouble => Color.FromArgb(240, 180, 40),
            _ => Color.FromArgb(240, 140, 50),
        };
        var old = _tray.Icon;
        _tray.Icon = Dot(color);
        if (old != null) { DestroyIcon(old.Handle); old.Dispose(); }

        var text = $"{AppInfo.Name} {AppInfo.Version}\n" + (_paused ? "Paused" : _recorder?.Detail ?? "Not recording");
        _tray.Text = text.Length > 127 ? text[..127] : text;
        _saveItem.Text = $"Save clip  ({KeyName})";
        _pauseItem.Checked = _paused;
        _updateItem.Text = _updater.Ready is { } v ? $"Install version {v.Version} now" : "Check for updates";
    }

    private static Icon Dot(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var ring = new Pen(Color.White, 3);
            using var fill = new SolidBrush(color);
            g.DrawEllipse(ring, 3, 3, 25, 25);
            g.FillEllipse(fill, 8, 8, 15, 15);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }

    private async void CheckForUpdatesNow()
    {
        if (_updater.Ready != null) { InstallUpdate(); return; }
        var message = await _updater.CheckAsync();
        UpdateTray();
        Toast.Show("Updates", message);
    }

    private async Task UpdateTickAsync()
    {
        if (!_settings.AutoUpdate || !_updater.Enabled) return;
        if (_updater.Ready == null && DateTime.UtcNow >= _nextUpdateCheck)
        {
            _nextUpdateCheck = DateTime.UtcNow.AddHours(3);
            await _updater.CheckAsync();
            UpdateTray();
        }
        // Wait for a quiet moment. If none comes, the update goes in the next time the app starts.
        var quiet = _clips == null && _settingsWindow == null && _recorder?.IsSaving != true && !Desktop.IsFullscreenBusy();
        if (_updater.Ready == null) return;
        if (quiet) InstallUpdate();
        else if (!_waitingLogged) { _waitingLogged = true; Log.Write("Update ready, waiting for a quiet moment"); }
    }

    private void InstallUpdate()
    {
        if (_updater.InstallAfterExit()) Application.Current.Shutdown();
        else UpdateTray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _updateTimer?.Stop();
        _hotkey?.Dispose();
        _recorder?.Dispose();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
