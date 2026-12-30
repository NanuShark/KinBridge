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
    private const int SwRestore = 9;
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
            return TrayHostService.SendIconClick(item.HostedIcon, action, cursorScreenPx);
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
                    NativeMethods.ShowWindow(hwnd, SwRestore);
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
        var targets = new Dictionary<int, Process>();
        try
        {
            if (item.ProcessId is int pid && pid > 0 && pid != Environment.ProcessId)
            {
                try
                {
                    var p = Process.GetProcessById(pid);
                    if (!p.HasExited && !IgnoredExecutables.Contains(p.ProcessName + ".exe"))
                        targets[p.Id] = p;
                    else
                        p.Dispose();
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(item.ExecutablePath))
            {
                string exeFile = Path.GetFileName(item.ExecutablePath);
                if (!IgnoredExecutables.Contains(exeFile) &&
                    !string.Equals(exeFile, "KinBar.App.exe", StringComparison.OrdinalIgnoreCase))
                {
                    string procName = Path.GetFileNameWithoutExtension(item.ExecutablePath);
                    foreach (var p in Process.GetProcessesByName(procName))
                    {
                        try
                        {
                            if (p.Id == Environment.ProcessId || p.HasExited)
                            {
                                p.Dispose();
                                continue;
                            }
                            string? path = null;
                            try { path = p.MainModule?.FileName; } catch { }
                            if (string.IsNullOrWhiteSpace(path))
                                path = NativeMethods.GetProcessExecutablePath((uint)p.Id);
                            if (string.IsNullOrWhiteSpace(path) ||
                                string.Equals(path, item.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                            {
                                if (!targets.TryAdd(p.Id, p))
                                    p.Dispose();
                            }
                            else
                            {
                                p.Dispose();
                            }
                        }
                        catch { p.Dispose(); }
                    }
                }
            }

            if (targets.Count == 0 && item.HostedIcon is { OwnerHwnd: var ownerHwnd } &&
                ownerHwnd != IntPtr.Zero && NativeMethods.IsWindow(ownerHwnd))
            {
                PostMessage(ownerHwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                return true;
            }

            if (targets.Count == 0) return false;

            if (force)
            {
                bool killedAny = false;
                foreach (var p in targets.Values)
                {
                    try { p.Kill(entireProcessTree: true); killedAny = true; } catch { }
                }
                return killedAny;
            }

            bool signaledAny = false;
            foreach (var p in targets.Values)
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow())
                        signaledAny = true;
                }
                catch { }
            }

            if (signaledAny)
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 600)
                {
                    if (targets.Values.All(p => { try { return p.HasExited; } catch { return true; } }))
                        return true;
                    Thread.Sleep(50);
                }
            }

            // Tray-only apps (e.g. Spotify/Discord) often hide their main window; send WM_CLOSE to their windows.
            var targetPids = targets.Keys.ToHashSet();
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(hwnd, out uint wpid);
                if (targetPids.Contains((int)wpid))
                {
                    PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                    signaledAny = true;
                }
                return true;
            }, IntPtr.Zero);

            if (item.HostedIcon is { OwnerHwnd: var h } && h != IntPtr.Zero && NativeMethods.IsWindow(h))
            {
                PostMessage(h, WmClose, IntPtr.Zero, IntPtr.Zero);
                signaledAny = true;
            }

            // Wait briefly for graceful shutdown; tray-resident apps (e.g. Spotify, Discord, Steam)
            // often intercept WM_CLOSE to minimize to tray instead of exiting, so terminate stragglers.
            var grace = Stopwatch.StartNew();
            while (grace.ElapsedMilliseconds < 900)
            {
                if (targets.Values.All(p => { try { return p.HasExited; } catch { return true; } }))
                    return true;
                Thread.Sleep(50);
            }

            bool killedStraggler = false;
            foreach (var p in targets.Values)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        killedStraggler = true;
                    }
                }
                catch { }
            }

            return signaledAny || killedStraggler;
        }
        finally
        {
            foreach (var p in targets.Values)
            {
                try { p.Dispose(); } catch { }
            }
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
                string exePath = string.Empty;
                try
                {
                    exePath = proc.MainModule?.FileName ?? string.Empty;
                }
                catch (Win32Exception)
                {
                    // Elevated or protected process; try QueryLimitedInformation path.
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(exePath))
                {
                    exePath = NativeMethods.GetProcessExecutablePath((uint)proc.Id);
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

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
