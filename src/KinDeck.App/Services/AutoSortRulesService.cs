using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using KinDeck.App.Models;

namespace KinDeck.App.Services;

/// <summary>
/// Watches configured source folders (Desktop / Downloads / custom) and routes matching files
/// into target fences or tabs based on extension or filename substring rules.
/// </summary>
public sealed class AutoSortRulesService : IDisposable
{
    private readonly Func<KinDeckConfig> _getConfig;
    private readonly Func<string, string?, string, bool, bool> _routeFileToFence;
    private readonly Action _save;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentQueue<string> _pendingFiles = new();
    private readonly ConcurrentDictionary<string, int> _retryCounts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly int[] RetryDelaysMs = [750, 1500, 3000, 5000, 8000];
    private readonly DispatcherTimer _debounceTimer;
    private int _reloadPending;
    private bool _disposed;

    public AutoSortRulesService(
        Func<KinDeckConfig> getConfig,
        Func<string, string?, string, bool, bool> routeFileToFence,
        Action save)
    {
        _getConfig = getConfig;
        _routeFileToFence = routeFileToFence;
        _save = save;

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _debounceTimer.Tick += OnDebounceTick;
    }

    public static string ResolveSourceFolder(string sourceFolder)
    {
        if (string.IsNullOrWhiteSpace(sourceFolder) ||
            string.Equals(sourceFolder, "Desktop", StringComparison.OrdinalIgnoreCase))
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }

        if (string.Equals(sourceFolder, "Downloads", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        return sourceFolder;
    }

    public void Pause()
    {
        _debounceTimer.Stop();
        DisposeWatchers();
    }

    public void ReloadWatchers()
    {
        DisposeWatchers();
        if (_disposed) return;

        var config = _getConfig();
        var folders = config.SortRules
            .Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.TargetFenceId))
            .Select(r => ResolveSourceFolder(r.SourceFolder))
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (string folder in folders)
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };
                watcher.Created += OnFileEvent;
                watcher.Renamed += OnRenamedEvent;
                watcher.Error += OnWatcherError;
                _watchers.Add(watcher);
            }
            catch { }
        }
    }

    public int ApplyAllRulesNow()
    {
        var config = _getConfig();
        var enabledRules = config.SortRules
            .Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.TargetFenceId))
            .ToList();
        if (enabledRules.Count == 0) return 0;

        int routed = 0;
        var seenFolders = enabledRules
            .Select(r => ResolveSourceFolder(r.SourceFolder))
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (string folder in seenFolders)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder))
                {
                    if (ShouldIgnoreFile(file)) continue;
                    if (TryRouteFile(file, folder, enabledRules))
                        routed++;
                }
            }
            catch { }
        }

        if (routed > 0)
            _save();

        return routed;
    }

    public static bool Matches(FenceSortRule rule, string filePath)
    {
        if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.TargetFenceId))
            return false;

        string[] exts = (rule.Extensions ?? string.Empty)
            .Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.StartsWith('.') ? e : "." + e)
            .ToArray();

        string nameFilter = (rule.NameContains ?? string.Empty).Trim();
        if (exts.Length == 0 && nameFilter.Length == 0)
            return false;

        bool extOk = exts.Length == 0;
        if (!extOk)
        {
            string fileExt = Path.GetExtension(filePath);
            extOk = exts.Any(e => string.Equals(e, fileExt, StringComparison.OrdinalIgnoreCase));
        }

        bool nameOk = nameFilter.Length == 0 ||
            Path.GetFileName(filePath).Contains(nameFilter, StringComparison.OrdinalIgnoreCase);

        return extOk && nameOk;
    }

    private bool TryRouteFile(string filePath, string sourceDir, IReadOnlyList<FenceSortRule> enabledRules, out bool matchedLockedFile)
    {
        matchedLockedFile = false;
        foreach (var rule in enabledRules)
        {
            string ruleDir = ResolveSourceFolder(rule.SourceFolder);
            if (!string.Equals(ruleDir, sourceDir, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!Matches(rule, filePath))
                continue;

            if (rule.MoveIntoPortal && IsFileLocked(filePath))
            {
                matchedLockedFile = true;
                return false;
            }

            if (_routeFileToFence(rule.TargetFenceId, rule.TargetTabTitle, filePath, rule.MoveIntoPortal))
            {
                _retryCounts.TryRemove(filePath, out _);
                return true;
            }

            if (rule.MoveIntoPortal && File.Exists(filePath))
                matchedLockedFile = true;
            return false;
        }

        return false;
    }

    private bool TryRouteFile(string filePath, string sourceDir, IReadOnlyList<FenceSortRule> enabledRules) =>
        TryRouteFile(filePath, sourceDir, enabledRules, out _);

    private static bool IsFileLocked(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void ScheduleRetry(string filePath)
    {
        if (_disposed) return;
        int attempt = _retryCounts.AddOrUpdate(filePath, 1, (_, prev) => prev + 1);
        if (attempt > RetryDelaysMs.Length)
        {
            _retryCounts.TryRemove(filePath, out _);
            return;
        }

        int delay = RetryDelaysMs[attempt - 1];
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (_disposed || !File.Exists(filePath))
                {
                    _retryCounts.TryRemove(filePath, out _);
                    return;
                }
                _pendingFiles.Enqueue(filePath);
                ScheduleDebounce();
            }
            catch { }
        });
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        if (_disposed || Interlocked.Exchange(ref _reloadPending, 1) == 1) return;
        Application.Current?.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await Task.Delay(500);
                if (!_disposed) ReloadWatchers();
            }
            finally
            {
                Interlocked.Exchange(ref _reloadPending, 0);
            }
        });
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (ShouldIgnoreFile(e.FullPath)) return;
        _pendingFiles.Enqueue(e.FullPath);
        ScheduleDebounce();
    }

    private void OnRenamedEvent(object sender, RenamedEventArgs e)
    {
        if (ShouldIgnoreFile(e.FullPath)) return;
        _pendingFiles.Enqueue(e.FullPath);
        ScheduleDebounce();
    }

    private void ScheduleDebounce()
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _debounceTimer.Stop();
            _debounceTimer.Start();
        });
    }

    private void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        var config = _getConfig();
        var enabledRules = config.SortRules
            .Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.TargetFenceId))
            .ToList();

        var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool anyRouted = false;

        while (_pendingFiles.TryDequeue(out string? filePath))
        {
            if (string.IsNullOrWhiteSpace(filePath) || !processed.Add(filePath)) continue;
            if (ShouldIgnoreFile(filePath) || !File.Exists(filePath))
            {
                _retryCounts.TryRemove(filePath, out _);
                continue;
            }
            string? dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(dir)) continue;
            if (TryRouteFile(filePath, dir, enabledRules, out bool locked))
                anyRouted = true;
            else if (locked)
                ScheduleRetry(filePath);
        }

        if (anyRouted)
            _save();
    }

    private static bool ShouldIgnoreFile(string path)
    {
        string name = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("~$", StringComparison.Ordinal)) return true;

        string ext = Path.GetExtension(name);
        return ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".part", StringComparison.OrdinalIgnoreCase);
    }

    private void DisposeWatchers()
    {
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Created -= OnFileEvent;
                watcher.Renamed -= OnRenamedEvent;
                watcher.Error -= OnWatcherError;
                watcher.Dispose();
            }
            catch { }
        }
        _watchers.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer.Stop();
        _debounceTimer.Tick -= OnDebounceTick;
        DisposeWatchers();
    }
}
