using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.IO;
using System.Windows.Threading;
using KinBar.Core.Interop;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

/// <summary>
/// Event-driven top-level window tracker using documented out-of-context SetWinEventHook.
/// Supports both classic Win32 executables and Windows taskbar .lnk shortcuts (including Store/UWP apps).
/// </summary>
public sealed class WindowTrackerService : IDisposable
{
    private static readonly HashSet<string> ExcludedClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow_Dummy"
    };

    private readonly Dispatcher _dispatcher;
    private readonly IconCacheService _iconCache;
    private readonly uint _ownPid;
    private readonly DispatcherTimer _debounceTimer;
    private readonly List<IntPtr> _hooks = [];

    // Keep delegate alive for the lifetime of the hooks so GC never collects it.
    private readonly NativeMethods.WinEventDelegate _winEventCallback;
    private List<PinnedAppEntry> _pinnedApps = [];
    private bool _disposed;

    public bool IsHookActive => _hooks.Count > 0;
    public bool HasMaximizedWindow { get; private set; }
    public IReadOnlyList<RunningAppItem> CurrentItems { get; private set; } = [];
    public event EventHandler<IReadOnlyList<RunningAppItem>>? AppsChanged;
    public event EventHandler<bool>? MaximizedStateChanged;

    public WindowTrackerService(Dispatcher dispatcher, IconCacheService iconCache)
    {
        _dispatcher = dispatcher;
        _iconCache = iconCache;
        _ownPid = (uint)Environment.ProcessId;
        _winEventCallback = OnWinEvent;

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(75)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            RefreshNow();
        };
    }

    public void Start(IReadOnlyList<PinnedAppEntry> pinnedApps)
    {
        _pinnedApps = [.. pinnedApps];

        if (_hooks.Count == 0)
        {
            uint flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
            TryRegisterHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND, flags);
            TryRegisterHook(NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND, flags);
            TryRegisterHook(NativeMethods.EVENT_OBJECT_CREATE, NativeMethods.EVENT_OBJECT_HIDE, flags);
            TryRegisterHook(NativeMethods.EVENT_OBJECT_NAMECHANGE, NativeMethods.EVENT_OBJECT_NAMECHANGE, flags);
        }

        RefreshNow();
    }

    public void UpdatePinnedApps(IReadOnlyList<PinnedAppEntry> pinnedApps)
    {
        _pinnedApps = [.. pinnedApps];
        RefreshNow();
    }

    public void RefreshNow()
    {
        if (_disposed)
        {
            return;
        }

        IntPtr foregroundHwnd = NativeMethods.GetForegroundWindow();
        var runningWindows = new List<RunningAppItem>();
        bool anyMaximized = false;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!IsTaskbarEligibleWindow(hwnd, out uint pid, out string title))
            {
                return true;
            }

            string exePath = NativeMethods.GetProcessExecutablePath(pid);
            if (NativeMethods.GetWindowClassName(hwnd) is "CabinetWClass" or "ExploreWClass")
                exePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            else
            {
                string? id = ShellAppIdentity.ForWindow(hwnd);
                exePath = id?.Contains('!') == true ? @"shell:AppsFolder\" + id : PackageTarget(pid) ?? exePath;
            }
            bool isMinimized = NativeMethods.IsIconic(hwnd);
            if (!isMinimized && NativeMethods.IsZoomed(hwnd))
            {
                anyMaximized = true;
            }
            bool isActive = hwnd == foregroundHwnd && !isMinimized;

            runningWindows.Add(new RunningAppItem
            {
                Key = $"hwnd:{hwnd}",
                Hwnd = hwnd,
                ProcessId = pid,
                Title = title,
                ExecutablePath = exePath,
                IsActive = isActive,
                IsMinimized = isMinimized,
                IsPinned = false,
                IsRunning = true,
                Icon = _iconCache.GetIcon(hwnd, exePath)
            });

            return true;
        }, IntPtr.Zero);

        CurrentItems = Merge(_pinnedApps, runningWindows, _iconCache);
        if (anyMaximized != HasMaximizedWindow)
        {
            HasMaximizedWindow = anyMaximized;
            MaximizedStateChanged?.Invoke(this, anyMaximized);
        }
        AppsChanged?.Invoke(this, CurrentItems);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(nint process, ref uint length, StringBuilder id);

    private static string? PackageTarget(uint pid)
    {
        nint handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0) return null;
        try
        {
            uint length = 256;
            var id = new StringBuilder((int)length);
            return GetApplicationUserModelId(handle, ref length, id) == 0 && id.ToString().Contains('!')
                ? @"shell:AppsFolder\" + id : null;
        }
        finally { NativeMethods.CloseHandle(handle); }
    }

    internal static List<RunningAppItem> Merge(IReadOnlyList<PinnedAppEntry> pins,
        IReadOnlyList<RunningAppItem> windows, IconCacheService icons)
    {
        static bool IsWebApp(PinnedAppEntry pin) =>
            pin.Arguments?.Contains("--app", StringComparison.OrdinalIgnoreCase) == true;
        static bool Matches(PinnedAppEntry pin, RunningAppItem window)
        {
            if (IsWebApp(pin))
            {
                string exe = Path.GetFileName(window.ExecutablePath);
                return (exe is "msedge.exe" or "chrome.exe" or "brave.exe") &&
                    (window.Title.Equals(pin.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                     window.Title.EndsWith(" - " + pin.DisplayName, StringComparison.OrdinalIgnoreCase));
            }
            // Old configurations can still contain the unresolved shell shortcut
            // until the initial asynchronous import finishes.
            if (string.IsNullOrEmpty(pin.ExecutablePath) &&
                string.Equals(Path.GetFileName(pin.ShortcutPath), "File Explorer.lnk", StringComparison.OrdinalIgnoreCase))
                return window.ExecutablePath.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "explorer.exe"), StringComparison.OrdinalIgnoreCase);

            if (pin.ExecutablePath.Equals(@"shell:AppsFolder\Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe!Microsoft.MicrosoftOfficeHub",
                StringComparison.OrdinalIgnoreCase) && window.ExecutablePath.Equals(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    @"Microsoft\Copilot\Application\copilotapp.exe"), StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.IsNullOrEmpty(pin.ExecutablePath))
                return window.Title.Equals(pin.DisplayName, StringComparison.OrdinalIgnoreCase);
            return pin.ExecutablePath.Equals(window.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }

        var groups = new Dictionary<string, List<RunningAppItem>>(StringComparer.OrdinalIgnoreCase);
        var candidates = pins.OrderByDescending(IsWebApp).ToArray();
        foreach (var window in windows)
        {
            var pin = candidates.FirstOrDefault(p => Matches(p, window));
            string key = pin != null ? "pin:" + pin.LaunchTarget :
                string.IsNullOrEmpty(window.ExecutablePath) ||
                Path.GetFileName(window.ExecutablePath).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)
                    ? window.Key : "exe:" + window.ExecutablePath;
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = [];
            group.Add(window);
        }

        static RunningAppItem Representative(List<RunningAppItem> group) =>
            (group.FirstOrDefault(w => w.IsActive) ?? group[0]) with { Windows = group };

        var merged = new List<RunningAppItem>();
        foreach (var pin in pins)
        {
            string key = "pin:" + pin.LaunchTarget;
            // Prefer the original program icon over Explorer's shortcut overlay.
            // Browser apps and custom launchers rely on their own shortcut artwork.
            var icon = !IsWebApp(pin) && (string.IsNullOrWhiteSpace(pin.Arguments) ||
                pin.Arguments.Contains("--source-shortcut-location=taskbar", StringComparison.OrdinalIgnoreCase))
                ? icons.GetIcon(0, pin.ExecutablePath) : null;
            icon ??= icons.GetIcon(0, pin.LaunchTarget);
            var item = groups.Remove(key, out var group) ? Representative(group) :
                new RunningAppItem { Key = key, Title = pin.DisplayName, ExecutablePath = pin.ExecutablePath };
            merged.Add(item with
            {
                Key = key, IsPinned = true, ShortcutPath = pin.ShortcutPath,
                ExecutablePath = pin.ExecutablePath, Arguments = pin.Arguments, Icon = icon ?? item.Icon
            });
        }
        foreach (var (key, group) in groups)
            merged.Add(Representative(group) with { Key = key });
        return merged;
    }

    public void ActivateOrToggleApp(RunningAppItem item)
    {
        if (item.IsRunning && item.Hwnd != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(item.Hwnd, out uint owner);
            if (owner != item.ProcessId)
            {
                RefreshNow();
                var current = CurrentItems.FirstOrDefault(w => w.Key == item.Key);
                if (current == null) return;
                item = current;
            }
        }
        if (!item.IsRunning || item.Hwnd == IntPtr.Zero || !NativeMethods.IsWindow(item.Hwnd))
        {
            LaunchApp(item.LaunchTarget, item.Arguments);
            return;
        }

        if (NativeMethods.IsIconic(item.Hwnd))
        {
            NativeMethods.ShowWindow(item.Hwnd, NativeMethods.SW_RESTORE);
            NativeMethods.SetForegroundWindow(item.Hwnd);
        }
        else if (NativeMethods.GetForegroundWindow() == item.Hwnd ||
                 (item.IsActive && IsKinBarForeground()))
        {
            NativeMethods.ShowWindow(item.Hwnd, NativeMethods.SW_MINIMIZE);
        }
        else
        {
            NativeMethods.SetForegroundWindow(item.Hwnd);
        }

        ScheduleRefresh();
    }

    private bool IsKinBarForeground()
    {
        NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out uint pid);
        return pid == _ownPid;
    }

    public static bool LaunchApp(string targetPathOrShortcut, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(targetPathOrShortcut))
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = targetPathOrShortcut,
                Arguments = targetPathOrShortcut.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : (arguments ?? string.Empty),
                UseShellExecute = true
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void CloseWindow(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
        {
            NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            ScheduleRefresh();
        }
    }

    private void TryRegisterHook(uint minEvent, uint maxEvent, uint flags)
    {
        IntPtr hook = NativeMethods.SetWinEventHook(minEvent, maxEvent, IntPtr.Zero, _winEventCallback, 0, 0, flags);
        if (hook != IntPtr.Zero)
        {
            _hooks.Add(hook);
        }
    }

    private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero || idObject != NativeMethods.OBJID_WINDOW)
        {
            return;
        }

        if (_dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(ScheduleRefresh, DispatcherPriority.Background);
    }

    private void ScheduleRefresh()
    {
        if (_disposed)
        {
            return;
        }

        if (!_debounceTimer.IsEnabled) _debounceTimer.Start();
    }

    private bool IsTaskbarEligibleWindow(IntPtr hwnd, out uint pid, out string title)
    {
        pid = 0;
        title = string.Empty;

        if (!NativeMethods.IsWindowVisible(hwnd))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
        if (pid == 0 || pid == _ownPid)
        {
            return false;
        }

        string className = NativeMethods.GetWindowClassName(hwnd);
        if (IsExcludedWindowClass(className))
        {
            return false;
        }

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
        {
            return false;
        }

        bool isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
        IntPtr owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
        if (owner != IntPtr.Zero && !isAppWindow)
        {
            return false;
        }

        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return false;
        }

        title = NativeMethods.GetWindowTitle(hwnd);
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        return true;
    }

    // Skydive creates a minimized, non-activating taskbar proxy with a per-instance
    // suffix. Its lifetime is independent of the real, switchable app windows.
    internal static bool IsExcludedWindowClass(string className) =>
        ExcludedClassNames.Contains(className) ||
        className.StartsWith("OpenAI.Skydive.Taskbar.", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer.Stop();

        foreach (IntPtr hook in _hooks)
        {
            NativeMethods.UnhookWinEvent(hook);
        }
        _hooks.Clear();
    }
}
