using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace KinBridge.Manager;

internal sealed record TaskbarDiagnostics(
    int TotalTaskbars,
    int VisibleTaskbars,
    int HiddenTaskbars,
    bool GuardianActive,
    bool MarkedHidden,
    string Summary,
    bool NeedsAttention);

internal sealed record PartialDownloadInfo(
    string FileName,
    long Bytes,
    DateTime LastWriteUtc);

internal sealed record DiagnosticsSnapshot(
    string Version,
    string OsVersion,
    double WorkingSetMb,
    string DataDirectory,
    string CoreKinRoot,
    string SelfPipeName,
    bool SelfPipeListening,
    int ActivePeerCount,
    string LastPing,
    string? LastPipeError,
    bool InstalledManager,
    string TrustMode,
    bool AutoCheck,
    bool AutoInstall,
    string LastCheck,
    string UpdateStatus,
    bool HasStagedUpdate,
    IReadOnlyList<PartialDownloadInfo> PartialDownloads,
    bool TrayMode,
    bool CoordinatedStartup,
    IReadOnlyList<string> StaggeredApps,
    TaskbarDiagnostics Taskbar,
    IReadOnlyList<string> RecentKinBarLogs);

internal static class SuiteDiagnostics
{
    private const string GuardMutex = @"Local\CoreKin.KinBar.TaskbarGuard";
    private const string RecoveryMarker = "CoreKin.KinBar.HiddenTaskbar";
    private const int SW_SHOW = 5;

    internal static TaskbarDiagnostics InspectTaskbar()
    {
        bool guardianActive = false;
        try
        {
            if (Mutex.TryOpenExisting(GuardMutex, out var mutex))
            {
                guardianActive = true;
                mutex.Dispose();
            }
        }
        catch { }

        var bars = EnumerateShellTaskbars();
        int visible = 0;
        int hidden = 0;
        bool markedHidden = false;

        foreach (IntPtr hwnd in bars)
        {
            if (IsWindowVisible(hwnd)) visible++;
            else hidden++;

            if (GetProp(hwnd, RecoveryMarker) != IntPtr.Zero)
                markedHidden = true;
        }

        string summary;
        bool needsAttention = false;
        if (bars.Count == 0)
        {
            summary = "No Explorer taskbar windows detected";
        }
        else if (hidden > 0 && guardianActive)
        {
            summary = $"Replaced by KinBar Guardian ({hidden} hidden)";
        }
        else if (hidden > 0)
        {
            summary = $"Warning: Windows taskbar hidden without active Guardian ({hidden} hidden)";
            needsAttention = true;
        }
        else
        {
            summary = $"Windows taskbar visible ({visible} display(s))";
        }

        return new TaskbarDiagnostics(bars.Count, visible, hidden, guardianActive, markedHidden, summary, needsAttention);
    }

    internal static int RestoreWindowsTaskbar()
    {
        int restored = 0;
        foreach (IntPtr hwnd in EnumerateShellTaskbars())
        {
            bool wasHidden = !IsWindowVisible(hwnd);
            bool hadMarker = GetProp(hwnd, RecoveryMarker) != IntPtr.Zero;
            if (!wasHidden && !hadMarker) continue;

            _ = ShowWindowAsync(hwnd, SW_SHOW);
            if (hadMarker) _ = RemoveProp(hwnd, RecoveryMarker);
            restored++;
        }
        return restored;
    }

    internal static DiagnosticsSnapshot Collect(
        string version,
        string dataDirectory,
        string coreKinRoot,
        string updateFolder,
        string selfPipeName,
        bool selfPipeListening,
        int activePeerCount,
        string lastPing,
        string? lastPipeError,
        bool installedManager,
        bool autoCheck,
        bool autoInstall,
        string lastCheck,
        string updateStatus,
        bool hasStagedUpdate,
        bool trayMode,
        bool coordinatedStartup,
        IReadOnlyList<string> staggeredApps)
    {
        double workingSetMb = 0;
        try
        {
            using var proc = Process.GetCurrentProcess();
            workingSetMb = Math.Round(proc.WorkingSet64 / (1024d * 1024d), 1);
        }
        catch { }

        string trustMode = GitHubUpdates.IsManagerAuthenticodeSigned()
            ? "Authenticode pinned"
            : "ECDSA P-256 (.sig)";

        var partials = ReadPartialDownloads(updateFolder);
        var logs = ReadRecentLines(Path.Combine(coreKinRoot, "KinBar", "kinbar.log"), 12);
        var taskbar = InspectTaskbar();

        return new DiagnosticsSnapshot(
            version,
            Environment.OSVersion.VersionString,
            workingSetMb,
            dataDirectory,
            coreKinRoot,
            selfPipeName,
            selfPipeListening,
            activePeerCount,
            lastPing,
            lastPipeError,
            installedManager,
            trustMode,
            autoCheck,
            autoInstall,
            lastCheck,
            updateStatus,
            hasStagedUpdate,
            partials,
            trayMode,
            coordinatedStartup,
            staggeredApps,
            taskbar,
            logs);
    }

    internal static string FormatReport(DiagnosticsSnapshot s, IEnumerable<string> peerSummaries)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"KinBridge Diagnostics Report — v{s.Version}");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"OS: {s.OsVersion}");
        sb.AppendLine($"Process RAM: {s.WorkingSetMb:0.0} MB");
        sb.AppendLine($"Data dir: {s.DataDirectory}");
        sb.AppendLine($"CoreKin root: {s.CoreKinRoot}");
        sb.AppendLine();
        sb.AppendLine("[IPC & Named Pipes]");
        sb.AppendLine($"Self pipe: {s.SelfPipeName} ({(s.SelfPipeListening ? "listening" : "stopped")})");
        sb.AppendLine($"Active peers: {s.ActivePeerCount}");
        sb.AppendLine($"Last ping: {s.LastPing}");
        if (!string.IsNullOrEmpty(s.LastPipeError))
            sb.AppendLine($"Last pipe error: {s.LastPipeError}");
        foreach (string line in peerSummaries)
            sb.AppendLine($"  - {line}");
        sb.AppendLine();
        sb.AppendLine("[Taskbar & Guardian]");
        sb.AppendLine($"Status: {s.Taskbar.Summary}");
        sb.AppendLine($"Visible: {s.Taskbar.VisibleTaskbars} | Hidden: {s.Taskbar.HiddenTaskbars} | Guardian: {(s.Taskbar.GuardianActive ? "Active" : "Inactive")} | Marker: {(s.Taskbar.MarkedHidden ? "Set" : "Clear")}");
        sb.AppendLine();
        sb.AppendLine("[Updates & Downloads]");
        sb.AppendLine($"Install mode: {(s.InstalledManager ? "Installed" : "Portable")}");
        sb.AppendLine($"Trust mode: {s.TrustMode}");
        sb.AppendLine($"Auto-check: {s.AutoCheck} | Auto-install: {s.AutoInstall}");
        sb.AppendLine($"Last check: {s.LastCheck}");
        sb.AppendLine($"Status: {s.UpdateStatus} | Staged: {s.HasStagedUpdate}");
        if (s.PartialDownloads.Count == 0)
            sb.AppendLine("Partial downloads: none");
        else
            foreach (var p in s.PartialDownloads)
                sb.AppendLine($"  - {p.FileName} ({p.Bytes / 1_000_000d:0.00} MB)");
        sb.AppendLine();
        sb.AppendLine("[Tray & Startup]");
        sb.AppendLine($"Tray mode: {s.TrayMode} | Coordinated startup: {s.CoordinatedStartup}");
        sb.AppendLine($"Staggered apps: {(s.StaggeredApps.Count == 0 ? "none" : string.Join(", ", s.StaggeredApps))}");
        sb.AppendLine();
        sb.AppendLine("[Recent KinBar Log]");
        if (s.RecentKinBarLogs.Count == 0)
            sb.AppendLine("  (no recent log entries)");
        else
            foreach (string line in s.RecentKinBarLogs)
                sb.AppendLine($"  {line}");

        return sb.ToString().TrimEnd();
    }

    private static List<PartialDownloadInfo> ReadPartialDownloads(string updateFolder)
    {
        var list = new List<PartialDownloadInfo>();
        try
        {
            if (!Directory.Exists(updateFolder)) return list;
            foreach (string path in Directory.EnumerateFiles(updateFolder, "*.part"))
            {
                try
                {
                    var fi = new FileInfo(path);
                    list.Add(new PartialDownloadInfo(fi.Name, fi.Length, fi.LastWriteTimeUtc));
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    private static List<string> ReadRecentLines(string filePath, int maxLines)
    {
        const int tailBytes = 64 * 1024;
        try
        {
            if (!File.Exists(filePath)) return [];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            bool truncated = fs.Length > tailBytes;
            if (truncated)
                fs.Seek(-tailBytes, SeekOrigin.End);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            if (truncated)
                _ = reader.ReadLine(); // Drop partial first line after seek.

            var lines = new Queue<string>(maxLines + 1);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (lines.Count >= maxLines) lines.Dequeue();
                lines.Enqueue(line);
            }
            return [.. lines];
        }
        catch
        {
            return [];
        }
    }

    private static List<IntPtr> EnumerateShellTaskbars()
    {
        var result = new List<IntPtr>();
        try
        {
            IntPtr shellWnd = GetShellWindow();
            if (shellWnd == IntPtr.Zero) return result;
            _ = GetWindowThreadProcessId(shellWnd, out uint shellPid);
            if (shellPid == 0) return result;

            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != shellPid) return true;
                var sb = new StringBuilder(64);
                if (GetClassName(hwnd, sb, sb.Capacity) > 0 &&
                    sb.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                {
                    result.Add(hwnd);
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return result;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hWnd, string lpString);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr hWnd, string lpString);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
}
