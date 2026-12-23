using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;
using QuickClip.Engine;

namespace QuickClip.UI;

public partial class ClipsWindow : Window
{
    public sealed record ClipItem(string Path, string Title, string Details, string LinkKey);

    private readonly string _folder;
    private readonly Settings _settings;
    private readonly LinkStore _links = new();
    private readonly Action _openSettings;
    private readonly DispatcherTimer _tick;
    private ClipItem? _current;
    private bool _playing, _exporting, _reloading;

    public ClipsWindow(Settings settings, Action openSettings)
    {
        InitializeComponent();
        (_folder, _settings, _openSettings) = (settings.ClipsFolder, settings, openSettings);
        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _tick.Tick += (_, _) => Tick();
        Strip.Scrubbed += t => { Pause(); Player.Position = TimeSpan.FromSeconds(t); ShowTimes(); };
        Strip.TrimChanged += ShowTimes;
        Closed += (_, _) => { _tick.Stop(); Player.Close(); };
        Reload(null);
    }

    public void Reload(string? select)
    {
        var files = new List<FileInfo>();
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
            if (Directory.Exists(_folder)) files = new DirectoryInfo(_folder).EnumerateFiles("*.mp4", options).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        }
        catch (IOException e) { Log.Write($"Could not list clips: {e.Message}"); }

        var keep = select ?? _current?.Path;
        var clips = files.Select(f => new ClipItem(f.FullName, Path.GetFileNameWithoutExtension(f.Name),
            $"{f.LastWriteTime:g}   {f.Length / 1048576.0:0.0} MB{(_links.For(LinkStore.KeyOf(f)).Count > 0 ? "   Has link" : "")}",
            LinkStore.KeyOf(f))).ToList();
        _reloading = true; // swapping the list briefly selects nothing, which would close the open clip and lose its trim
        Clips.ItemsSource = clips;
        Empty.Visibility = clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clips.SelectedItem = clips.FirstOrDefault(c => c.Path == keep) ?? (select == null ? clips.FirstOrDefault() : null);
        _reloading = false;
        ShowSelected();
        if (Clips.SelectedItem != null) Clips.ScrollIntoView(Clips.SelectedItem);
    }

    private void Clips_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_reloading) ShowSelected(); }

    private void ShowSelected()
    {
        var clip = Clips.SelectedItem as ClipItem;
        if (clip?.Path == _current?.Path) return;
        _current = clip;
        Pause();
        Player.Close();
        CantPlay.Visibility = Visibility.Collapsed;
        Editor.IsEnabled = clip != null;
        Strip.Reset(0);
        if (clip == null) { Player.Source = null; return; }
        Player.Source = new Uri(clip.Path);
        Player.Play(); // loads the first picture
        Player.Pause();
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        var length = _current == null ? null : Mp4.ReadLength(_current.Path);
        if (length == null && Player.NaturalDuration.HasTimeSpan) length = Player.NaturalDuration.TimeSpan.TotalSeconds;
        if (length is { } seconds) Strip.Reset(seconds);
    }

    private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        Log.Write($"Preview failed: {e.ErrorException.Message}");
        CantPlay.Visibility = Visibility.Visible;
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e) => Pause();

    private void Tick()
    {
        var t = Player.Position.TotalSeconds;
        if (t >= Strip.End) { Pause(); t = Strip.End; }
        Strip.SetPosition(t);
        ShowTimes();
    }

    private void Play()
    {
        if (_current == null || Strip.Length <= 0) return;
        if (Strip.Position >= Strip.End - 0.05 || Strip.Position < Strip.Start) Player.Position = TimeSpan.FromSeconds(Strip.Start);
        Player.Play();
        _tick.Start();
        _playing = true;
        PlayButton.Content = "Pause";
    }

    private void Pause()
    {
        if (_playing) Player.Pause();
        _tick.Stop();
        _playing = false;
        PlayButton.Content = "Play";
    }

    private void ShowTimes() =>
        Times.Text = Strip.Length <= 0 ? "" : $"{Format(Strip.Position)} / {Format(Strip.Length)}     Keeping {Strip.End - Strip.Start:0.0}s";

    private static string Format(double s) => $"{(int)s / 60}:{s % 60:00.0}";

    private void Play_Click(object sender, RoutedEventArgs e) { if (_playing) Pause(); else Play(); }
    private void Player_Click(object sender, MouseButtonEventArgs e) => Play_Click(sender, e);
    private void SetStart_Click(object sender, RoutedEventArgs e) => Strip.SetStart(Strip.Position);
    private void SetEnd_Click(object sender, RoutedEventArgs e) => Strip.SetEnd(Strip.Position);

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_current == null || Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Space: Play_Click(this, e); break;
            case Key.Left: Nudge(-1); break;
            case Key.Right: Nudge(1); break;
            case Key.I: Strip.SetStart(Strip.Position); break;
            case Key.O: Strip.SetEnd(Strip.Position); break;
            case Key.Delete: Delete_Click(this, e); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Nudge(double seconds)
    {
        Pause();
        Strip.SetPosition(Strip.Position + seconds);
        Player.Position = TimeSpan.FromSeconds(Strip.Position);
        ShowTimes();
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { } clip || _exporting || Strip.Length <= 0) return;
        Pause();
        _exporting = true;
        ExportButton.IsEnabled = false;
        ShowStatus("Saving trimmed copy...", false);
        var target = Recorder.Unique(Path.Combine(Path.GetDirectoryName(clip.Path)!, clip.Title + " trimmed.mp4"));
        var partial = target + ".part";
        try
        {
            string N(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);
            // Re-encoded so the cut lands exactly where the handles are, not on the nearest full second.
            var (code, error) = await Ffmpeg.RunAsync(
            [
                "-loglevel", "error", "-ss", N(Strip.Start), "-i", clip.Path, "-t", N(Strip.End - Strip.Start),
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "19", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k",
                "-movflags", "+faststart", "-f", "mp4", partial,
            ], TimeSpan.FromMinutes(20));
            if (code != 0) throw new IOException(error);
            File.Move(partial, target);
            ShowStatus("Saved " + Path.GetFileName(target), true);
            Reload(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Export failed: {ex.Message}");
            try { File.Delete(partial); } catch (IOException) { }
            ShowStatus("The copy could not be saved. See the log for details.", true);
        }
        finally
        {
            _exporting = false;
            ExportButton.IsEnabled = true;
        }
    }

    private async void Link_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { } clip || _exporting || Strip.Length <= 0) return;
        Pause();
        var (start, end) = (Strip.Start, Strip.End);
        if (_links.Find(clip.LinkKey, start, end) is { } saved)
        {
            LinkButton.IsEnabled = false;
            var works = await ClipLink.StillWorksAsync(saved.Url);
            LinkButton.IsEnabled = true;
            if (works)
            {
                ShowStatus(await LinkWindow.CopyAsync(saved.Url) ? "Link copied. Paste it in Discord." : "Another app is using the clipboard. Try again.", true);
                return;
            }
        }
        if (_current != clip) return; // picked another clip while checking
        var window = new LinkWindow(clip.Path, start, end - start, _settings) { Owner = this };
        window.ShowDialog();
        if (window.Link == null) return;
        _links.Add(clip.LinkKey, new SavedLink(window.Link, start, end, window.CanDelete));
        // Refresh the "Has link" note without reloading the player and losing the trim.
        Reload(clip.Path);
    }

    private async void ShowStatus(string text, bool fade)
    {
        Status.Text = text;
        Status.Visibility = Visibility.Visible;
        if (!fade) return;
        await Task.Delay(4000);
        if (Status.Text == text) Status.Visibility = Visibility.Collapsed;
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { } clip || _exporting) return;
        var index = Clips.SelectedIndex;
        Pause();
        Player.Close();
        Player.Source = null;
        _current = null;
        var deleted = false;
        try
        {
            FileSystem.DeleteFile(clip.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            deleted = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { Log.Write($"Delete failed: {ex.Message}"); }
        Clips.SelectedItem = null;
        Reload(null);
        if (Clips.Items.Count > 0) Clips.SelectedIndex = Math.Min(index, Clips.Items.Count - 1);

        var links = _links.For(clip.LinkKey).ToList();
        if (!deleted || links.Count == 0) return;
        var account = Secret.Unprotect(_settings.CatboxAccount);
        var gone = links.All(l => l.CanDelete) && account != "" && await ClipLink.DeleteAsync([.. links.Select(l => l.Url)], account);
        if (gone) _links.Remove(clip.LinkKey);
        ShowStatus(gone ? "Clip deleted and its link taken down." : "Clip deleted. Its link is still online.", true);
    }

    private void ShowFile_Click(object sender, RoutedEventArgs e)
    {
        if (_current != null) Process.Start("explorer.exe", $"/select,\"{_current.Path}\"")?.Dispose();
    }

    private void OpenOutside_Click(object sender, RoutedEventArgs e) { if (_current != null) Program.OpenInShell(_current.Path); }
    private void OpenFolder_Click(object sender, RoutedEventArgs e) { Directory.CreateDirectory(_folder); Program.OpenInShell(_folder); }
    private void Settings_Click(object sender, RoutedEventArgs e) => _openSettings();
}
