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
    private readonly System.Windows.Threading.DispatcherTimer _debounceTimer;
    private readonly System.Windows.Threading.DispatcherTimer _autoScanTimer;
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
        _debounceTimer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            if (IsLoaded) _ = RefreshAsync();
        };

        _autoScanTimer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _autoScanTimer.Tick += (_, _) =>
        {
            if (IsLoaded) _ = RefreshAsync();
        };

        Loaded += (_, _) =>
        {
            if (_trayHost is not null)
            {
                _trayHost.IconsChanged += OnHostIconsChanged;
                if (_trayHost.IsRunning && _trayHost.GetActiveIcons().Count == 0)
                    _trayHost.BroadcastTaskbarCreated();
            }
            _autoScanTimer.Start();
            _ = RefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            _debounceTimer.Stop();
            _autoScanTimer.Stop();
            if (_trayHost is not null)
                _trayHost.IconsChanged -= OnHostIconsChanged;
        };
    }

    private void OnHostIconsChanged()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsLoaded) return;
            _debounceTimer.Stop();
            _debounceTimer.Start();
        });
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

        // Live hosted icon: dispatch authentic right-click context menu directly to the app.
        // If UIPI blocks PostMessage (e.g. elevated/SYSTEM apps like AnyDesk), fall through to KinBar's menu.
        if (model.Entry.HostedIcon is not null)
        {
            Point? cursor = GetCursorScreenPoint();
            if (WindowsTrayService.HandleTrayClick(model.Entry, TrayMouseAction.RightClick, cursor))
            {
                _closeDeck();
                return;
            }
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

        if (model.Entry.ProcessId is not null || !string.IsNullOrWhiteSpace(model.Entry.ExecutablePath))
        {
            menu.Items.Add(new Separator { Margin = new Thickness(6, 4, 6, 4) });
            var quitItem = new MenuItem { Header = $"Quit {model.DisplayName}" };
            quitItem.Click += (_, _) =>
            {
                _closeDeck();
                _ = Task.Run(async () =>
                {
                    WindowsTrayService.QuitTrayItem(model.Entry, force: false);
                    await Task.Delay(500).ConfigureAwait(false);
                    _ = Dispatcher.InvokeAsync(() => _ = RefreshAsync());
                });
            };
            menu.Items.Add(quitItem);

            var forceQuitItem = new MenuItem { Header = $"Force Quit {model.DisplayName}" };
            forceQuitItem.SetResourceReference(ForegroundProperty, "Kin.StatusAlertBrush");
            forceQuitItem.Click += (_, _) =>
            {
                _closeDeck();
                _ = Task.Run(async () =>
                {
                    WindowsTrayService.QuitTrayItem(model.Entry, force: true);
                    await Task.Delay(500).ConfigureAwait(false);
                    _ = Dispatcher.InvokeAsync(() => _ = RefreshAsync());
                });
            };
            menu.Items.Add(forceQuitItem);
        }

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
