using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KinDeck.App.Services;

namespace KinDeck.App.Windows;

public partial class FenceWindow
{
    private string? _unavailablePortal;
    private bool PortalNeedsRetry => _unavailablePortal != null && _unavailablePortal == ActivePortalFolderPath;

    private void UpdateAddButton()
    {
        bool portal = !string.IsNullOrWhiteSpace(ActivePortalFolderPath);
        AddGlyph.Text = PortalNeedsRetry ? "\uE72C" : portal ? "\uE8A7" : "\uE710";
        AddLabel.Text = PortalNeedsRetry ? "Retry folder" : portal ? "Open folder" : "Add item";
        AddItemBtn.ToolTip = PortalNeedsRetry ? "Retry folder connection" : portal ? "Open portal folder" : "Add file or app";
    }

    private static string FormatPortalBreadcrumb(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string folder = Path.GetFileName(trimmed);
        string? parentDir = Path.GetDirectoryName(trimmed);
        string parent = string.IsNullOrEmpty(parentDir) ? string.Empty : Path.GetFileName(parentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(folder)) return $"‹  {path}";
        return string.IsNullOrEmpty(parent) ? $"‹  {folder}" : $"‹  {parent} › {folder}";
    }

    public void RefreshItems()
    {
        CancelIconLoad();
        var cts = new CancellationTokenSource();
        _iconLoadCts = cts;
        var ct = cts.Token;

        var tiles = new List<FenceTileVm>();
        var uncached = new List<FenceTileVm>();
        string? portalPath = ActivePortalFolderPath;
        bool isPortal = !string.IsNullOrWhiteSpace(portalPath);

        bool unavailable = false;
        bool truncated = false;
        if (isPortal)
        {
            try
            {
                var entries = Directory.EnumerateFileSystemEntries(portalPath!)
                    .Where(p =>
                    {
                        string name = Path.GetFileName(p);
                        return !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(p => !Directory.Exists(p))
                    .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .Take(121);

                foreach (string entry in entries)
                {
                    if (tiles.Count == 120) { truncated = true; break; }
                    string label = Directory.Exists(entry)
                        ? Path.GetFileName(entry)
                        : Path.GetFileNameWithoutExtension(entry);
                    if (string.IsNullOrWhiteSpace(label)) label = Path.GetFileName(entry);
                    var tile = CreateTileVm(entry, label, entry, null, isPortalItem: true, out bool hasCachedIcon);
                    tiles.Add(tile);
                    if (!hasCachedIcon) uncached.Add(tile);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                unavailable = true;
            }
        }
        else
        {
            foreach (var item in ActiveItems)
            {
                string label = !string.IsNullOrWhiteSpace(item.Label)
                    ? item.Label
                    : DesktopShellHelper.IsVirtualShellPath(item.TargetPath)
                        ? "System Item"
                        : Path.GetFileNameWithoutExtension(item.TargetPath);
                var tile = CreateTileVm(item.Id, label, item.TargetPath, item.Arguments, isPortalItem: false, out bool hasCachedIcon);
                tiles.Add(tile);
                if (!hasCachedIcon) uncached.Add(tile);
            }
        }

        _unavailablePortal = unavailable ? portalPath : null;
        UpdateAddButton();
        ItemsList.ItemsSource = tiles;
        CountText.Text = unavailable ? "!" : truncated ? "120+" : tiles.Count.ToString();
        SideCountText.Text = CountText.Text;
        CountText.ToolTip = SideCountText.ToolTip = unavailable ? "Folder unavailable" :
            truncated ? "Showing the first 120 items" : tiles.Count == 1 ? "1 item" : $"{tiles.Count} items";
        bool isExpanded = !Config.IsRolledUp || _isHoverExpanded || _isPeeking;
        PortalPathBar.Visibility = isExpanded && isPortal ? Visibility.Visible : Visibility.Collapsed;
        if (isPortal) PortalPathText.Text = FormatPortalBreadcrumb(portalPath!);
        FooterStatusText.Text = unavailable
            ? "Folder unavailable"
            : isPortal
                ? "Linked folder · live portal"
                : Config.IsRolledUp && _isHoverExpanded
                    ? "Hover to peek · pin to keep open"
                    : tiles.Count == 1
                        ? "1 item · your collection"
                        : $"{tiles.Count} items · your collection";
        FooterBorder.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;

        EmptyHint.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = unavailable ? "Folder unavailable. Check the path or reconnect the drive." :
            isPortal ? "This folder is empty" : "Drop files, folders or apps here";

        if (uncached.Count > 0)
        {
            _ = Task.Run(() =>
            {
                var batch = new List<(FenceTileVm Tile, BitmapSource Icon)>(16);
                foreach (var tile in uncached)
                {
                    if (ct.IsCancellationRequested) return;
                    var icon = DesktopLayerHelper.ExtractIcon(tile.TargetPath);
                    if (icon is not null)
                        batch.Add((tile, icon));

                    if (batch.Count >= 16)
                    {
                        var flush = batch.ToArray();
                        batch.Clear();
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (ct.IsCancellationRequested) return;
                            foreach (var pair in flush)
                                pair.Tile.Icon = pair.Icon;
                        }, DispatcherPriority.Background);
                    }
                }

                if (batch.Count > 0 && !ct.IsCancellationRequested)
                {
                    var flush = batch.ToArray();
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested) return;
                        foreach (var pair in flush)
                            pair.Tile.Icon = pair.Icon;
                    }, DispatcherPriority.Background);
                }
            }, ct);
        }
    }

    private void CancelIconLoad()
    {
        if (_iconLoadCts is null) return;
        try { _iconLoadCts.Cancel(); } catch { }
        try { _iconLoadCts.Dispose(); } catch { }
        _iconLoadCts = null;
    }

    private static FenceTileVm CreateTileVm(string id, string label, string targetPath, string? args, bool isPortalItem, out bool hasCachedIcon)
    {
        hasCachedIcon = DesktopLayerHelper.TryGetCachedIcon(targetPath, out var icon);
        string mono = string.IsNullOrWhiteSpace(label) ? "?" : label.Trim()[..1].ToUpperInvariant();
        return new FenceTileVm(
            id: id,
            label: label,
            targetPath: targetPath,
            arguments: args,
            icon: icon,
            monogram: mono,
            removeVisibility: isPortalItem ? Visibility.Collapsed : Visibility.Visible,
            isPortalItem: isPortalItem);
    }

    private int _portalWatcherRetries;
    private void AttachPortalWatcher()
    {
        DisposeWatcher();
        if (_allowClose) return;
        string? portalPath = ActivePortalFolderPath;
        if (string.IsNullOrWhiteSpace(portalPath) || !Directory.Exists(portalPath))
            return;

        try
        {
            _portalWatcher = new FileSystemWatcher(portalPath!)
            {
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            _portalWatcherRetries = 0;
            FileSystemEventHandler handler = (_, args) =>
            {
                if (_allowClose) return;
                DesktopLayerHelper.InvalidateIcon(args.FullPath);
                Dispatcher.InvokeAsync(() =>
                {
                    if (_allowClose) return;
                    if (_isOccluded) { _portalRefreshDeferred = true; return; }
                    _portalDebounce.Stop();
                    _portalDebounce.Start();
                });
            };
            RenamedEventHandler renamed = (_, args) =>
            {
                if (_allowClose) return;
                DesktopLayerHelper.InvalidateIcon(args.OldFullPath);
                DesktopLayerHelper.InvalidateIcon(args.FullPath);
                Dispatcher.InvokeAsync(() =>
                {
                    if (_allowClose) return;
                    if (_isOccluded) { _portalRefreshDeferred = true; return; }
                    _portalDebounce.Stop();
                    _portalDebounce.Start();
                });
            };
            _portalWatcher.Created += handler;
            _portalWatcher.Deleted += handler;
            _portalWatcher.Changed += handler;
            _portalWatcher.Renamed += renamed;
            _portalWatcher.Error += (_, _) =>
            {
                if (_allowClose) return;
                int attempt = ++_portalWatcherRetries;
                if (attempt > 5) return;
                int delayMs = Math.Min(8000, 500 * (1 << (attempt - 1)));
                Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(delayMs);
                    if (_allowClose) return;
                    AttachPortalWatcher();
                    RefreshItems();
                });
            };
        }
        catch
        {
            DisposeWatcher();
        }
    }

    private void DisposeWatcher()
    {
        if (_portalWatcher is null) return;
        try
        {
            _portalWatcher.EnableRaisingEvents = false;
            _portalWatcher.Dispose();
        }
        catch { }
        _portalWatcher = null;
    }
}
