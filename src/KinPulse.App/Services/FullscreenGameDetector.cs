using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace KinPulse.App.Services;

/// <summary>
/// Event-driven fullscreen / borderless fullscreen detector using SetWinEventHook (zero polling, anti-cheat safe).
/// </summary>
public sealed class FullscreenGameDetector : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    private const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "ForegroundStaging"
    };

    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    private readonly Dispatcher _dispatcher;
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly WinEventDelegate _callback;
    private readonly List<IntPtr> _hooks = [];
    private readonly DispatcherTimer _debounceTimer;
    private int _pendingEval;
    private HashSet<string> _ignoredProcesses = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public bool IsFullscreenActive { get; private set; }
    public IntPtr FullscreenMonitorHandle { get; private set; }
    public event Action<bool>? FullscreenChanged;

    public FullscreenGameDetector(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _callback = OnWinEvent;
        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            Interlocked.Exchange(ref _pendingEval, 0);
            Evaluate();
        };
    }

    public void SetIgnoredProcesses(IEnumerable<string>? processNames)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (processNames is not null)
        {
            foreach (string raw in processNames)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string name = raw.Trim();
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    name = Path.GetFileNameWithoutExtension(name);
                if (!string.IsNullOrWhiteSpace(name))
                    set.Add(name);
            }
        }
        Volatile.Write(ref _ignoredProcesses, set);
    }

    public void Start()
    {
        if (_disposed || _hooks.Count > 0) return;
        uint flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
        TryHook(EVENT_SYSTEM_FOREGROUND, flags);
        TryHook(EVENT_SYSTEM_MOVESIZEEND, flags);
        TryHook(EVENT_SYSTEM_MINIMIZESTART, flags);
        TryHook(EVENT_SYSTEM_MINIMIZEEND, flags);
        Evaluate();
    }

    private void TryHook(uint ev, uint flags)
    {
        IntPtr h = SetWinEventHook(ev, ev, IntPtr.Zero, _callback, 0, 0, flags);
        if (h != IntPtr.Zero) _hooks.Add(h);
    }

    private void OnWinEvent(IntPtr hHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _pendingEval, 1) == 0)
        {
            _dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }, DispatcherPriority.Background);
        }
    }

    public void Evaluate()
    {
        if (_disposed) return;
        var (active, monitor) = CheckForegroundFullscreen();
        if (active == IsFullscreenActive && monitor == FullscreenMonitorHandle) return;
        IsFullscreenActive = active;
        FullscreenMonitorHandle = monitor;
        FullscreenChanged?.Invoke(active);
    }

    private (bool Active, IntPtr Monitor) CheckForegroundFullscreen()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || !IsWindowVisible(fg) || IsIconic(fg))
                return (false, IntPtr.Zero);

            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == _ownPid) return (false, IntPtr.Zero);

            var cls = new StringBuilder(128);
            if (GetClassName(fg, cls, cls.Capacity) > 0 && ShellClasses.Contains(cls.ToString()))
                return (false, IntPtr.Zero);

            var ignored = Volatile.Read(ref _ignoredProcesses);
            if (ignored.Count > 0)
            {
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    if (ignored.Contains(proc.ProcessName))
                        return (false, IntPtr.Zero);
                }
                catch { }
            }

            if (!GetWindowRect(fg, out var rc)) return (false, IntPtr.Zero);
            IntPtr hMon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
            if (hMon == IntPtr.Zero) return (false, IntPtr.Zero);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMon, ref mi)) return (false, IntPtr.Zero);

            var m = mi.rcMonitor;
            bool covers = rc.Left <= m.Left + 2 && rc.Top <= m.Top + 2 &&
                          rc.Right >= m.Right - 2 && rc.Bottom >= m.Bottom - 2;
            return (covers, covers ? hMon : IntPtr.Zero);
        }
        catch
        {
            return (false, IntPtr.Zero);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer.Stop();
        foreach (var h in _hooks)
            try { UnhookWinEvent(h); } catch { }
        _hooks.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
