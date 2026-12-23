using System.Diagnostics;
using System.Windows;
using QuickClip.Engine;
using Velopack;

namespace QuickClip;

public static class Program
{
    private const string InstanceName = "QuickClip-3E1B5C7A";

    [STAThread]
    public static void Main(string[] args)
    {
        // Must be first: the installer and updater start the app with special arguments that are handled here.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => Autostart.Set(false))
            .Run();

        using var mutex = new Mutex(false, InstanceName);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + "-show");
        bool first;
        // After an update the old copy may need a moment to close.
        try { first = mutex.WaitOne(args.Contains("--updated") ? 10000 : 0); }
        catch (AbandonedMutexException) { first = true; }
        if (!first)
        {
            showSignal.Set();
            return;
        }

        Log.Write($"--- {AppInfo.Name} {AppInfo.Version} on {Environment.OSVersion.VersionString}, {Environment.ProcessorCount} threads");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Crash: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write($"Background error: {e.Exception}"); e.SetObserved(); };

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, ThemeMode = ThemeMode.Dark };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write($"Window error: {e.Exception}");
            e.Handled = true;
        };

        using var controller = new AppController(args.Contains("--background"), args.Contains("--updated"));
        var listener = ThreadPool.RegisterWaitForSingleObject(showSignal,
            (_, _) => app.Dispatcher.BeginInvoke(controller.ShowClips), null, -1, false);
        app.Startup += (_, _) => controller.Start();
        app.SessionEnding += (_, _) => controller.Dispose();
        app.Run();
        listener.Unregister(null);
        mutex.ReleaseMutex();
    }

    public static void OpenInShell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.IO.FileNotFoundException)
        {
            Log.Write($"Could not open {target}: {e.Message}");
        }
    }
}
