using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KinBar.App.HoverCards;
using KinBar.App.Services;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Windows;

/// <summary>
/// Linux/GNOME-inspired 3-panel frosted Acrylic KinDesk Overview:
/// Live DWM window thumbnails, visual virtual desktop strip, workspace presets, and smart search.
/// </summary>
public partial class HomeOverviewWindow : Window
{
    private sealed record PinnedTileVm(PinnedAppEntry Entry, string DisplayName, BitmapSource? Icon);
    private sealed record WindowItemVm(RunningAppItem Item, string Title, string StatusText, BitmapSource? Icon);

    private readonly KinBarConfig _config;
    private readonly StartMenuIndexService _startMenu;
    private readonly IconCacheService _iconCache;
    private readonly WindowTrackerService _tracker;
    private readonly SmtcMediaService _media;
    private readonly ClipboardHistoryService _clipboard;
    private readonly CenterState _center;
    private readonly Action _saveConfig;
    private readonly SystemStatusService? _telemetry;
    private readonly Action? _openSettings;
    private readonly Action? _openAiMonitor;

    private readonly DispatcherTimer _headerTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<(IntPtr Handle, FrameworkElement Host)> _thumbnails = [];
    private List<InstalledAppEntry> _searchMatches = [];
    private List<SmartSearchAction> _smartMatches = [];
    private int _activeDesktopIndex;
    private IntPtr _hwnd;
    private bool _allowClose;
    private bool _loadingIndex;

    public HomeOverviewWindow(
        KinBarConfig config,
        StartMenuIndexService startMenu,
        IconCacheService iconCache,
        WindowTrackerService tracker,
        SmtcMediaService media,
        ClipboardHistoryService clipboard,
        CenterState center,
        Action saveConfig,
        SystemStatusService? telemetry = null,
        Action? openSettings = null,
        Action? openAiMonitor = null)
    {
        InitializeComponent();
        _config = config;
        _startMenu = startMenu;
        _iconCache = iconCache;
        _tracker = tracker;
        _media = media;
        _clipboard = clipboard;
        _center = center;
        _saveConfig = saveConfig;
        _telemetry = telemetry;
        _openSettings = openSettings;
        _openAiMonitor = openAiMonitor;

        _headerTimer.Tick += (_, _) => RefreshHeaderStatus();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget is not null)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }
        DwmGlassHelper.ApplyAcrylicCapsuleChrome(_hwnd, useRoundedCorners: false);
    }

    public void ShowOnMonitor(MonitorBounds monitor)
    {
        if (IsVisible)
        {
            HideOverview();
            return;
        }

        RefreshHeaderStatus();
        RefreshDesktopStrip();
        RefreshPresets();
        SearchBox.Text = string.Empty;
        RefreshPinned();
        RefreshWindows();

        CenterHubHost.Content = new CenterDeckCard(
            _media,
            _clipboard,
            _center,
            _saveConfig,
            HideOverview,
            () => { },
            null,
            "Overview",
            _telemetry,
            () => { HideOverview(); _openSettings?.Invoke(); },
            () => { HideOverview(); _openAiMonitor?.Invoke(); });

        Show();
        if (_hwnd != IntPtr.Zero)
        {
            var r = monitor.MonitorRect;
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, NativeMethods.SWP_SHOWWINDOW);
        }
        if (SystemParameters.ClientAreaAnimation)
        {
            BackdropGrid.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
                FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
            });
        }
        _headerTimer.Start();
        Activate();
        SearchBox.Focus();
        Dispatcher.InvokeAsync(RegisterAllThumbnails, DispatcherPriority.Loaded);
    }

    public void HideOverview()
    {
        _headerTimer.Stop();
        ClearThumbnails();
        CenterHubHost.Content = null;
        if (IsVisible)
        {
            Hide();
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        _headerTimer.Stop();
        ClearThumbnails();
        CenterHubHost.Content = null;
        Close();
    }

    private void RefreshHeaderStatus()
    {
        TopClockText.Text = DateTime.Now.ToString("HH:mm · ddd, d MMM");
        if (_telemetry?.LatestSnapshot is { } s)
        {
            string gpu = s.Performance.GpuPercent is double g ? $" · GPU {g:0}%" : string.Empty;
            TopVitalsText.Text = $"CPU {s.CpuPercent:0}% · RAM {s.MemoryPercent:0}%{gpu}";
        }

        var media = _media.CurrentState;
        if (media.HasSession)
        {
            TopMediaChip.Visibility = Visibility.Visible;
            TopMediaText.Text = $"{(media.IsPlaying ? "♪" : "❚❚")}  {media.Title}";
        }
        else
        {
            TopMediaChip.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnTopMediaClick(object sender, RoutedEventArgs e)
    {
        await _media.TogglePlayPauseAsync();
        RefreshHeaderStatus();
    }

    private void OnCloseOverviewClick(object sender, RoutedEventArgs e) => HideOverview();

    private void OnStartFocus25Click(object sender, RoutedEventArgs e)
    {
        if (_center.Focus is null || _center.Focus.Contains("complete", StringComparison.OrdinalIgnoreCase))
            _center.ToggleFocus();
        RefreshPresets();
    }

    private void RefreshDesktopStrip()
    {
        DesktopStrip.Children.Clear();
        string[] labels = ["Desk 1", "Desk 2", "Desk 3"];
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            bool active = idx == _activeDesktopIndex;
            var btn = new Button
            {
                Content = labels[i],
                Style = (Style)FindResource("KinPillButtonStyle"),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 0),
                FontSize = 11.5
            };
            if (active)
            {
                btn.Background = new SolidColorBrush(Color.FromArgb(0x20, 0xD9, 0xEC, 0x8C));
                btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0xEC, 0x8C));
                btn.Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xEC, 0xE4));
            }
            else
            {
                btn.Background = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
                btn.BorderBrush = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
                btn.Foreground = new SolidColorBrush(Color.FromRgb(0xCF, 0xC3, 0xCB));
            }
            btn.Click += (_, _) =>
            {
                int delta = idx - _activeDesktopIndex;
                _activeDesktopIndex = idx;
                for (int step = 0; step < Math.Abs(delta); step++)
                    SendVirtualDesktopHotkey((ushort)(delta > 0 ? 0x27 : 0x25));
                RefreshDesktopStrip();
            };
            DesktopStrip.Children.Add(btn);
        }
    }

    private void RefreshPresets()
    {
        PresetsPanel.Children.Clear();

        var focusBtn = new Button
        {
            Content = _center.Focus is not null && !_center.Focus.Contains("complete", StringComparison.OrdinalIgnoreCase)
                ? "Stop Focus"
                : "Focus",
            Style = (Style)FindResource("KinPillButtonStyle"),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 5, 0),
            FontSize = 10.5
        };
        focusBtn.Click += (_, _) => { _center.ToggleFocus(); RefreshPresets(); };
        PresetsPanel.Children.Add(focusBtn);

        var cleanBtn = new Button
        {
            Content = "Clean Desk",
            Style = (Style)FindResource("KinPillButtonStyle"),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 5, 0),
            FontSize = 10.5,
            ToolTip = "Minimize to desktop (Win+D)"
        };
        cleanBtn.Click += (_, _) =>
        {
            HideOverview();
            Capsules.QuickSettings.ToggleDesktop();
        };
        PresetsPanel.Children.Add(cleanBtn);

        foreach (var preset in _config.KinDeskPresets.ToList())
        {
            var p = preset;
            var btn = new Button
            {
                Content = p.Name,
                Style = (Style)FindResource("KinPillButtonStyle"),
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(0, 0, 5, 0),
                FontSize = 10.5,
                ToolTip = $"Launch {p.Targets.Count} workspace app(s) · Right-click to remove"
            };
            btn.Click += (_, _) =>
            {
                foreach (string target in p.Targets)
                    WindowTrackerService.LaunchApp(target);
                if (p.EnableFocus && _center.Focus is null) _center.ToggleFocus();
                HideOverview();
            };
            btn.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                _config.KinDeskPresets.Remove(p);
                _saveConfig();
                RefreshPresets();
            };
            PresetsPanel.Children.Add(btn);
        }

        var saveBtn = new Button
        {
            Content = "+ Save",
            Style = (Style)FindResource("KinPillButtonStyle"),
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 10.5,
            ToolTip = "Save currently open apps as a KinDesk workspace"
        };
        saveBtn.SetResourceReference(ForegroundProperty, "Kin.AccentBrush");
        saveBtn.Click += (_, _) =>
        {
            var openExes = _tracker.CurrentItems
                .SelectMany(g => g.Windows.Count > 0 ? g.Windows : (g.IsRunning ? [g] : Array.Empty<RunningAppItem>()))
                .Select(w => w.ExecutablePath)
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(6)
                .ToList();
            if (openExes.Count == 0) return;

            _config.KinDeskPresets.Add(new KinDeskWorkspacePreset
            {
                Name = $"Space {_config.KinDeskPresets.Count + 1}",
                Targets = openExes,
                EnableFocus = false
            });
            _saveConfig();
            RefreshPresets();
        };
        PresetsPanel.Children.Add(saveBtn);
    }

    private void RefreshPinned()
    {
        var source = _config.DrawerPinnedApps.Count > 0 ? _config.DrawerPinnedApps : _config.PinnedApps;
        var pinned = source.Take(12).Select(p =>
            new PinnedTileVm(p, p.DisplayName, _iconCache.GetIcon(IntPtr.Zero, p.LaunchTarget))).ToList();
        PinnedAppsGrid.ItemsSource = pinned;
        EmptyAppsText.Text = "No pinned apps yet. Add apps from the App Drawer to see them here.";
        EmptyAppsText.Visibility = pinned.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SmartHitsList.Visibility = Visibility.Collapsed;
        PinnedAppsGrid.Visibility = Visibility.Visible;
        SearchResultsList.Visibility = Visibility.Collapsed;
    }

    private void RefreshWindows()
    {
        ClearThumbnails();
        var running = _tracker.CurrentItems
            .SelectMany(g => g.Windows.Count > 0 ? g.Windows : (g.IsRunning ? [g] : Array.Empty<RunningAppItem>()))
            .Select(w => new WindowItemVm(
                w,
                w.Title,
                w.IsActive ? "Active window" : w.IsMinimized ? "Minimized" : "Running",
                w.Icon))
            .ToList();

        WindowsList.ItemsSource = running;
        WindowCountText.Text = running.Count == 1 ? "1 open" : $"{running.Count} open";
        NoWindowsText.Text = !_tracker.IsHookActive
            ? "Window tracking is unavailable right now."
            : "No open windows yet.";
        NoWindowsText.Visibility = running.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (IsVisible)
            Dispatcher.InvokeAsync(RegisterAllThumbnails, DispatcherPriority.Loaded);
    }

    private void RegisterAllThumbnails()
    {
        ClearThumbnails();
        if (!IsVisible || _hwnd == IntPtr.Zero) return;

        for (int i = 0; i < WindowsList.Items.Count; i++)
        {
            if (WindowsList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) continue;
            if (cp.ContentTemplate?.FindName("ThumbHost", cp) is not FrameworkElement host) continue;
            if (host.Tag is not WindowItemVm vm || vm.Item.Hwnd == IntPtr.Zero) continue;

            if (DwmRegisterThumbnail(_hwnd, vm.Item.Hwnd, out IntPtr thumb) == 0 && thumb != IntPtr.Zero)
            {
                _thumbnails.Add((thumb, host));
            }
        }
        UpdateThumbnailRects();
    }

    private void UpdateThumbnailRects()
    {
        if (!IsVisible || _hwnd == IntPtr.Zero || _thumbnails.Count == 0) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        Point scrollOrigin = WindowScroll.TranslatePoint(new Point(0, 0), this);
        var viewport = new Rect(scrollOrigin.X, scrollOrigin.Y, WindowScroll.ActualWidth, WindowScroll.ActualHeight);

        foreach (var (thumb, host) in _thumbnails)
        {
            if (!host.IsVisible || host.ActualWidth <= 2 || host.ActualHeight <= 2)
            {
                HideThumb(thumb);
                continue;
            }

            Point pt = host.TranslatePoint(new Point(0, 0), this);
            var hostRect = new Rect(pt.X, pt.Y, host.ActualWidth, host.ActualHeight);
            if (!viewport.IntersectsWith(hostRect))
            {
                HideThumb(thumb);
                continue;
            }

            var clipped = Rect.Intersect(viewport, hostRect);
            if (DwmQueryThumbnailSourceSize(thumb, out var size) != 0 || size.X <= 0 || size.Y <= 0)
            {
                HideThumb(thumb);
                continue;
            }

            double scale = Math.Min(hostRect.Width / size.X, hostRect.Height / size.Y);
            double dstW = size.X * scale;
            double dstH = size.Y * scale;
            double dstX = hostRect.Left + (hostRect.Width - dstW) / 2.0;
            double dstY = hostRect.Top + (hostRect.Height - dstH) / 2.0;
            var fitRect = new Rect(dstX, dstY, dstW, dstH);
            var visibleDest = Rect.Intersect(fitRect, clipped);
            if (visibleDest.IsEmpty || visibleDest.Width <= 1 || visibleDest.Height <= 1)
            {
                HideThumb(thumb);
                continue;
            }

            // Clip both source and destination proportionally so thumbnails never bleed over the header when scrolled.
            int srcL = (int)Math.Round(((visibleDest.Left - fitRect.Left) / fitRect.Width) * size.X);
            int srcT = (int)Math.Round(((visibleDest.Top - fitRect.Top) / fitRect.Height) * size.Y);
            int srcR = (int)Math.Round(((visibleDest.Right - fitRect.Left) / fitRect.Width) * size.X);
            int srcB = (int)Math.Round(((visibleDest.Bottom - fitRect.Top) / fitRect.Height) * size.Y);

            var props = new ThumbnailProperties
            {
                Flags = 0x1 | 0x2 | 0x4 | 0x8, // DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_OPACITY | DWM_TNP_VISIBLE
                Opacity = 255,
                Visible = 1,
                Source = new NativeMethods.RECT
                {
                    Left = Math.Clamp(srcL, 0, size.X),
                    Top = Math.Clamp(srcT, 0, size.Y),
                    Right = Math.Clamp(srcR, 0, size.X),
                    Bottom = Math.Clamp(srcB, 0, size.Y)
                },
                Destination = new NativeMethods.RECT
                {
                    Left = (int)Math.Round(visibleDest.Left * dpi.DpiScaleX),
                    Top = (int)Math.Round(visibleDest.Top * dpi.DpiScaleY),
                    Right = (int)Math.Round(visibleDest.Right * dpi.DpiScaleX),
                    Bottom = (int)Math.Round(visibleDest.Bottom * dpi.DpiScaleY)
                }
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    private static void HideThumb(IntPtr thumb)
    {
        var props = new ThumbnailProperties { Flags = 0x8, Visible = 0 };
        DwmUpdateThumbnailProperties(thumb, ref props);
    }

    private void ClearThumbnails()
    {
        foreach (var (thumb, _) in _thumbnails)
        {
            if (thumb != IntPtr.Zero)
                DwmUnregisterThumbnail(thumb);
        }
        _thumbnails.Clear();
    }

    private void OnWindowScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateThumbnailRects();

    private async void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        string q = SearchBox.Text ?? string.Empty;
        SearchHint.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(q))
        {
            _smartMatches = [];
            _searchMatches = [];
            RefreshPinned();
            return;
        }

        if (!_startMenu.IsIndexed)
        {
            _smartMatches = [];
            _searchMatches = [];
            SmartHitsList.Visibility = Visibility.Collapsed;
            PinnedAppsGrid.Visibility = Visibility.Collapsed;
            SearchResultsList.ItemsSource = null;
            SearchResultsList.Visibility = Visibility.Visible;
            EmptyAppsText.Text = "Loading installed apps…";
            EmptyAppsText.Visibility = Visibility.Visible;
            if (!_loadingIndex)
            {
                _loadingIndex = true;
                try
                {
                    await _startMenu.WarmUpAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                }
                finally
                {
                    _loadingIndex = false;
                }
            }

            if (string.Equals(SearchBox.Text, q, StringComparison.Ordinal))
            {
                RefreshSearchResults(q);
            }
            return;
        }

        RefreshSearchResults(q);
    }

    private void RefreshSearchResults(string q)
    {
        _smartMatches = AppDrawerSmartSearch.Evaluate(q).ToList();
        _searchMatches = _startMenu.Search(q, 24).ToList();
        SmartHitsList.ItemsSource = _smartMatches;
        SmartHitsList.Visibility = _smartMatches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PinnedAppsGrid.Visibility = Visibility.Collapsed;
        SearchResultsList.Visibility = Visibility.Visible;
        SearchResultsList.ItemsSource = _searchMatches;
        EmptyAppsText.Text = _smartMatches.Count == 0 && _searchMatches.Count == 0
            ? "No apps or settings matched your search."
            : string.Empty;
        EmptyAppsText.Visibility = _smartMatches.Count == 0 && _searchMatches.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (_smartMatches.Count > 0)
        {
            ExecuteSmart(_smartMatches[0]);
            e.Handled = true;
        }
        else if (_searchMatches.Count > 0)
        {
            WindowTrackerService.LaunchApp(_searchMatches[0].ShortcutPath);
            HideOverview();
            e.Handled = true;
        }
    }

    private void OnSmartHitClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SmartSearchAction action })
            ExecuteSmart(action);
    }

    private void ExecuteSmart(SmartSearchAction action)
    {
        HideOverview();
        switch (action.Kind)
        {
            case SmartActionKind.CopyResult:
                try { Clipboard.SetText(action.Payload); } catch { }
                break;
            case SmartActionKind.LaunchUri:
            case SmartActionKind.RunCommand:
                try { Process.Start(new ProcessStartInfo(action.Payload) { UseShellExecute = true }); } catch { }
                break;
        }
    }

    private void OnPinnedClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PinnedTileVm vm })
        {
            WindowTrackerService.LaunchApp(vm.Entry.LaunchTarget, vm.Entry.Arguments);
            HideOverview();
        }
    }

    private void OnInstalledClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InstalledAppEntry app })
        {
            WindowTrackerService.LaunchApp(app.ShortcutPath);
            HideOverview();
        }
    }

    private void OnSwitchWindowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WindowItemVm vm })
        {
            _tracker.ActivateOrToggleApp(vm.Item);
            HideOverview();
        }
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WindowItemVm vm } && vm.Item.Hwnd != IntPtr.Zero)
        {
            _tracker.CloseWindow(vm.Item.Hwnd);
            Dispatcher.InvokeAsync(RefreshWindows, DispatcherPriority.Background);
        }
    }

    private void OnPanelClick(object sender, MouseButtonEventArgs e) => e.Handled = true;
    private void OnBackdropClick(object sender, MouseButtonEventArgs e) => HideOverview();

    private void OnPrevDesktopClick(object sender, RoutedEventArgs e)
    {
        _activeDesktopIndex = Math.Max(0, _activeDesktopIndex - 1);
        SendVirtualDesktopHotkey(0x25);
        RefreshDesktopStrip();
    }

    private void OnNextDesktopClick(object sender, RoutedEventArgs e)
    {
        _activeDesktopIndex = Math.Min(2, _activeDesktopIndex + 1);
        SendVirtualDesktopHotkey(0x27);
        RefreshDesktopStrip();
    }

    private void OnNewDesktopClick(object sender, RoutedEventArgs e)
    {
        SendVirtualDesktopHotkey(0x44);
        RefreshDesktopStrip();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            HideOverview();
    }

    private void OnWindowDeactivated(object sender, EventArgs e)
    {
        if (!_allowClose && IsVisible)
            HideOverview();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public NativeMethods.RECT Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(IntPtr host, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi.dll")]
    private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out NativeMethods.POINT size);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailProperties props);
    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

    private static void SendVirtualDesktopHotkey(ushort finalKey)
    {
        try
        {
            static DesktopInput Key(ushort vk, bool up, bool ext = false) => new()
            {
                Type = 1,
                Data = new DesktopPayload { Key = vk, Flags = (up ? 2u : 0u) | (ext ? 1u : 0u) }
            };
            bool isArrow = finalKey is 0x25 or 0x27;
            DesktopInput[] inputs =
            [
                Key(0x5B, false, true),
                Key(0x11, false),
                Key(finalKey, false, isArrow),
                Key(finalKey, true, isArrow),
                Key(0x11, true),
                Key(0x5B, true, true)
            ];
            _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<DesktopInput>());
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DesktopInput { public uint Type; public DesktopPayload Data; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DesktopMouse { public uint X, Y, Data, Flags, Time; public nuint Extra; }

    [StructLayout(LayoutKind.Explicit)]
    private struct DesktopPayload
    {
        [FieldOffset(0)] public ushort Key;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(0)] public DesktopMouse Mouse;
        [FieldOffset(0)] public nint Align;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, DesktopInput[] pInputs, int cbSize);
}
