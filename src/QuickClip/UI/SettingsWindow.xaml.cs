using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using QuickClip.Engine;

namespace QuickClip.UI;

public partial class SettingsWindow : Window
{
    private readonly Settings _s;
    public Settings? Result { get; private set; }

    public SettingsWindow(Settings current)
    {
        InitializeComponent();
        _s = current.Clone();
        Welcome.Visibility = current.IsFirstRun ? Visibility.Visible : Visibility.Collapsed;
        VersionText.Text = $"Version {AppInfo.Version}";
        MaxHeight = SystemParameters.WorkArea.Height;

        Fill(Length, _s.ClipSeconds, [(15, "15 seconds"), (30, "30 seconds"), (60, "1 minute"), (90, "1.5 minutes"), (120, "2 minutes"), (180, "3 minutes"), (300, "5 minutes")], v => $"{v} seconds");
        Fill(Fps, _s.Fps, [(30, "30"), (60, "60"), (120, "120"), (144, "144")], v => $"{v}");
        Fill(Resolution, _s.MaxHeight, [(0, "Same as screen"), (1440, "1440p"), (1080, "1080p"), (720, "720p"), (480, "480p")], v => $"{v}p");
        Fill(QualityBox, _s.Quality, [(Quality.Small, "Small files"), (Quality.Balanced, "Balanced"), (Quality.High, "High, larger files")], v => $"{v}");
        Fill(Codec, _s.Codec, [(VideoCodec.H264, "H.264, plays everywhere"), (VideoCodec.Hevc, "HEVC, for very wide or 5K+ screens")], v => $"{v}");
        var screens = Displays.Query().Displays.Select(d => (d.DeviceName, d.Label)).Prepend(("", "Main screen")).ToList();
        Fill(Screen, _s.Display, screens, _ => "Unplugged screen (using main)");
        var mics = AudioCapture.Microphones().Select(m => (m.Id, m.Name)).Prepend(("", "Windows default")).ToList();
        Fill(Mic, _s.MicDevice, mics, _ => "Unplugged microphone (using default)");

        KeyBox.Text = Hotkey.Describe(_s.HotkeyModifiers, _s.HotkeyVirtualKey);
        Folder.Text = _s.ClipsFolder;
        CpuOnly.IsChecked = _s.ForceCpuEncoding;
        SystemOn.IsChecked = _s.RecordSystemAudio;
        SystemVolume.Value = _s.SystemVolume;
        MicOn.IsChecked = _s.RecordMic;
        MicVolume.Value = _s.MicVolume;
        AskLink.IsChecked = !_s.SkipLinkQuestion;
        Account.Password = Secret.Unprotect(_s.CatboxAccount);
        SoundOn.IsChecked = _s.PlaySound;
        Startup.IsChecked = _s.StartWithWindows;
        AutoUpdate.IsChecked = _s.AutoUpdate;
    }

    private static void Fill<T>(ComboBox box, T current, IReadOnlyList<(T Value, string Text)> options, Func<T, string> describeUnknown)
    {
        foreach (var (value, text) in options) box.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        var index = options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, current));
        if (index < 0) index = box.Items.Add(new ComboBoxItem { Content = describeUnknown(current), Tag = current });
        box.SelectedIndex = index;
    }

    private static T Picked<T>(ComboBox box) => (T)((ComboBoxItem)box.SelectedItem).Tag;

    private void KeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None && key is Key.Tab or Key.Escape or Key.Enter) return; // keep the window usable by keyboard
        e.Handled = true;
        // A bare letter would be swallowed everywhere, so nobody could type it any more.
        var typing = key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or Key.Space or Key.Back;
        if (typing && (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
        {
            KeyBox.Text = $"Add Ctrl or Alt to {key}";
            return;
        }
        _s.HotkeyModifiers = (uint)(mods & (ModifierKeys.Alt | ModifierKeys.Control | ModifierKeys.Shift));
        _s.HotkeyVirtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        KeyBox.Text = Hotkey.Describe(_s.HotkeyModifiers, _s.HotkeyVirtualKey);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Save clips in", InitialDirectory = Directory.Exists(Folder.Text) ? Folder.Text : "" };
        if (dialog.ShowDialog(this) == true) Folder.Text = dialog.FolderName;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = Path.GetFullPath(Folder.Text.Trim());
            Directory.CreateDirectory(folder);
            _s.ClipsFolder = folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(this, "Clips can't be saved in that folder. Please choose another one.", "QuickClip", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _s.ClipSeconds = Picked<int>(Length);
        _s.Fps = Picked<int>(Fps);
        _s.MaxHeight = Picked<int>(Resolution);
        _s.Quality = Picked<Quality>(QualityBox);
        _s.Codec = Picked<VideoCodec>(Codec);
        _s.Display = Picked<string>(Screen);
        _s.MicDevice = Picked<string>(Mic);
        _s.ForceCpuEncoding = CpuOnly.IsChecked == true;
        _s.RecordSystemAudio = SystemOn.IsChecked == true;
        _s.SystemVolume = (int)SystemVolume.Value;
        _s.RecordMic = MicOn.IsChecked == true;
        _s.MicVolume = (int)MicVolume.Value;
        _s.SkipLinkQuestion = AskLink.IsChecked != true;
        _s.CatboxAccount = Secret.Protect(Account.Password.Trim());
        _s.PlaySound = SoundOn.IsChecked == true;
        _s.StartWithWindows = Startup.IsChecked == true;
        _s.AutoUpdate = AutoUpdate.IsChecked == true;
        Result = _s;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
