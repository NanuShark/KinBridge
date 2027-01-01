using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using KinBar.Core.Interop;

namespace KinBar.Core.Services;

/// <summary>
/// Hides Windows' native volume OSD flyout when KinBar's inline volume HUD is active.
/// Intercepts VK_VOLUME_* via AV-friendly RegisterHotKey on a message-only HwndSource so
/// Windows never spawns the native OSD at all, with out-of-context EVENT_OBJECT_SHOW and
/// EVENT_OBJECT_UNCLOAKED WinEvent hooks plus cached HWND hiding as a fast fallback.
/// </summary>
public static class NativeVolumeOsdSuppressor
{
    private const int SW_HIDE = 0;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint EVENT_OBJECT_UNCLOAKED = 0x8018;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;

    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_VOLUME_MUTE = 0xAD;
    private const uint VK_VOLUME_DOWN = 0xAE;
    private const uint VK_VOLUME_UP = 0xAF;
    private const int HotkeyIdMute = 0x4B01;
    private const int HotkeyIdDown = 0x4B02;
    private const int HotkeyIdUp = 0x4B03;

    private static readonly string[] AllowedProcessNames =
    [
        "explorer",
        "ShellHost",
        "ShellExperienceHost"
    ];

    private static readonly string[] BlockedTitles =
    [
        "Task Switching",
        "Task View",
        "Snap Assist",
        "Start",
        "Search",
        "Widgets",
        "Notification Center",
        "Quick Settings"
    ];

    private static readonly object HookLock = new();
    // Keep delegate rooted statically so GC never collects it while the hooks are active.
    private static readonly NativeMethods.WinEventDelegate ShowEventDelegate = OnWinEvent;
    private static IntPtr _showHook;
    private static IntPtr _uncloakHook;
    private static IntPtr _cachedOsdHwnd;
    private static HwndSource? _hotkeySource;
    private static bool _regMute;
    private static bool _regDown;
    private static bool _regUp;
    private static Action<VolumeSnapshot>? _onHotkeyVolumeChanged;
    private static long _suppressUntilTick;
    private static int _generation;

    public static void Start() => Start(null);

    public static void Start(Action<VolumeSnapshot>? onHotkeyVolumeChanged)
    {
        lock (HookLock)
        {
            _onHotkeyVolumeChanged = onHotkeyVolumeChanged;

            if (_showHook == IntPtr.Zero)
            {
                _showHook = NativeMethods.SetWinEventHook(
                    EVENT_OBJECT_SHOW,
                    EVENT_OBJECT_SHOW,
                    IntPtr.Zero,
                    ShowEventDelegate,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }

            if (_uncloakHook == IntPtr.Zero)
            {
                _uncloakHook = NativeMethods.SetWinEventHook(
                    EVENT_OBJECT_UNCLOAKED,
                    EVENT_OBJECT_UNCLOAKED,
                    IntPtr.Zero,
                    ShowEventDelegate,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }

            if (_hotkeySource is null)
            {
                try
                {
                    var parameters = new HwndSourceParameters("KinBarVolumeHotkey")
                    {
                        ParentWindow = new IntPtr(-3), // HWND_MESSAGE
                        WindowStyle = 0,
                        Width = 0,
                        Height = 0
                    };
                    var src = new HwndSource(parameters);
                    src.AddHook(HotkeyWndProc);
                    _hotkeySource = src;

                    _regMute = RegisterHotKey(src.Handle, HotkeyIdMute, MOD_NOREPEAT, VK_VOLUME_MUTE);
                    _regDown = RegisterHotKey(src.Handle, HotkeyIdDown, 0, VK_VOLUME_DOWN);
                    _regUp = RegisterHotKey(src.Handle, HotkeyIdUp, 0, VK_VOLUME_UP);
                }
                catch
                {
                    DisposeHotkeySourceLocked();
                }
            }
        }
    }

    public static void Stop()
    {
        lock (HookLock)
        {
            _onHotkeyVolumeChanged = null;
            Volatile.Write(ref _cachedOsdHwnd, IntPtr.Zero);

            if (_showHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_showHook);
                _showHook = IntPtr.Zero;
            }
            if (_uncloakHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_uncloakHook);
                _uncloakHook = IntPtr.Zero;
            }

            DisposeHotkeySourceLocked();
        }
    }

    private static void DisposeHotkeySourceLocked()
    {
        var src = _hotkeySource;
        if (src is null) return;
        _hotkeySource = null;

        void Cleanup()
        {
            try
            {
                IntPtr h = src.Handle;
                if (h != IntPtr.Zero)
                {
                    if (_regMute) try { UnregisterHotKey(h, HotkeyIdMute); } catch { }
                    if (_regDown) try { UnregisterHotKey(h, HotkeyIdDown); } catch { }
                    if (_regUp) try { UnregisterHotKey(h, HotkeyIdUp); } catch { }
                }
            }
            catch { }
            _regMute = _regDown = _regUp = false;
            try
            {
                src.RemoveHook(HotkeyWndProc);
                src.Dispose();
            }
            catch { }
        }

        try
        {
            if (src.Dispatcher is { HasShutdownStarted: false, HasShutdownFinished: false } d && !d.CheckAccess())
                d.Invoke(Cleanup);
            else
                Cleanup();
        }
        catch
        {
            _regMute = _regDown = _regUp = false;
        }
    }

    private static IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = unchecked((int)wParam.ToInt64());
            VolumeSnapshot? snap = id switch
            {
                HotkeyIdUp => SystemVolumeService.AdjustVolumeStep(+2),
                HotkeyIdDown => SystemVolumeService.AdjustVolumeStep(-2),
                HotkeyIdMute => SystemVolumeService.ToggleMute(),
                _ => null
            };
            if (id is HotkeyIdUp or HotkeyIdDown or HotkeyIdMute && snap is { } s)
            {
                handled = true;
                Action<VolumeSnapshot>? callback;
                lock (HookLock) callback = _onHotkeyVolumeChanged;
                callback?.Invoke(s);
            }
        }
        return IntPtr.Zero;
    }

    public static void ScheduleHide()
    {
        int gen = Interlocked.Increment(ref _generation);
        Volatile.Write(ref _suppressUntilTick, Environment.TickCount64 + 1400);
        HideCachedOsd(asyncOnly: true);
        TryHideOsdOnce(asyncOnly: true);

        _ = Task.Run(async () =>
        {
            int[] delaysMs = [8, 25, 60, 130, 250];
            foreach (int delay in delaysMs)
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (Volatile.Read(ref _generation) != gen) return;
                HideCachedOsd(asyncOnly: false);
                TryHideOsdOnce(asyncOnly: false);
            }
        });
    }

    private static bool IsOsdWindowClass(IntPtr hwnd)
    {
        string cls = NativeMethods.GetWindowClassName(hwnd);
        return string.Equals(cls, "XamlExplorerHostIslandWindow", StringComparison.Ordinal) ||
               string.Equals(cls, "NativeHWNDHost", StringComparison.Ordinal);
    }

    private static void HideCachedOsd(bool asyncOnly)
    {
        IntPtr cached = Volatile.Read(ref _cachedOsdHwnd);
        if (cached == IntPtr.Zero) return;
        if (!NativeMethods.IsWindow(cached) || !IsOsdWindowClass(cached))
        {
            Volatile.Write(ref _cachedOsdHwnd, IntPtr.Zero);
            return;
        }
        if (NativeMethods.IsWindowVisible(cached))
            HideHwnd(cached, asyncOnly);
    }

    private static void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (idObject != OBJID_WINDOW || hwnd == IntPtr.Zero) return;
        if (Environment.TickCount64 > Volatile.Read(ref _suppressUntilTick)) return;

        if (hwnd == Volatile.Read(ref _cachedOsdHwnd))
        {
            if (NativeMethods.IsWindow(hwnd) && IsOsdWindowClass(hwnd))
                HideHwnd(hwnd, asyncOnly: true);
            else
                Volatile.Write(ref _cachedOsdHwnd, IntPtr.Zero);
            return;
        }

        TryHideCandidate(hwnd, asyncOnly: true);
    }

    public static bool TryHideOsdOnce(bool asyncOnly = false)
    {
        bool hidAny = false;
        try
        {
            // FindWindowEx traverses Windows 11 ZBID shell band windows that EnumWindows can skip.
            IntPtr hwnd = IntPtr.Zero;
            while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, "XamlExplorerHostIslandWindow", null)) != IntPtr.Zero)
            {
                if (TryHideCandidate(hwnd, asyncOnly))
                    hidAny = true;
            }

            hwnd = IntPtr.Zero;
            while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, "NativeHWNDHost", null)) != IntPtr.Zero)
            {
                if (TryHideCandidate(hwnd, asyncOnly))
                    hidAny = true;
            }
        }
        catch { }

        return hidAny;
    }

    private static bool TryHideCandidate(IntPtr hwnd, bool asyncOnly = false)
    {
        try
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return false;

            string cls = NativeMethods.GetWindowClassName(hwnd);
            if (string.Equals(cls, "NativeHWNDHost", StringComparison.Ordinal))
            {
                if (FindWindowEx(hwnd, IntPtr.Zero, "DirectUIHWND", null) != IntPtr.Zero)
                {
                    Volatile.Write(ref _cachedOsdHwnd, hwnd);
                    HideHwnd(hwnd, asyncOnly);
                    return true;
                }
                return false;
            }

            if (string.Equals(cls, "XamlExplorerHostIslandWindow", StringComparison.Ordinal) &&
                IsWindows11VolumeOsd(hwnd))
            {
                Volatile.Write(ref _cachedOsdHwnd, hwnd);
                HideHwnd(hwnd, asyncOnly);
                return true;
            }
        }
        catch { }

        return false;
    }

    private static void HideHwnd(IntPtr hwnd, bool asyncOnly = false)
    {
        ShowWindowAsync(hwnd, SW_HIDE);
        if (asyncOnly) return;
        NativeMethods.ShowWindow(hwnd, SW_HIDE);
        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | SWP_HIDEWINDOW);
    }

    private static bool IsWindows11VolumeOsd(IntPtr hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            bool allowed = false;
            foreach (string name in AllowedProcessNames)
            {
                if (string.Equals(proc.ProcessName, name, StringComparison.OrdinalIgnoreCase))
                {
                    allowed = true;
                    break;
                }
            }
            if (!allowed) return false;
        }
        catch
        {
            return false;
        }

        string title = NativeMethods.GetWindowTitle(hwnd);
        foreach (string blocked in BlockedTitles)
        {
            if (string.Equals(title, blocked, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (title.Contains("Volume", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Hardware", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(title))
            return false;

        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
            return false;

        int width = rect.Width;
        int height = rect.Height;
        if (width < 100 || width > 650 || height < 28 || height > 220 || width <= height * 1.4)
            return false;

        var mon = DwmGlassHelper.ForAnchor(rect).MonitorRect;
        int monWidth = Math.Max(1, mon.Width);
        int monHeight = Math.Max(1, mon.Height);
        double winCenterX = rect.Left + width / 2.0;
        double monCenterX = mon.Left + monWidth / 2.0;

        if (Math.Abs(winCenterX - monCenterX) > monWidth * 0.25)
            return false;

        return rect.Top >= mon.Top + monHeight * 0.50;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
