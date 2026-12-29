using System.Diagnostics;
using System.Runtime.InteropServices;
using KinBar.Core.Interop;

namespace KinBar.Core.Services;

/// <summary>
/// Hides Windows' native volume OSD flyout when KinBar's inline volume HUD is active.
/// Uses an out-of-context EVENT_OBJECT_SHOW hook gated to active volume adjustments plus
/// FindWindowEx enumeration to reach Windows 11 ZBID shell band windows.
/// </summary>
public static class NativeVolumeOsdSuppressor
{
    private const int SW_HIDE = 0;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;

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
    // Keep delegate rooted statically so GC never collects it while the hook is active.
    private static readonly NativeMethods.WinEventDelegate ShowEventDelegate = OnWinEvent;
    private static IntPtr _hook;
    private static long _suppressUntilTick;
    private static int _generation;

    public static void Start()
    {
        lock (HookLock)
        {
            if (_hook != IntPtr.Zero) return;
            _hook = NativeMethods.SetWinEventHook(
                EVENT_OBJECT_SHOW,
                EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                ShowEventDelegate,
                0,
                0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }
    }

    public static void Stop()
    {
        lock (HookLock)
        {
            if (_hook == IntPtr.Zero) return;
            NativeMethods.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }

    public static void ScheduleHide()
    {
        int gen = Interlocked.Increment(ref _generation);
        Volatile.Write(ref _suppressUntilTick, Environment.TickCount64 + 1400);
        TryHideOsdOnce(asyncOnly: true);

        _ = Task.Run(async () =>
        {
            int[] delaysMs = [15, 45, 95, 180, 320];
            foreach (int delay in delaysMs)
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (Volatile.Read(ref _generation) != gen) return;
                TryHideOsdOnce(asyncOnly: false);
            }
        });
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
                    HideHwnd(hwnd, asyncOnly);
                    return true;
                }
                return false;
            }

            if (string.Equals(cls, "XamlExplorerHostIslandWindow", StringComparison.Ordinal) &&
                IsWindows11VolumeOsd(hwnd))
            {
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
}
