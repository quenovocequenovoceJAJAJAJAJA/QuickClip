using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using QuickClip.Engine;

namespace QuickClip.UI;

/// <summary>Asks before anything leaves the PC, uploads the kept part of a clip, and copies its link.</summary>
public partial class LinkWindow : Window
{
    private readonly string _clip;
    private readonly double _start, _length;
    private readonly Settings _settings;
    private readonly string _account;
    private readonly CancellationTokenSource _cancel = new();

    /// <summary>The finished link, or null if nothing was uploaded.</summary>
    public string? Link { get; private set; }
    public bool CanDelete => _account != "";

    public LinkWindow(string clip, double start, double length, Settings settings)
    {
        InitializeComponent();
        (_clip, _start, _length, _settings) = (clip, start, length, settings);
        Explain.Text = $"This uploads the {length:0.0} seconds you kept to Catbox, a free video host. Anyone with the link can watch it.";
        _account = Secret.Unprotect(settings.CatboxAccount);
        Lasts.Text = CanDelete
            ? "The link works for as long as you keep the clip. Deleting the clip here takes it down."
            : "The link keeps working, even if you delete the clip, until nobody has watched it for 2 years. To be able to take links down, add a free Catbox account in Settings.";
        if (settings.SkipLinkQuestion) Loaded += (_, _) => Upload_Click(this, new RoutedEventArgs());
        Closed += (_, _) => _cancel.Cancel();
    }

    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        if (DontAsk.IsChecked == true && !_settings.SkipLinkQuestion)
        {
            _settings.SkipLinkQuestion = true;
            try { _settings.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Settings not saved: {ex.Message}"); }
        }

        Ask.Visibility = Problem.Visibility = UploadButton.Visibility = Visibility.Collapsed;
        Working.Visibility = Visibility.Visible;
        Step.Text = "Preparing the clip...";
        Bar.IsIndeterminate = true;
        var temp = Path.Combine(Path.GetTempPath(), $"QuickClip-{Guid.NewGuid():N}.mp4");
        try
        {
            await ClipLink.ShrinkAsync(_clip, _start, _length, temp, _cancel.Token);
            Step.Text = $"Uploading {new FileInfo(temp).Length / 1048576.0:0.0} MB...";
            Bar.IsIndeterminate = false;
            var progress = new Progress<double>(p =>
            {
                Bar.Value = p;
                if (p >= 1) { Step.Text = "Waiting for the link..."; Bar.IsIndeterminate = true; }
            });
            var link = Link = await ClipLink.UploadAsync(temp, _account, progress, _cancel.Token);

            Working.Visibility = Visibility.Collapsed;
            Done.Visibility = Visibility.Visible;
            LinkBox.Text = link;
            DoneText.Text = await CopyAsync(link)
                ? "Link copied. Paste it in Discord with Ctrl + V."
                : "Your link is ready, but another app is using the clipboard. Copy it from here:";
            LinkBox.Focus();
            LinkBox.SelectAll();
            CloseButton.Content = "Close";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ClipException or IOException or UnauthorizedAccessException)
        {
            if (ex is not ClipException) Log.Write($"Sharing failed: {ex.Message}");
            Problem.Text = ex is ClipException ? ex.Message : "Something went wrong. See the log for details.";
            Working.Visibility = Visibility.Collapsed;
            Ask.Visibility = Problem.Visibility = UploadButton.Visibility = Visibility.Visible;
            UploadButton.Content = "Try again";
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static async Task<bool> CopyAsync(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(text, true); return true; }
            catch (COMException) { await Task.Delay(100); }
        }
        return false;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
