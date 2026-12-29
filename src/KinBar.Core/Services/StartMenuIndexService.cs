using System.IO;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

public sealed record AppDrawerGroup(string Name, IReadOnlyList<InstalledAppEntry> Apps, bool IsFolder);

/// <summary>
/// Lazily indexes Start Menu shortcuts for the customizable App Drawer.
/// Zero startup or idle CPU cost: scans once on first drawer open and caches in memory.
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
    private readonly object _lock = new();
    private volatile List<InstalledAppEntry>? _cache;
    private Task<IReadOnlyList<InstalledAppEntry>>? _warmTask;

    public bool IsIndexed => _cache is not null;

    public StartMenuIndexService(IconCacheService iconCache)
    {
        _iconCache = iconCache;
    }

    public Task<IReadOnlyList<InstalledAppEntry>> WarmUpAsync()
    {
        if (_cache is { } cached)
        {
            return Task.FromResult<IReadOnlyList<InstalledAppEntry>>(cached);
        }

        lock (_lock)
        {
            if (_cache is { } ready)
            {
                return Task.FromResult<IReadOnlyList<InstalledAppEntry>>(ready);
            }

            return _warmTask ??= Task.Run(() => GetAllApps());
        }
    }

    public IReadOnlyList<InstalledAppEntry> GetAllIndexed() => _cache ?? [];

    public IReadOnlyList<InstalledAppEntry> GetAllApps(bool forceRefresh = false)
    {
        if (_cache is { } existing && !forceRefresh)
        {
            return existing;
        }

        lock (_lock)
        {
            if (_cache is { } locked && !forceRefresh)
            {
                return locked;
            }

            var entries = new Dictionary<string, InstalledAppEntry>(StringComparer.OrdinalIgnoreCase);
            string[] roots =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
            ];

            foreach (string root in roots)
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories);
                }
                catch
                {
                    continue;
                }

                foreach (string lnk in files)
                {
                    string name = Path.GetFileNameWithoutExtension(lnk).Trim();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (IgnoredNameTokens.Any(tok => name.Contains(tok, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    if (entries.ContainsKey(name))
                    {
                        continue;
                    }

                    string relative = Path.GetRelativePath(root, lnk);
                    string[] parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
                    string folderName = parts.Length > 1 ? parts[0].Trim() : string.Empty;

                    (string target, _) = WindowsTaskbarImportService.ResolveShortcutTarget(lnk);
                    var icon = _iconCache.GetIcon(IntPtr.Zero, lnk) ??
                               (!string.IsNullOrWhiteSpace(target) ? _iconCache.GetIcon(IntPtr.Zero, target) : null);

                    entries[name] = new InstalledAppEntry
                    {
                        DisplayName = name,
                        ShortcutPath = lnk,
                        ExecutablePath = target,
                        FolderName = folderName,
                        Icon = icon
                    };
                }
            }

            var sorted = entries.Values
                .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _cache = sorted;
            _warmTask = null;
            return sorted;
        }
    }

    public IReadOnlyList<InstalledAppEntry> Search(string query, int maxResults = 24)
    {
        var all = GetAllApps();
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
