using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.Engine;
using QuickClip.UI;

// UiShot <clips folder> <output folder>: draws the windows off-screen and saves pictures of them.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var app = new Application { ThemeMode = ThemeMode.Dark, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                await Shoot(new SettingsWindow(new Settings { ClipsFolder = @"C:\Users\Player\Videos\QuickClip" }), Path.Combine(args[1], "settings.png"), 500);
                await Shoot(new ClipsWindow(new Settings { ClipsFolder = args[0] }, () => { }), Path.Combine(args[1], "clips.png"), 3000);
                await Shoot(new LinkWindow("clip.mp4", 0, 12.4, new Settings()), Path.Combine(args[1], "link.png"), 500);
                await Trim(args[0]);
            }
            catch (Exception e) { Console.WriteLine(e); }
            app.Shutdown();
        };
        app.Run();
    }

    /// <summary>Drags nothing, but does what the trim handles and the export button do.</summary>
    private static async Task Trim(string folder)
    {
        AppPaths.Ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        var w = new ClipsWindow(new Settings { ClipsFolder = folder }, () => { }) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false };
        w.Show();
        await Task.Delay(2000);
        var strip = (Timeline)w.FindName("Strip");
        strip.SetEnd(5.25);
        strip.SetStart(2);
        var button = (System.Windows.Controls.Button)w.FindName("ExportButton");
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        for (var i = 0; i < 300 && !button.IsEnabled; i++) await Task.Delay(100);
        await Task.Delay(2000);
        Console.WriteLine($"Trimmed copy: {strip.Length:0.00}s (wanted 3.25s), {((System.Windows.Controls.TextBlock)w.FindName("Status")).Text}");

        // Refreshing the list must not disturb the trim someone is working on.
        strip.SetStart(1);
        w.Reload(null);
        await Task.Delay(1000);
        Console.WriteLine(strip.Start == 1 ? "pass  refresh keeps the trim" : "FAIL  refresh lost the trim");
        w.Close();
    }

    private static async Task Shoot(Window w, string path, int wait)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        (w.Left, w.Top, w.ShowActivated, w.ShowInTaskbar) = (-30000, -30000, false, false);
        w.Show();
        await Task.Delay(wait);
        await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)w.Content;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(32, 32, 32)), null, new Rect(content.RenderSize));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None }, null, new Rect(content.RenderSize));
        }
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
        w.Close();
    }
}
