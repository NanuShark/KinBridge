using System.IO;
using Windows.Management.Deployment;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

public sealed record AppDrawerGroup(string Name, IReadOnlyList<InstalledAppEntry> Apps, bool IsFolder);

/// <summary>
/// Combines classic Start shortcuts and Windows package app-list entries.
/// Readers keep using the last complete snapshot during background refreshes.
/// </summary>
public sealed class StartMenuIndexService
{
    private static readonly string[] IgnoredNameTokens =
    [
        "uninstall",
        "readme",
        "release notes",
        "help",
        "documentation",
        "license",
        "manual",
        "visit ",
        "website"
    ];

    private readonly IconCacheService _iconCache;
    private readonly string[] _roots;
    private readonly Func<IEnumerable<(string Name, string Id)>> _packages;
    // Only the single background scan touches these. Prune removed sources on each pass.
    private Dictionary<string, (string Name, string Id)[]> _packageApps = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Shortcut(DateTime Modified, InstalledAppEntry App, string Arguments);
    private Dictionary<string, Shortcut> _shortcuts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private volatile IReadOnlyList<InstalledAppEntry>? _cache;
    private Task<IReadOnlyList<InstalledAppEntry>>? _warmTask;

    public bool IsIndexed => _cache is not null;

    public StartMenuIndexService(IconCacheService iconCache) : this(iconCache,
        [Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
         Environment.GetFolderPath(Environment.SpecialFolder.Programs)], null) { }

    internal StartMenuIndexService(IconCacheService iconCache, string[] roots,
        Func<IEnumerable<(string Name, string Id)>>? packages)
    {
        _iconCache = iconCache;
        _roots = roots;
        _packages = packages ?? ReadPackageApps;
    }

    public Task<IReadOnlyList<InstalledAppEntry>> WarmUpAsync(bool forceRefresh = false)
    {
        lock (_lock)
        {
            if (!forceRefresh && _cache is { } ready)
                return Task.FromResult(ready);
            if (_warmTask is { IsCompleted: false }) return _warmTask;
            return _warmTask = Task.Run(BuildIndex);
        }
    }

    public IReadOnlyList<InstalledAppEntry> GetAllIndexed() => _cache ?? [];

    public IReadOnlyList<InstalledAppEntry> GetAllApps(bool forceRefresh = false) =>
        !forceRefresh && _cache is { } ready ? ready : WarmUpAsync(forceRefresh).GetAwaiter().GetResult();

    private IEnumerable<(string Name, string Id)> ReadPackageApps()
    {
        var current = new Dictionary<string, (string Name, string Id)[]>(StringComparer.OrdinalIgnoreCase);
        var manager = new PackageManager();
        foreach (var package in manager.FindPackagesForUserWithPackageTypes(string.Empty, PackageTypes.Main))
        {
            try
            {
                // FullName includes the version. GetAppListEntries excludes hidden helpers.
                string key = package.Id.FullName;
                if (!_packageApps.TryGetValue(key, out var apps))
                    apps = package.GetAppListEntries()
                        .Select(app => (app.DisplayInfo.DisplayName, app.AppUserModelId)).ToArray();
                current[key] = apps;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A single package can disappear or become inaccessible mid-scan.
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }
        _packageApps = current;
        return current.Values.SelectMany(apps => apps);
    }

    private IReadOnlyList<InstalledAppEntry> BuildIndex()
    {
        // Different apps can share a display name, including Microsoft's two Calendars.
        var entries = new Dictionary<string, InstalledAppEntry>(StringComparer.OrdinalIgnoreCase);
        var shortcuts = new Dictionary<string, Shortcut>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
        foreach (string root in _roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
                {
                    string link = file.FullName;
                    string extension = file.Extension.ToLowerInvariant();
                    if (extension is not (".lnk" or ".url" or ".appref-ms")) continue;
                    string name = Path.GetFileNameWithoutExtension(link).Trim();
                    if (name.Length == 0 ||
                        IgnoredNameTokens.Any(tok => name.Contains(tok, StringComparison.OrdinalIgnoreCase))) continue;

                    if (_shortcuts.TryGetValue(link, out var cached) && cached.Modified == file.LastWriteTimeUtc)
                    {
                        shortcuts[link] = cached;
                        continue;
                    }
                    string relative = Path.GetRelativePath(root, link);
                    int slash = relative.IndexOf(Path.DirectorySeparatorChar);
                    var (target, arguments) = extension == ".lnk"
                        ? WindowsTaskbarImportService.ResolveShortcutTarget(link) : (string.Empty, string.Empty);
                    var app = new InstalledAppEntry
                    {
                        DisplayName = name, ShortcutPath = link, ExecutablePath = target,
                        FolderName = slash > 0 ? relative[..slash].Trim() : string.Empty,
                        Icon = _iconCache.GetIcon(0, link) ?? _iconCache.GetIcon(0, target)
                    };
                    shortcuts[link] = new Shortcut(file.LastWriteTimeUtc, app, arguments);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Directory enumeration is lazy. Keep the other Start roots available.
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }

        _shortcuts = shortcuts;
        // Common and per-user Programs can contain the same link. Browser apps
        // sharing an executable may still have different launch arguments.
        var seenShortcutAumids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var shortcut in shortcuts.Values.DistinctBy(s => (
            s.App.DisplayName.ToUpperInvariant(),
            (s.App.ExecutablePath.Length == 0 ? s.App.ShortcutPath : s.App.ExecutablePath).ToUpperInvariant(),
            s.Arguments)))
        {
            entries[shortcut.App.ShortcutPath] = shortcut.App;
            try
            {
                if (shortcut.App.ShortcutPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    string? aumid = ShellAppIdentity.Read(shortcut.App.ShortcutPath);
                    if (!string.IsNullOrWhiteSpace(aumid))
                        seenShortcutAumids.Add(aumid);
                }
            }
            catch { }
        }

        try
        {
            foreach (var (name, id) in _packages())
            {
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                if (seenShortcutAumids.Contains(id)) continue;
                string target = @"shell:AppsFolder\" + id;
                entries[target] = new InstalledAppEntry
                {
                    DisplayName = name, ShortcutPath = target, ExecutablePath = target,
                    Icon = _iconCache.GetIcon(0, target)
                };
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Restricted package catalog. Preserve the last working package list if available.
            System.Diagnostics.Debug.WriteLine(ex.Message);
            foreach (var app in GetAllIndexed())
                if (app.ShortcutPath.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
                    entries.TryAdd(app.ShortcutPath, app);
        }

        var sorted = entries.Values.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.ShortcutPath, StringComparer.OrdinalIgnoreCase).ToArray();
        if (_cache is { } previous && previous.SequenceEqual(sorted)) return previous;
        return _cache = sorted;
    }

    public IReadOnlyList<InstalledAppEntry> Search(string query, int maxResults = 24)
    {
        var all = GetAllIndexed();
        if (all.Count == 0 && !IsIndexed)
            _ = WarmUpAsync();
        if (string.IsNullOrWhiteSpace(query))
        {
            return all.Take(maxResults).ToList();
        }

        string q = query.Trim();
        return all
            .Where(a => a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.DisplayName.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .ToList();
    }

    public static IReadOnlyList<AppDrawerGroup> GroupApps(IReadOnlyList<InstalledAppEntry> apps)
    {
        var result = new List<AppDrawerGroup>();
        var remaining = new List<InstalledAppEntry>();

        // 1. Group by Start Menu top-level folder when folder has >= 2 apps.
        var byFolder = apps
            .Where(a => !string.IsNullOrWhiteSpace(a.FolderName))
            .GroupBy(a => a.FolderName, StringComparer.OrdinalIgnoreCase);

        foreach (var group in byFolder)
        {
            var items = group.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            if (items.Count >= 2)
                result.Add(new AppDrawerGroup(group.Key, items, IsFolder: true));
            else
                remaining.AddRange(items);
        }

        remaining.AddRange(apps.Where(a => string.IsNullOrWhiteSpace(a.FolderName)));

        // 2. Group remaining apps sharing the same leading brand/suite word (>= 3 chars, >= 2 apps).
        var byPrefix = remaining
            .GroupBy(a => LeadingWord(a.DisplayName), StringComparer.OrdinalIgnoreCase);

        foreach (var group in byPrefix)
        {
            var items = group.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            if (!string.IsNullOrEmpty(group.Key) && items.Count >= 2)
                result.Add(new AppDrawerGroup(group.Key, items, IsFolder: true));
            else
            {
                foreach (var item in items)
                    result.Add(new AppDrawerGroup(item.DisplayName, [item], IsFolder: false));
            }
        }

        return result
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string LeadingWord(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        string trimmed = name.Trim();
        int space = trimmed.IndexOfAny([' ', '-', '_']);
        if (space <= 0) return string.Empty;
        string word = trimmed[..space].Trim();
        return word.Length >= 3 ? word : string.Empty;
    }
}
