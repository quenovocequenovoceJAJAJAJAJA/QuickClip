using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuickClip.UI;

/// <summary>A small message in the corner that never takes focus away from a game.</summary>
public sealed class Toast : Window
{
    private static Toast? _current;

    public static void Show(string title, string message, bool isError = false)
    {
        _current?.Close();
        _current = new Toast(title, message, isError);
        _current.Show();
    }

    private Toast(string title, string message, bool isError)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;

        var text = new StackPanel { Margin = new Thickness(14, 10, 18, 11) };
        text.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        text.Children.Add(new TextBlock
        {
            Text = message, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0), MaxWidth = 340, TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(200, 200, 205)),
        });
        var row = new DockPanel();
        var bar = new Border { Width = 4, Background = new SolidColorBrush(isError ? Color.FromRgb(240, 170, 50) : Color.FromRgb(235, 64, 64)) };
        DockPanel.SetDock(bar, Dock.Left);
        row.Children.Add(bar);
        row.Children.Add(text);
        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(240, 28, 28, 32)), Child = row };

        SourceInitialized += (_, _) =>
        {
            const int exStyle = -20, noActivate = 0x08000000, toolWindow = 0x80, clickThrough = 0x20;
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, exStyle, GetWindowLong(handle, exStyle) | noActivate | toolWindow | clickThrough);
        };
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 20;
            Top = area.Top + 20;
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(isError ? 5 : 2.8) };
        timer.Tick += (_, _) => { timer.Stop(); Close(); };
        timer.Start();
        Closed += (_, _) => { timer.Stop(); if (_current == this) _current = null; };
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint window, int index, int value);
}
