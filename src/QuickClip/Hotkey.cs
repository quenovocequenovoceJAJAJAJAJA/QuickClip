using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace QuickClip;

/// <summary>A key that works in every program, including games.</summary>
public sealed class Hotkey : IDisposable
{
    private const int Id = 1;
    private readonly HwndSource _window;
    private bool _registered;

    public event Action? Pressed;

    public Hotkey()
    {
        _window = new HwndSource(new HwndSourceParameters("QuickClip hotkey") { ParentWindow = -3 }); // message-only window
        _window.AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
        {
            if (message == 0x0312) { handled = true; Pressed?.Invoke(); }
            return 0;
        });
    }

    /// <summary>False if another program already owns this key.</summary>
    public bool Register(uint modifiers, uint key)
    {
        Unregister();
        const uint noRepeat = 0x4000;
        return _registered = RegisterHotKey(_window.Handle, Id, modifiers | noRepeat, key);
    }

    public void Unregister()
    {
        if (_registered) UnregisterHotKey(_window.Handle, Id);
        _registered = false;
    }

    public static string Describe(uint modifiers, uint key)
    {
        var text = "";
        if ((modifiers & 2) != 0) text += "Ctrl + ";
        if ((modifiers & 1) != 0) text += "Alt + ";
        if ((modifiers & 4) != 0) text += "Shift + ";
        var k = KeyInterop.KeyFromVirtualKey((int)key);
        return text + k switch
        {
            >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
            Key.Snapshot => "Print Screen",
            Key.Next => "Page Down",
            Key.Prior => "Page Up",
            _ => k.ToString(),
        };
    }

    public void Dispose()
    {
        Unregister();
        _window.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
}
