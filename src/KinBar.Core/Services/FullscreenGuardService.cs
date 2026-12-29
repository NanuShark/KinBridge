using System.Runtime.InteropServices;
using System.Windows.Threading;
using KinBar.Core.Interop;

namespace KinBar.Core.Services;

public sealed class FullscreenStateChangedEventArgs(bool isFullscreenActive, IntPtr monitorHandle) : EventArgs
{
    public bool IsFullscreenActive { get; } = isFullscreenActive;
    public IntPtr MonitorHandle { get; } = monitorHandle;
}

/// <summary>
/// Event-driven fullscreen/game detector using SetWinEventHook + SHQueryUserNotificationState.
/// Zero polling timers for ~0% idle CPU.
/// </summary>
public sealed class FullscreenGuardService : IDisposable
{
    private static readonly HashSet<string> DesktopShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "ForegroundStaging"
    };

    private readonly Dispatcher _dispatcher;
    private readonly uint _ownPid;
    private readonly NativeMethods.WinEventDelegate _callback;
    private readonly List<IntPtr> _hooks = [];
    private bool _disposed;
    private bool _enabled = true;

    public bool IsHookActive => _hooks.Count > 0;
    public bool IsFullscreenActive { get; private set; }
    public IntPtr FullscreenMonitorHandle { get; private set; }

    public event EventHandler<FullscreenStateChangedEventArgs>? FullscreenStateChanged;

    public FullscreenGuardService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _ownPid = (uint)Environment.ProcessId;
        _callback = OnWinEvent;
    }

    public void Start(bool enabled)
    {
        _enabled = enabled;
        if (_hooks.Count == 0)
        {
            uint flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
            TryHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND, flags);
            TryHook(NativeMethods.EVENT_SYSTEM_MOVESIZEEND, NativeMethods.EVENT_SYSTEM_MOVESIZEEND, flags);
            TryHook(NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, flags);
        }

        Evaluate();
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (!enabled)
        {
            UpdateState(false, IntPtr.Zero);
        }
        else
        {
            Evaluate();
        }
    }

    public void Evaluate()
    {
        if (_disposed || !_enabled)
        {
            UpdateState(false, IntPtr.Zero);
            return;
        }

        IntPtr foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            UpdateState(false, IntPtr.Zero);
            return;
        }

        NativeMethods.GetWindowThreadProcessId(foreground, out uint pid);
        if (pid == 0 || pid == _ownPid)
        {
            UpdateState(false, IntPtr.Zero);
            return;
        }

        string className = NativeMethods.GetWindowClassName(foreground);
        if (DesktopShellClasses.Contains(className))
        {
            UpdateState(false, IntPtr.Zero);
            return;
        }

        IntPtr monitor = NativeMethods.MonitorFromWindow(foreground, NativeMethods.MONITOR_DEFAULTTONEAREST);

        // 1. Check documented shell notification state (D3D fullscreen games, presentation mode, etc.)
        if (NativeMethods.SHQueryUserNotificationState(out var state) == 0 &&
            state is NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
        {
            UpdateState(true, monitor);
            return;
        }

        // 2. Check if foreground window covers the entire physical monitor rect (borderless fullscreen games/video)
        if (NativeMethods.GetWindowRect(foreground, out var winRect) && monitor != IntPtr.Zero)
        {
            var mi = new NativeMethods.MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
            };

            if (NativeMethods.GetMonitorInfo(monitor, ref mi))
            {
                bool coversMonitor =
                    winRect.Left <= mi.rcMonitor.Left &&
                    winRect.Top <= mi.rcMonitor.Top &&
                    winRect.Right >= mi.rcMonitor.Right &&
                    winRect.Bottom >= mi.rcMonitor.Bottom;

                UpdateState(coversMonitor, coversMonitor ? monitor : IntPtr.Zero);
                return;
            }
        }

        UpdateState(false, IntPtr.Zero);
    }

    private void UpdateState(bool isFullscreen, IntPtr monitorHandle)
    {
        if (IsFullscreenActive == isFullscreen && FullscreenMonitorHandle == monitorHandle)
        {
            return;
        }

        IsFullscreenActive = isFullscreen;
        FullscreenMonitorHandle = monitorHandle;
        FullscreenStateChanged?.Invoke(this, new FullscreenStateChangedEventArgs(isFullscreen, monitorHandle));
    }

    private void TryHook(uint minEvent, uint maxEvent, uint flags)
    {
        IntPtr h = NativeMethods.SetWinEventHook(minEvent, maxEvent, IntPtr.Zero, _callback, 0, 0, flags);
        if (h != IntPtr.Zero)
        {
            _hooks.Add(h);
        }
    }

    private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed || !_enabled || hwnd == IntPtr.Zero || idObject != NativeMethods.OBJID_WINDOW)
        {
            return;
        }

        // Ignore location changes for non-foreground windows to stay whisper-quiet.
        if (eventType == NativeMethods.EVENT_OBJECT_LOCATIONCHANGE && hwnd != NativeMethods.GetForegroundWindow())
        {
            return;
        }

        if (!_dispatcher.HasShutdownStarted)
        {
            _dispatcher.BeginInvoke(Evaluate, DispatcherPriority.Background);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (IntPtr h in _hooks)
        {
            NativeMethods.UnhookWinEvent(h);
        }
        _hooks.Clear();
    }
}
