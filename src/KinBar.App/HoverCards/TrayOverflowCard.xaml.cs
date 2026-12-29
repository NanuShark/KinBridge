using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using KinBar.Core.Interop;
using KinBar.Core.Services;

namespace KinBar.App.HoverCards;

public partial class TrayOverflowCard : UserControl
{
    private readonly IconCacheService _iconCache;
    private readonly TrayHostService? _trayHost;
    private readonly Action _closeDeck;
    private bool _refreshing;
    private bool _refreshQueued;

    internal sealed record TrayTileModel(
        TrayItemEntry Entry,
        string DisplayName,
        string FullTooltip,
        BitmapSource? Icon,
        Visibility IconVisibility,
        Visibility MonogramVisibility,
        string Monogram);

    public TrayOverflowCard(
        IconCacheService iconCache,
        TrayHostService? trayHost,
        Action closeDeck)
    {
        InitializeComponent();
        _iconCache = iconCache;
        _trayHost = trayHost;
        _closeDeck = closeDeck;

        Loaded += (_, _) =>
        {
            if (_trayHost is not null)
                _trayHost.IconsChanged += OnHostIconsChanged;
            _ = RefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            if (_trayHost is not null)
                _trayHost.IconsChanged -= OnHostIconsChanged;
        };
    }

    private void OnHostIconsChanged()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsLoaded) return;
            _ = RefreshAsync();
        });
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _trayHost?.BroadcastTaskbarCreated();
        _ = Task.Delay(180).ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TrayTileModel model })
        {
            Point? cursor = GetCursorScreenPoint();
            _closeDeck();
            _ = Task.Run(() => WindowsTrayService.HandleTrayClick(model.Entry, TrayMouseAction.LeftClick, cursor));
        }
    }

    private void OnTileRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { Tag: TrayTileModel model } btn) return;
        e.Handled = true;

        // Live hosted icon: dispatch authentic right-click context menu directly to the app!
        if (model.Entry.HostedIcon is not null)
        {
            Point? cursor = GetCursorScreenPoint();
            _closeDeck();
            _ = Task.Run(() => WindowsTrayService.HandleTrayClick(model.Entry, TrayMouseAction.RightClick, cursor));
            return;
        }

        // Fallback menu for apps not yet registered via Shell_NotifyIcon.
        var menu = new ContextMenu
        {
            PlacementTarget = btn
        };
        menu.SetResourceReference(BackgroundProperty, "Kin.SurfaceFallbackBrush");
        menu.SetResourceReference(ForegroundProperty, "Kin.TextPrimaryBrush");
        menu.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
        menu.BorderThickness = new Thickness(1);
        menu.Padding = new Thickness(4);

        var openItem = new MenuItem { Header = $"Open {model.DisplayName}" };
        openItem.Click += (_, _) =>
        {
            _closeDeck();
            _ = Task.Run(() => WindowsTrayService.InvokeTrayItem(model.Entry));
        };
        menu.Items.Add(openItem);

        if (!string.IsNullOrWhiteSpace(model.Entry.ExecutablePath) && File.Exists(model.Entry.ExecutablePath))
        {
            var revealItem = new MenuItem { Header = "Open App Location" };
            revealItem.Click += (_, _) =>
            {
                _closeDeck();
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{model.Entry.ExecutablePath}\"") { UseShellExecute = true });
                }
                catch { }
            };
            menu.Items.Add(revealItem);
        }

        menu.Items.Add(new Separator());
        var rescanItem = new MenuItem { Header = "Rescan Tray Icons" };
        rescanItem.Click += (_, _) =>
        {
            _trayHost?.BroadcastTaskbarCreated();
            _ = RefreshAsync();
        };
        menu.Items.Add(rescanItem);

        menu.IsOpen = true;
    }

    private static Point? GetCursorScreenPoint() =>
        NativeMethods.GetCursorPos(out var pt) ? new Point(pt.X, pt.Y) : null;

    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            _refreshQueued = true;
            return;
        }
        _refreshing = true;
        try
        {
            do
            {
                _refreshQueued = false;
                TrayDiscoveryResult result = await Task.Run(() => WindowsTrayService.DiscoverTrayIcons(_iconCache, _trayHost));
                ApplyResult(result);
            }
            while (_refreshQueued && IsLoaded);
        }
        finally
        {
            _refreshing = false;
        }
    }

    public void ApplyResult(TrayDiscoveryResult result)
    {
        var tiles = result.Items.Select(entry =>
        {
            string mono = string.IsNullOrWhiteSpace(entry.Name) ? "?" : entry.Name[..1].ToUpperInvariant();
            string tip = string.IsNullOrWhiteSpace(entry.Tooltip) ? entry.Name : entry.Tooltip;
            return new TrayTileModel(
                Entry: entry,
                DisplayName: entry.Name,
                FullTooltip: tip,
                Icon: entry.Icon,
                IconVisibility: entry.Icon is not null ? Visibility.Visible : Visibility.Collapsed,
                MonogramVisibility: entry.Icon is null ? Visibility.Visible : Visibility.Collapsed,
                Monogram: mono);
        }).ToList();

        TrayItemsList.ItemsSource = tiles;
        CountText.Text = tiles.Count.ToString();
        EmptyStateText.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = tiles.Count == 0 ? "No hidden icons" : string.Empty;
    }
}
