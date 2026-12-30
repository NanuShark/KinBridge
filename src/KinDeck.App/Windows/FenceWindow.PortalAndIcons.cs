using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KinDeck.App.Services;

namespace KinDeck.App.Windows;

public partial class FenceWindow
{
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

        if (isPortal && Directory.Exists(portalPath))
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
                    .Take(120);

                foreach (string entry in entries)
                {
                    string label = Directory.Exists(entry)
                        ? Path.GetFileName(entry)
                        : Path.GetFileNameWithoutExtension(entry);
                    if (string.IsNullOrWhiteSpace(label)) label = Path.GetFileName(entry);
                    var tile = CreateTileVm(entry, label, entry, null, isPortalItem: true, out bool hasCachedIcon);
                    tiles.Add(tile);
                    if (!hasCachedIcon) uncached.Add(tile);
                }
            }
            catch { }
        }
        else
        {
            foreach (var item in ActiveItems)
            {
                string label = string.IsNullOrWhiteSpace(item.Label)
                    ? Path.GetFileNameWithoutExtension(item.TargetPath)
                    : item.Label;
                var tile = CreateTileVm(item.Id, label, item.TargetPath, item.Arguments, isPortalItem: false, out bool hasCachedIcon);
                tiles.Add(tile);
                if (!hasCachedIcon) uncached.Add(tile);
            }
        }

        ItemsList.ItemsSource = tiles;
        CountText.Text = tiles.Count.ToString();
        SideCountText.Text = tiles.Count.ToString();
        EmptyHint.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = isPortal ? "Portal folder is empty" : "Drop files, folders, or apps here";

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

    private void AttachPortalWatcher()
    {
        DisposeWatcher();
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
            FileSystemEventHandler handler = (_, args) =>
            {
                DesktopLayerHelper.InvalidateIcon(args.FullPath);
                Dispatcher.InvokeAsync(() =>
                {
                    if (_isOccluded) { _portalRefreshDeferred = true; return; }
                    _portalDebounce.Stop();
                    _portalDebounce.Start();
                });
            };
            RenamedEventHandler renamed = (_, args) =>
            {
                DesktopLayerHelper.InvalidateIcon(args.OldFullPath);
                DesktopLayerHelper.InvalidateIcon(args.FullPath);
                Dispatcher.InvokeAsync(() =>
                {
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
                Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(500);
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
