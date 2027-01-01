using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using KinBar.Core.Interop;
using Microsoft.Win32;

namespace KinBar.Core.Services;

public sealed record TrayItemEntry(
    string Name,
    string Tooltip,
    string? ExecutablePath,
    BitmapSource? Icon,
    bool IsLiveUia,
    bool IsFromOverflow,
    int? ProcessId,
    AutomationElement? UiaElement,
    HostedTrayIcon? HostedIcon = null);

public sealed record TrayDiscoveryResult(
    IReadOnlyList<TrayItemEntry> Items,
    int LiveHostedCount,
    int FallbackCount);

/// <summary>
/// Pure KinBar system tray aggregator.
/// Tier 1: live icons captured directly by TrayHostService (real HICON, tooltip, left/double/right-click menus).
/// Tier 2: read-only UIA scan for any icon whose app ignored TaskbarCreated.
/// Tier 3: running apps registered in HKCU\Control Panel\NotifyIconSettings.
/// </summary>
public static class WindowsTrayService
{
    private const string NotifyIconRegistryPath = @"Control Panel\NotifyIconSettings";

    private static readonly ConcurrentDictionary<string, string?> KnownFolderCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> IgnoredExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe",
        "svchost.exe",
        "ApplicationFrameHost.exe",
        "ShellExperienceHost.exe",
        "SearchHost.exe",
        "TextInputHost.exe",
        "SystemSettings.exe",
        "VSNgenRunner.exe",
        "StartMenuExperienceHost.exe",
        "RuntimeBroker.exe",
        "conhost.exe",
        "csrss.exe",
        "dwm.exe",
        "winlogon.exe",
        "SecurityHealthSystray.exe"
    };

    private static readonly string[] IgnoredChromeNames =
    [
        "start",
        "search",
        "task view",
        "widgets",
        "copilot",
        "show hidden icons",
        "notification chevron",
        "system clock",
        "quick settings",
        "notification center",
        "show desktop",
        "desktop",
        "touch keyboard",
        "pen menu",
        "virtual touchpad",
        "taskbar"
    ];

    private static readonly string[] IgnoredChromeAutomationIds =
    [
        "StartButton",
        "SearchButton",
        "TaskViewButton",
        "WidgetsButton",
        "CopilotButton",
        "SystemTray.ShowHiddenIconsButton",
        "SystemTrayIcon",
        "NotificationCenterButton",
        "ControlCenterButton",
        "ClockButton",
        "ShowDesktopButton",
        "InputIndicatorButton"
    ];

    private sealed record RegistryTrayInfo(string ExecutablePath, string Tooltip, bool IsPromoted);
    private sealed record RunningProcessInfo(int Pid, string ExePath, IntPtr MainWindowHandle, string ProcessName);

    public static TrayDiscoveryResult DiscoverTrayIcons(
        IconCacheService iconCache,
        TrayHostService? trayHost = null,
        bool includeSelf = false)
    {
        var hostedItems = new List<TrayItemEntry>();
        var fallbackItems = new List<TrayItemEntry>();
        var seenExePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Tier 1: Live icons captured directly by KinBar's TrayHostService.
        if (trayHost is not null)
        {
            foreach (var hosted in trayHost.GetActiveIcons())
            {
                string? exePath = hosted.ExecutablePath;
                if (!includeSelf && !string.IsNullOrWhiteSpace(exePath) &&
                    string.Equals(Path.GetFileName(exePath), "KinBar.App.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string displayName = NormalizeDisplayName(hosted.Tooltip, exePath);
                BitmapSource? icon = hosted.Icon;
                if (icon is null && !string.IsNullOrWhiteSpace(exePath))
                    icon = iconCache.GetIcon(hosted.OwnerHwnd, exePath);

                var entry = new TrayItemEntry(
                    Name: displayName,
                    Tooltip: string.IsNullOrWhiteSpace(hosted.Tooltip) ? displayName : hosted.Tooltip,
                    ExecutablePath: exePath,
                    Icon: icon,
                    IsLiveUia: false,
                    IsFromOverflow: true,
                    ProcessId: hosted.OwnerPid != 0 ? (int)hosted.OwnerPid : null,
                    UiaElement: null,
                    HostedIcon: hosted);

                AddUnique(entry, hostedItems, seenExePaths, seenNames);
            }
        }

        // Gather registry + running process metadata for Tier 2 and Tier 3 fallbacks.
        var registryEntries = ReadNotifyIconRegistry();
        var runningProcesses = SnapshotRunningProcesses();
        var byExePath = new Dictionary<string, RunningProcessInfo>(StringComparer.OrdinalIgnoreCase);
        var byProcessName = new Dictionary<string, List<RunningProcessInfo>>(StringComparer.OrdinalIgnoreCase);

        foreach (var proc in runningProcesses)
        {
            if (!string.IsNullOrWhiteSpace(proc.ExePath))
                byExePath.TryAdd(proc.ExePath, proc);
            if (!string.IsNullOrWhiteSpace(proc.ProcessName))
            {
                if (!byProcessName.TryGetValue(proc.ProcessName, out var list))
                {
                    list = [];
                    byProcessName[proc.ProcessName] = list;
                }
                list.Add(proc);
            }
        }

        // Tier 2: Read-only UIA scan for apps that ignore TaskbarCreated.
        var explorerWindows = FindExplorerTrayWindows();
        if (explorerWindows.OverflowWindow != IntPtr.Zero)
        {
            foreach (var item in ReadUiaButtons(explorerWindows.OverflowWindow, isOverflow: true, registryEntries, byExePath, byProcessName, iconCache, includeSelf))
                AddUnique(item, fallbackItems, seenExePaths, seenNames);
        }
        if (explorerWindows.ShellTray != IntPtr.Zero)
        {
            foreach (var item in ReadUiaButtons(explorerWindows.ShellTray, isOverflow: false, registryEntries, byExePath, byProcessName, iconCache, includeSelf))
                AddUnique(item, fallbackItems, seenExePaths, seenNames);
        }

        // Tier 3: Running apps registered in HKCU\Control Panel\NotifyIconSettings.
        foreach (var reg in registryEntries)
        {
            if (string.IsNullOrWhiteSpace(reg.ExecutablePath)) continue;
            string fileName = Path.GetFileName(reg.ExecutablePath);
            if (IgnoredExecutables.Contains(fileName)) continue;
            if (!includeSelf && string.Equals(fileName, "KinBar.App.exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (!byExePath.TryGetValue(reg.ExecutablePath, out var running)) continue;
            if (seenExePaths.Contains(reg.ExecutablePath)) continue;

            string displayName = NormalizeDisplayName(reg.Tooltip, reg.ExecutablePath);
            if (seenNames.Contains(displayName)) continue;

            BitmapSource? icon = iconCache.GetIcon(running.MainWindowHandle, reg.ExecutablePath);
            var entry = new TrayItemEntry(
                Name: displayName,
                Tooltip: string.IsNullOrWhiteSpace(reg.Tooltip) ? displayName : reg.Tooltip,
                ExecutablePath: reg.ExecutablePath,
                Icon: icon,
                IsLiveUia: false,
                IsFromOverflow: !reg.IsPromoted,
                ProcessId: running.Pid,
                UiaElement: null);

            AddUnique(entry, fallbackItems, seenExePaths, seenNames);
        }

        var ordered = new List<TrayItemEntry>(hostedItems.Count + fallbackItems.Count);
        ordered.AddRange(hostedItems.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase));
        ordered.AddRange(fallbackItems.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase));

        return new TrayDiscoveryResult(ordered, hostedItems.Count, fallbackItems.Count);
    }

    public static bool HandleTrayClick(TrayItemEntry item, TrayMouseAction action, Point? cursorScreenPx = null)
    {
        if (item.HostedIcon is not null)
        {
            if (TrayHostService.SendIconClick(item.HostedIcon, action, cursorScreenPx))
                return true;
            if (action is TrayMouseAction.LeftClick or TrayMouseAction.DoubleClick)
                return InvokeTrayItem(item);
            return false;
        }

        if (action == TrayMouseAction.RightClick)
            return false;

        return InvokeTrayItem(item);
    }

    public static bool InvokeTrayItem(TrayItemEntry item)
    {
        if (item.HostedIcon is not null)
        {
            if (TrayHostService.SendIconClick(item.HostedIcon, TrayMouseAction.LeftClick))
                return true;
        }

        if (item.UiaElement is not null)
        {
            try
            {
                if (item.UiaElement.TryGetCurrentPattern(InvokePattern.Pattern, out object patternObj) &&
                    patternObj is InvokePattern invoke)
                {
                    invoke.Invoke();
                    return true;
                }
            }
            catch
            {
                // Fall back to process activation / window focus below.
            }
        }

        if (item.ProcessId is int pid)
        {
            try
            {
                using Process proc = Process.GetProcessById(pid);
                IntPtr hwnd = proc.MainWindowHandle;
                if (hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
                {
                    // Restoring an already visible window also drops its maximized or snapped layout.
                    if (NativeMethods.IsIconic(hwnd))
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                    NativeMethods.SetForegroundWindow(hwnd);
                    return true;
                }
            }
            catch
            {
                // Process may have exited or be tray-only with no main window.
            }
        }

        if (!string.IsNullOrWhiteSpace(item.ExecutablePath) && File.Exists(item.ExecutablePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo(item.ExecutablePath) { UseShellExecute = true });
                return true;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public static bool QuitTrayItem(TrayItemEntry item, bool force = false)
    {
        var targetPids = new HashSet<int>();
        string? exePath = item.ExecutablePath;
        bool exeAllowed = true;

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            string exeFile = Path.GetFileName(exePath);
            if (IgnoredExecutables.Contains(exeFile) ||
                string.Equals(exeFile, "KinBar.App.exe", StringComparison.OrdinalIgnoreCase))
            {
                exeAllowed = false;
            }
        }

        if (item.ProcessId is int pid && pid > 0 && pid != Environment.ProcessId && IsProcessRunning(pid))
        {
            bool pidAllowed = true;
            string? pidPath = NativeMethods.GetProcessExecutablePath((uint)pid);
            if (!string.IsNullOrWhiteSpace(pidPath))
            {
                string pidFile = Path.GetFileName(pidPath);
                if (IgnoredExecutables.Contains(pidFile) ||
                    string.Equals(pidFile, "KinBar.App.exe", StringComparison.OrdinalIgnoreCase))
                {
                    pidAllowed = false;
                }
                else if (string.IsNullOrWhiteSpace(exePath))
                {
                    exePath = pidPath;
                }
            }
            else
            {
                try
                {
                    using var probe = Process.GetProcessById(pid);
                    string procFile = probe.ProcessName + ".exe";
                    if (IgnoredExecutables.Contains(procFile) ||
                        string.Equals(procFile, "KinBar.App.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        pidAllowed = false;
                    }
                }
                catch { }
            }

            if (pidAllowed)
                targetPids.Add(pid);
        }

        if (exeAllowed && !string.IsNullOrWhiteSpace(exePath))
        {
            CollectMatchingPids(exePath, targetPids);
        }

        var matchingServices = exeAllowed ? FindMatchingServices(exePath) : [];
        bool accessDenied = false;
        bool signaledAny = false;
        bool killedAny = false;

        if (targetPids.Count == 0 && item.HostedIcon is { OwnerHwnd: var ownerHwnd } &&
            ownerHwnd != IntPtr.Zero && NativeMethods.IsWindow(ownerHwnd))
        {
            if (!PostMessage(ownerHwnd, WmClose, IntPtr.Zero, IntPtr.Zero))
            {
                if (Marshal.GetLastWin32Error() == ErrorAccessDenied)
                    accessDenied = true;
            }
            else
            {
                signaledAny = true;
            }
        }
        else if (targetPids.Count > 0)
        {
            if (force)
            {
                foreach (int targetPid in targetPids)
                {
                    if (TryKillProcessTree(targetPid, out bool denied))
                        killedAny = true;
                    else if (denied)
                        accessDenied = true;
                }
            }
            else
            {
                foreach (int targetPid in targetPids)
                {
                    try
                    {
                        using var p = Process.GetProcessById(targetPid);
                        if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow())
                            signaledAny = true;
                    }
                    catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorAccessDenied)
                    {
                        accessDenied = true;
                    }
                    catch { }
                }

                if (signaledAny)
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 600)
                    {
                        if (targetPids.All(p => !IsProcessRunning(p)))
                            break;
                        Thread.Sleep(50);
                    }
                }

                if (targetPids.Any(IsProcessRunning))
                {
                    NativeMethods.EnumWindows((hwnd, _) =>
                    {
                        NativeMethods.GetWindowThreadProcessId(hwnd, out uint wpid);
                        if (targetPids.Contains((int)wpid))
                        {
                            if (!PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero))
                            {
                                if (Marshal.GetLastWin32Error() == ErrorAccessDenied)
                                    accessDenied = true;
                            }
                            else
                            {
                                signaledAny = true;
                            }
                        }
                        return true;
                    }, IntPtr.Zero);

                    if (item.HostedIcon is { OwnerHwnd: var h } && h != IntPtr.Zero && NativeMethods.IsWindow(h))
                    {
                        if (!PostMessage(h, WmClose, IntPtr.Zero, IntPtr.Zero))
                        {
                            if (Marshal.GetLastWin32Error() == ErrorAccessDenied)
                                accessDenied = true;
                        }
                        else
                        {
                            signaledAny = true;
                        }
                    }

                    // Wait briefly for graceful shutdown; tray-resident apps (e.g. Spotify, Discord, Steam)
                    // often intercept WM_CLOSE to minimize to tray instead of exiting, so terminate stragglers.
                    var grace = Stopwatch.StartNew();
                    while (grace.ElapsedMilliseconds < 700)
                    {
                        if (targetPids.All(p => !IsProcessRunning(p)))
                            break;
                        Thread.Sleep(50);
                    }

                    foreach (int targetPid in targetPids)
                    {
                        if (!IsProcessRunning(targetPid)) continue;
                        if (TryKillProcessTree(targetPid, out bool denied))
                            killedAny = true;
                        else if (denied)
                            accessDenied = true;
                    }
                }
            }
        }

        // Brief wait when a backing service exists to catch immediate watchdog respawns (e.g. AnyDesk --tray).
        if (matchingServices.Count > 0 && !accessDenied && targetPids.All(p => !IsProcessRunning(p)))
        {
            Thread.Sleep(250);
        }

        if (exeAllowed && !string.IsNullOrWhiteSpace(exePath))
        {
            CollectMatchingPids(exePath, targetPids);
        }

        var stillAlivePids = targetPids.Where(IsProcessRunning).ToList();
        var activeServices = matchingServices.Where(IsServiceActive).ToList();

        if ((accessDenied || stillAlivePids.Count > 0 || activeServices.Count > 0) &&
            exeAllowed && !string.IsNullOrWhiteSpace(exePath) &&
            (stillAlivePids.Count > 0 || activeServices.Count > 0))
        {
            if (TryElevatedQuit(exePath, stillAlivePids, activeServices))
                return true;
        }

        return signaledAny || killedAny;
    }

    public static int RunElevatedQuit(string[] args)
    {
        // Expected: --quit-elevated <exePath> <pidCsv> <serviceCsv>
        if (args.Length < 4) return 2;

        string exePath = args[1];
        string pidCsv = args[2];
        string serviceCsv = args[3];

        if (!IsAllowedQuitExecutable(exePath))
            return 2;

        bool acted = false;
        var allowedServices = new HashSet<string>(FindMatchingServices(exePath), StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(serviceCsv))
        {
            foreach (string rawName in serviceCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!allowedServices.Contains(rawName)) continue;
                if (TryStopService(rawName))
                    acted = true;
            }
        }

        var pids = new HashSet<int>();
        string fullExePath = Path.GetFullPath(exePath);
        if (!string.IsNullOrWhiteSpace(pidCsv))
        {
            foreach (string part in pidCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out int pid) && pid > 0 && pid != Environment.ProcessId && IsProcessRunning(pid))
                {
                    string procPath = NativeMethods.GetProcessExecutablePath((uint)pid);
                    if (!string.IsNullOrWhiteSpace(procPath) &&
                        string.Equals(Path.GetFullPath(procPath), fullExePath, StringComparison.OrdinalIgnoreCase))
                    {
                        pids.Add(pid);
                    }
                }
            }
        }

        CollectMatchingPids(exePath, pids);

        foreach (int pid in pids)
        {
            if (IsProcessRunning(pid) && TryKillProcessTree(pid, out _))
                acted = true;
        }

        // Sweep once more for any child or respawned process.
        Thread.Sleep(250);
        pids.Clear();
        CollectMatchingPids(exePath, pids);
        foreach (int pid in pids)
        {
            if (IsProcessRunning(pid) && TryKillProcessTree(pid, out _))
                acted = true;
        }

        pids.Clear();
        CollectMatchingPids(exePath, pids);
        bool noneLeft = pids.All(p => !IsProcessRunning(p));
        return acted || noneLeft ? 0 : 1;
    }

    internal static bool IsProcessRunning(int pid)
    {
        if (pid <= 0) return false;
        IntPtr handle = OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            return GetExitCodeProcess(handle, out uint exitCode) && exitCode == StillActive;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    internal static string? ExtractImagePathExecutable(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        string expanded = Environment.ExpandEnvironmentVariables(imagePath.Trim());
        if (expanded.Length == 0) return null;

        if (expanded.StartsWith('"'))
        {
            int endQuote = expanded.IndexOf('"', 1);
            if (endQuote > 1)
                return expanded[1..endQuote].Trim();
            return null;
        }

        int exeIdx = expanded.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        while (exeIdx >= 0)
        {
            int end = exeIdx + 4;
            if (end == expanded.Length || char.IsWhiteSpace(expanded[end]))
                return expanded[..end].Trim();
            exeIdx = expanded.IndexOf(".exe", end, StringComparison.OrdinalIgnoreCase);
        }

        int space = expanded.IndexOf(' ');
        return space > 0 ? expanded[..space].Trim() : expanded;
    }

    internal static IReadOnlyList<string> FindMatchingServices(string? executablePath)
    {
        var matches = new List<string>();
        if (!IsAllowedQuitExecutable(executablePath))
            return matches;

        string target;
        try { target = Path.GetFullPath(executablePath!); }
        catch { return matches; }

        try
        {
            using RegistryKey? servicesKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (servicesKey is null) return matches;

            foreach (string subName in servicesKey.GetSubKeyNames())
            {
                try
                {
                    using RegistryKey? sub = servicesKey.OpenSubKey(subName);
                    if (sub?.GetValue("ImagePath") is not string rawImagePath) continue;
                    string? svcExe = ExtractImagePathExecutable(rawImagePath);
                    if (string.IsNullOrWhiteSpace(svcExe)) continue;

                    string normalized;
                    try { normalized = Path.GetFullPath(svcExe); }
                    catch { normalized = svcExe; }

                    if (string.Equals(normalized, target, StringComparison.OrdinalIgnoreCase))
                        matches.Add(subName);
                }
                catch { }
            }
        }
        catch { }

        return matches;
    }

    private static bool IsAllowedQuitExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;
        if (executablePath.Contains('"')) return false;

        string fileName = Path.GetFileName(executablePath);
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (IgnoredExecutables.Contains(fileName)) return false;
        if (string.Equals(fileName, "KinBar.App.exe", StringComparison.OrdinalIgnoreCase)) return false;

        try
        {
            string full = Path.GetFullPath(executablePath);
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(winDir, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        catch
        {
            return false;
        }

        return true;
    }

    private static void CollectMatchingPids(string exePath, HashSet<int> targetPids)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return;
        string procName = Path.GetFileNameWithoutExtension(exePath);
        if (string.IsNullOrWhiteSpace(procName)) return;

        foreach (var p in Process.GetProcessesByName(procName))
        {
            try
            {
                if (p.Id == Environment.ProcessId || !IsProcessRunning(p.Id))
                    continue;

                string path = NativeMethods.GetProcessExecutablePath((uint)p.Id);
                if (!string.IsNullOrWhiteSpace(path) &&
                    string.Equals(Path.GetFullPath(path), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase))
                {
                    targetPids.Add(p.Id);
                }
            }
            catch { }
            finally
            {
                p.Dispose();
            }
        }
    }

    private static bool TryKillProcessTree(int pid, out bool accessDenied)
    {
        accessDenied = false;
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill(entireProcessTree: true);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorAccessDenied)
        {
            accessDenied = true;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            accessDenied = true;
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsServiceActive(string serviceName)
    {
        IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) return false;
        try
        {
            IntPtr svc = OpenService(scm, serviceName, ServiceQueryStatus);
            if (svc == IntPtr.Zero) return false;
            try
            {
                return QueryServiceStatus(svc, out SERVICE_STATUS status) && status.dwCurrentState != ServiceStopped;
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static bool TryStopService(string serviceName)
    {
        IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) return false;
        try
        {
            IntPtr svc = OpenService(scm, serviceName, ServiceStop | ServiceQueryStatus);
            if (svc == IntPtr.Zero) return false;
            try
            {
                if (QueryServiceStatus(svc, out SERVICE_STATUS status) && status.dwCurrentState == ServiceStopped)
                    return true;

                if (!ControlService(svc, ServiceControlStop, out _))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != 1062 /* ERROR_SERVICE_NOT_ACTIVE */)
                        return false;
                    return true;
                }
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 4000)
                {
                    if (QueryServiceStatus(svc, out status) && status.dwCurrentState == ServiceStopped)
                        return true;
                    Thread.Sleep(100);
                }
                return false;
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static bool TryElevatedQuit(string exePath, IReadOnlyList<int> pids, IReadOnlyList<string> services)
    {
        if (exePath.Contains('"')) return false;
        string? selfPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(selfPath) ||
            !string.Equals(Path.GetFileName(selfPath), "KinBar.App.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(selfPath))
        {
            return false;
        }

        string pidCsv = string.Join(",", pids.Where(p => p > 0 && p != Environment.ProcessId));
        string serviceCsv = string.Join(",", services.Where(s => !string.IsNullOrWhiteSpace(s) && !s.Contains('"') && !s.Contains(',')));

        try
        {
            var psi = new ProcessStartInfo(selfPath)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            psi.ArgumentList.Add("--quit-elevated");
            psi.ArgumentList.Add(exePath);
            psi.ArgumentList.Add(pidCsv);
            psi.ArgumentList.Add(serviceCsv);
            using var helper = Process.Start(psi);
            if (helper is null) return false;
            if (!helper.WaitForExit(10000)) return false;
            return helper.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            // User declined UAC (1223) or launch blocked.
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static string ResolveKnownFolderPath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        string trimmed = rawPath.Trim();
        if (trimmed.StartsWith('{') && trimmed.IndexOf('}') is int closeIdx && closeIdx > 1)
        {
            string guidText = trimmed[..(closeIdx + 1)];
            if (Guid.TryParse(guidText, out Guid folderGuid))
            {
                string? resolved = KnownFolderCache.GetOrAdd(guidText, _ =>
                {
                    int hr = SHGetKnownFolderPath(ref folderGuid, 0, IntPtr.Zero, out IntPtr pPath);
                    if (hr == 0 && pPath != IntPtr.Zero)
                    {
                        try { return Marshal.PtrToStringUni(pPath); }
                        finally { Marshal.FreeCoTaskMem(pPath); }
                    }
                    return null;
                });

                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    string rest = trimmed[(closeIdx + 1)..].TrimStart('\\', '/');
                    return string.IsNullOrEmpty(rest) ? resolved : Path.Combine(resolved, rest);
                }
            }
        }
        return trimmed;
    }

    internal static bool IsSystemChromeButton(string? name, string? automationId)
    {
        if (!string.IsNullOrWhiteSpace(automationId))
        {
            foreach (string id in IgnoredChromeAutomationIds)
            {
                if (automationId.Contains(id, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        if (string.IsNullOrWhiteSpace(name)) return true;
        string clean = name.Trim();
        foreach (string chrome in IgnoredChromeNames)
        {
            if (string.Equals(clean, chrome, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return clean.StartsWith("Show hidden icons", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("Notification chevron", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("System clock", StringComparison.OrdinalIgnoreCase);
    }

    internal static string NormalizeDisplayName(string? tooltip, string? executablePath)
    {
        if (!string.IsNullOrWhiteSpace(tooltip))
        {
            string firstLine = tooltip.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
            int sep = firstLine.IndexOf(" - ", StringComparison.Ordinal);
            if (sep > 0) firstLine = firstLine[..sep].Trim();
            if (firstLine.Length > 0) return firstLine;
        }

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            string name = Path.GetFileNameWithoutExtension(executablePath);
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }

        return "Background App";
    }

    private static void AddUnique(
        TrayItemEntry entry,
        List<TrayItemEntry> target,
        HashSet<string> seenExePaths,
        HashSet<string> seenNames)
    {
        if (!string.IsNullOrWhiteSpace(entry.ExecutablePath) && !seenExePaths.Add(entry.ExecutablePath))
            return;
        if (!seenNames.Add(entry.Name))
            return;
        target.Add(entry);
    }

    private static List<TrayItemEntry> ReadUiaButtons(
        IntPtr topHwnd,
        bool isOverflow,
        List<RegistryTrayInfo> registry,
        Dictionary<string, RunningProcessInfo> byExePath,
        Dictionary<string, List<RunningProcessInfo>> byProcessName,
        IconCacheService iconCache,
        bool includeSelf)
    {
        var results = new List<TrayItemEntry>();
        try
        {
            IntPtr bridge = FindWindowEx(topHwnd, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
            IntPtr targetHwnd = bridge != IntPtr.Zero ? bridge : topHwnd;
            var root = AutomationElement.FromHandle(targetHwnd);
            if (root is null) return results;

            var buttons = root.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

            foreach (AutomationElement btn in buttons)
            {
                string name;
                string autoId;
                try
                {
                    name = btn.Current.Name ?? string.Empty;
                    autoId = btn.Current.AutomationId ?? string.Empty;
                }
                catch
                {
                    continue;
                }

                if (IsSystemChromeButton(name, autoId)) continue;

                if (!isOverflow &&
                    !string.Equals(autoId, "NotifyItemIcon", StringComparison.OrdinalIgnoreCase) &&
                    !IsUnderClassicTray(btn))
                {
                    continue;
                }

                var matched = MatchExecutable(name, registry, byExePath, byProcessName);
                string? exePath = matched.ExePath;
                if (!includeSelf && !string.IsNullOrWhiteSpace(exePath) &&
                    string.Equals(Path.GetFileName(exePath), "KinBar.App.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string displayName = NormalizeDisplayName(name, exePath);
                BitmapSource? icon = !string.IsNullOrWhiteSpace(exePath)
                    ? iconCache.GetIcon(matched.Hwnd, exePath)
                    : null;

                results.Add(new TrayItemEntry(
                    Name: displayName,
                    Tooltip: name.Trim(),
                    ExecutablePath: exePath,
                    Icon: icon,
                    IsLiveUia: true,
                    IsFromOverflow: isOverflow,
                    ProcessId: matched.Pid,
                    UiaElement: btn));
            }
        }
        catch
        {
            // UIA access can fail transiently if Explorer is recycling or running under different integrity.
        }
        return results;
    }

    private static bool IsUnderClassicTray(AutomationElement element)
    {
        try
        {
            var walker = TreeWalker.RawViewWalker;
            var current = element;
            for (int depth = 0; depth < 6 && current is not null; depth++)
            {
                current = walker.GetParent(current);
                if (current is null) break;
                string cls = current.Current.ClassName ?? string.Empty;
                if (cls is "TrayNotifyWnd" or "SysPager" or "ToolbarWindow32")
                    return true;
            }
        }
        catch
        {
            // Ignore stale element trees.
        }
        return false;
    }

    private static (string? ExePath, int? Pid, IntPtr Hwnd) MatchExecutable(
        string buttonName,
        List<RegistryTrayInfo> registry,
        Dictionary<string, RunningProcessInfo> byExePath,
        Dictionary<string, List<RunningProcessInfo>> byProcessName)
    {
        string trimmed = buttonName.Trim();
        if (trimmed.Length == 0) return (null, null, IntPtr.Zero);

        foreach (var reg in registry)
        {
            if (string.IsNullOrWhiteSpace(reg.Tooltip)) continue;
            if (string.Equals(reg.Tooltip, trimmed, StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(reg.Tooltip, StringComparison.OrdinalIgnoreCase) ||
                reg.Tooltip.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                if (byExePath.TryGetValue(reg.ExecutablePath, out var running))
                    return (reg.ExecutablePath, running.Pid, running.MainWindowHandle);
                return (reg.ExecutablePath, null, IntPtr.Zero);
            }
        }

        foreach (var reg in registry)
        {
            string stem = Path.GetFileNameWithoutExtension(reg.ExecutablePath);
            if (stem.Length >= 3 && trimmed.Contains(stem, StringComparison.OrdinalIgnoreCase))
            {
                if (byExePath.TryGetValue(reg.ExecutablePath, out var running))
                    return (reg.ExecutablePath, running.Pid, running.MainWindowHandle);
                return (reg.ExecutablePath, null, IntPtr.Zero);
            }
        }

        foreach (var kv in byProcessName)
        {
            if (kv.Key.Length >= 3 && trimmed.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
            {
                var proc = kv.Value[0];
                return (string.IsNullOrWhiteSpace(proc.ExePath) ? null : proc.ExePath, proc.Pid, proc.MainWindowHandle);
            }
        }

        return (null, null, IntPtr.Zero);
    }

    private static List<RegistryTrayInfo> ReadNotifyIconRegistry()
    {
        var items = new List<RegistryTrayInfo>();
        try
        {
            using RegistryKey? baseKey = Registry.CurrentUser.OpenSubKey(NotifyIconRegistryPath);
            if (baseKey is null) return items;

            foreach (string subName in baseKey.GetSubKeyNames())
            {
                using RegistryKey? sub = baseKey.OpenSubKey(subName);
                if (sub is null) continue;
                string? rawExe = sub.GetValue("ExecutablePath") as string;
                if (string.IsNullOrWhiteSpace(rawExe)) continue;
                string resolved = ResolveKnownFolderPath(rawExe);
                string tooltip = sub.GetValue("InitialTooltip") as string ?? string.Empty;
                bool isPromoted = Convert.ToInt32(sub.GetValue("IsPromoted") ?? 0) == 1;
                items.Add(new RegistryTrayInfo(resolved, tooltip.Trim(), isPromoted));
            }
        }
        catch
        {
            // Registry read failure should never break KinBar.
        }
        return items;
    }

    private static List<RunningProcessInfo> SnapshotRunningProcesses()
    {
        var result = new List<RunningProcessInfo>();
        foreach (Process proc in Process.GetProcesses())
        {
            try
            {
                string exePath = NativeMethods.GetProcessExecutablePath((uint)proc.Id);
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    try { exePath = proc.MainModule?.FileName ?? string.Empty; }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { continue; }
                }

                result.Add(new RunningProcessInfo(proc.Id, exePath, proc.MainWindowHandle, proc.ProcessName));
            }
            catch
            {
                // Ignore transient processes.
            }
            finally
            {
                proc.Dispose();
            }
        }
        return result;
    }

    private static (IntPtr ShellTray, IntPtr OverflowWindow) FindExplorerTrayWindows()
    {
        IntPtr shellTray = IntPtr.Zero;
        IntPtr overflow = IntPtr.Zero;

        IntPtr desktop = GetShellWindow();
        if (desktop == IntPtr.Zero) return (IntPtr.Zero, IntPtr.Zero);
        NativeMethods.GetWindowThreadProcessId(desktop, out uint explorerPid);
        if (explorerPid == 0) return (IntPtr.Zero, IntPtr.Zero);

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != explorerPid) return true;
            string cls = NativeMethods.GetWindowClassName(hwnd);
            if (cls == "Shell_TrayWnd" && shellTray == IntPtr.Zero)
                shellTray = hwnd;
            else if (cls is "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow" && overflow == IntPtr.Zero)
                overflow = hwnd;
            return shellTray == IntPtr.Zero || overflow == IntPtr.Zero;
        }, IntPtr.Zero);

        return (shellTray, overflow);
    }

    private const uint WmClose = 0x0010;
    private const uint StillActive = 259;
    private const int ErrorAccessDenied = 5;
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStop = 0x0020;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceStopped = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
