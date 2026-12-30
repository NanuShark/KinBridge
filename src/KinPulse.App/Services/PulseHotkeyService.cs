using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace KinPulse.App.Services;

/// <summary>
/// AV-friendly global hotkeys via RegisterHotKey on a message-only HwndSource (zero hooks, zero polling).
/// Ctrl+Alt+G: Toggle HUD visibility.
/// Ctrl+Alt+L: Toggle click-through lock (move mode).
/// </summary>
public sealed class PulseHotkeyService : IDisposable
{
    private static readonly IntPtr HWND_MESSAGE = new(-3);
    private const int HotkeyToggleVisible = 1;
    private const int HotkeyToggleLock = 2;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_G = 0x47;
    private const uint VK_L = 0x4C;
    private const int WM_HOTKEY = 0x0312;

    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _regVisible;
    private bool _regLock;
    private bool _disposed;

    public event Action? ToggleVisibilityRequested;
    public event Action? ToggleLockRequested;

    public void Start()
    {
        if (_disposed || _source is not null) return;

        var parameters = new HwndSourceParameters("KinPulseHotkeySink")
        {
            ParentWindow = HWND_MESSAGE,
            Width = 0,
            Height = 0
        };

        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);

        try { _regVisible = RegisterHotKey(_hwnd, HotkeyToggleVisible, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_G); } catch { }
        try { _regLock = RegisterHotKey(_hwnd, HotkeyToggleLock, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_L); } catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyToggleVisible)
            {
                handled = true;
                ToggleVisibilityRequested?.Invoke();
            }
            else if (id == HotkeyToggleLock)
            {
                handled = true;
                ToggleLockRequested?.Invoke();
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            if (_regVisible) try { UnregisterHotKey(_hwnd, HotkeyToggleVisible); } catch { }
            if (_regLock) try { UnregisterHotKey(_hwnd, HotkeyToggleLock); } catch { }
        }
        _source?.RemoveHook(WndProc);
        _source?.Dispose();
        _source = null;
        _hwnd = IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
