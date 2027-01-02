using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CoreKin.UI.Tokens;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Windows;

public partial class SettingsFlyoutWindow : Window
{
    private readonly KinBarConfig _config;
    private readonly ThemeManager _themeManager;
    private readonly Action<ThemePreset> _setTheme;
    private readonly Action<string?> _setDisplay;
    private readonly Action<DockEdge> _setEdge;
    private readonly Action<string, bool> _setWidgetEnabled;
    private readonly Action<bool> _setSafePreview;
    private readonly Action<bool> _setFullscreenHide;
    private readonly Action _relinkAll;
    private readonly Action _resetLayout;
    private readonly Action _exitApp;

    private readonly Action _layoutChanged;
    private IntPtr _hwnd;
    private uint _acrylicTint = 0x06101B2Bu;
    private bool _syncingGap;
    private bool _syncingUtility;
    private bool _switchingLayout;
    private bool _allowClose;

    public SettingsFlyoutWindow(
        KinBarConfig config,
        ThemeManager themeManager,
        CorinBridgeService corin,
        Action<ThemePreset> setTheme,
        Action<DockEdge> setEdge,
        Action<string?> setDisplay,
        Action<string, bool> setWidgetEnabled,
        Action metricsChanged,
        Action layoutChanged,
        Action<bool> setSafePreview,
        Action<bool> setFullscreenHide,
        Action<bool> setCorinEnabled,
        Action relinkAll,
        Action resetLayout,
        Action exitApp)
    {
        InitializeComponent();
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            if (!_switchingLayout) Hide();
        };
        SizeChanged += (_, _) => { if (IsVisible) PositionAtAnchor(); };
        _layoutChanged = layoutChanged;
        _metricsChanged = metricsChanged;
        _config = config;
        DataContext = config;
        _themeManager = themeManager;
        _ = corin;
        _setTheme = setTheme;
        _setEdge = setEdge;
        _setDisplay = setDisplay;
        _setWidgetEnabled = setWidgetEnabled;
        _setSafePreview = setSafePreview;
        _setFullscreenHide = setFullscreenHide;
        _ = setCorinEnabled;
        _relinkAll = relinkAll;
        _resetLayout = resetLayout;
        _exitApp = exitApp;

        SyncUi();
        SelectSettingsTab("Appearance");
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
        DwmGlassHelper.ConfigureToolWindow(_hwnd, noActivate: false);
        FlyoutBorder.SetResourceReference(Border.BackgroundProperty, "Kin.SurfaceElevatedBrush");
    }

    public void UpdateAcrylicTint(uint tint)
    {
        _acrylicTint = tint;
        if (!AllowsTransparency && _hwnd != IntPtr.Zero)
        {
            DwmGlassHelper.UpdateAcrylicTint(_hwnd, tint);
        }
    }

    private NativeMethods.RECT _anchor;
    private DockEdge _edge;

    public void ShowNear(NativeMethods.RECT anchorRect, DockEdge edge, string? initialTab = null)
    {
        _anchor = anchorRect;
        _edge = edge;
        SelectSettingsTab(string.IsNullOrEmpty(initialTab) ? "Appearance" : initialTab);
        SyncUi();
        Show();
        UpdateLayout();
        double originX = PositionAtAnchor();
        PanelPerspective.AnimateEntrance(FlyoutBorder, edge, PanelMotion.Settings, originX);
        Activate();
    }

    private double PositionAtAnchor()
    {
        var anchorRect = _anchor;
        var edge = _edge;
        MonitorBounds primary = DwmGlassHelper.ForAnchor(anchorRect);
        var (dpiScaleX, dpiScaleY) = PanelPerspective.GetMonitorDpi(primary, this);
        var work = primary.WorkRect;
        double room = edge == DockEdge.Bottom ? anchorRect.Top - work.Top : work.Bottom - anchorRect.Bottom;
        MaxHeight = Math.Max(260, Math.Min(650, room / dpiScaleY - 16));
        MaxWidth = Math.Max(320, work.Width / dpiScaleX - 20);
        double wPx = (ActualWidth > 0 ? ActualWidth : Width) * dpiScaleX;
        double hPx = (ActualHeight > 0 ? ActualHeight : 540) * dpiScaleY;

        double targetX = work.Left + (work.Width - wPx) / 2;
        double targetY = edge == DockEdge.Bottom
            ? anchorRect.Top - hPx - 8 * dpiScaleY
            : anchorRect.Bottom + 8 * dpiScaleY;

        (double cx, double cy) = LayoutPersistenceService.ClampToAvailableMonitors(targetX, targetY, wPx, hPx, [primary]);

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, (int)Math.Round(cx), (int)Math.Round(cy), 0, 0, NativeMethods.SWP_NOSIZE);
        }
        int anchorCx = (anchorRect.Left + anchorRect.Right) / 2;
        return wPx > 1 ? Math.Clamp((anchorCx - cx) / wPx, 0.1, 0.9) : 0.9;
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    private void CycleDisplay(object sender, RoutedEventArgs e)
    {
        var monitors = DwmGlassHelper.GetMonitors();
        if (monitors.Count < 2) return;
        int index = monitors.ToList().IndexOf(DwmGlassHelper.SelectDisplay(monitors, _config.DockDisplay));
        var next = monitors[(index + 1) % monitors.Count];
        Hide();
        _setDisplay(next.IsPrimary ? null : next.DeviceName);
    }

    private string _activeSettingsTab = "Layout";

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private void OnSettingsTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab })
        {
            SelectSettingsTab(tab);
            FrameworkElement? target = (((Button)sender).Content as string) switch
            {
                "Performance" => TelemetryHeading,
                "Fusion" => LayoutHeading,
                "Prism" when GlassOptions.IsVisible => GlassOptions,
                "Dynamic Hub" => WidgetCenterCheck,
                _ => null
            };
            target?.BringIntoView();
        }
    }

    private void SelectSettingsTab(string tab)
    {
        if (_activeSettingsTab != tab) SettingsScroll.ScrollToTop();
        _activeSettingsTab = tab;
        SectionTitle.Text = tab;
        TrayPanel.Visibility = tab == "Tray icon" ? Visibility.Visible : Visibility.Collapsed;
        ClockPanel.Visibility = tab == "Clock" ? Visibility.Visible : Visibility.Collapsed;
        PinsPanel.Visibility = tab == "Pinned apps" ? Visibility.Visible : Visibility.Collapsed;
        if (tab == "Pinned apps") RefreshPins();
        HomePanel.Visibility = tab == "Home" ? Visibility.Visible : Visibility.Collapsed;
        TabLayoutPanel.Visibility = tab == "Layout" ? Visibility.Visible : Visibility.Collapsed;
        TabAppearancePanel.Visibility = tab == "Appearance" ? Visibility.Visible : Visibility.Collapsed;
        TabWidgetsPanel.Visibility = tab == "Widgets" ? Visibility.Visible : Visibility.Collapsed;
        TabSystemPanel.Visibility = tab == "System" ? Visibility.Visible : Visibility.Collapsed;

        ThemeTokens tokens = _themeManager.CurrentTokens;
        var activeFill = Freeze(new SolidColorBrush(Color.FromArgb(0x36, tokens.AccentColor.R, tokens.AccentColor.G, tokens.AccentColor.B)));
        var activeBorder = TryFindResource("Kin.SubtleBorderBrush") as Brush ?? Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));

        foreach (Button btn in SettingsTabs.Children)
        {
            bool selected = (string)btn.Tag == tab;
            btn.Background = selected ? new SolidColorBrush(Color.FromRgb(217,236,140)) : Brushes.Transparent;
            btn.Foreground = selected ? new SolidColorBrush(Color.FromRgb(37,31,42)) : Brushes.WhiteSmoke;
            btn.BorderBrush = selected ? activeBorder : Brushes.Transparent;
        }
    }

    private void SyncUi()
    {
        var monitors = DwmGlassHelper.GetMonitors();
        DisplayBtn.Visibility = monitors.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var display = DwmGlassHelper.SelectDisplay(monitors, _config.DockDisplay);
        DisplayBtn.Content = $"Dock on {display.DeviceName.Replace(@"\\.\", "")} · Move to next display";
        ThemeTokens tokens = _themeManager.CurrentTokens;
        var activeBorder = Freeze(new SolidColorBrush(tokens.AccentColor));
        var activeFill = Freeze(new SolidColorBrush(Color.FromArgb(0x30, tokens.AccentColor.R, tokens.AccentColor.G, tokens.AccentColor.B)));
        var idleFill = TryFindResource("Kin.PillIdleBrush") as Brush ?? Freeze(new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)));
        var idleBorder = TryFindResource("Kin.SubtleBorderBrush") as Brush ?? Freeze(new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)));
        SelectSettingsTab(_activeSettingsTab);
        FolioGrouping.IsChecked = !_config.FreeformLayout && (_config.FolioLayout ??
            _config.ActiveTheme is ThemePreset.FolioPorcelain or ThemePreset.FolioSmokedGlass);
        SampleClock.Text = DateTime.Now.ToString(_config.Clock12Hour ? "h:mm tt" : "HH:mm");
        foreach (var button in TrayPanel.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().SelectMany(group => group.Children.OfType<Button>()))
            SetPillState(button, (string)button.Tag == _config.TrayAction, activeFill, activeBorder, idleFill, idleBorder);

        SetPillState(FreeformBtn, _config.FreeformLayout, activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(SignatureBtn, !_config.FreeformLayout && _config.SignatureLayout, activeFill, activeBorder, idleFill, idleBorder);
        Emphasis.IsChecked = _config.EmphasizeCenter;
        Unified.IsEnabled = !_config.FreeformLayout;
        Unified.IsChecked = !_config.UsesIslands;
        SetPillState(FloatingBtn, !_config.FreeformLayout && !_config.SignatureLayout, activeFill, activeBorder, idleFill, idleBorder);
        LockLayout.IsChecked = _config.LayoutLocked;
        GapRow.Visibility = !_config.FreeformLayout && _config.FloatingLayout ? Visibility.Visible : Visibility.Collapsed;
        _syncingGap = true;
        GapSlider.Value = _config.IslandSpacing;
        _syncingGap = false;
        bool premium = ThemeManager.IsLivingGlass(_config.ActiveTheme);
        GlassOptions.Visibility = premium ? Visibility.Visible : Visibility.Collapsed;
        SetPillState(ThemePremiumBtn, premium && !ThemeManager.IsSignatureFinish(_config.ActiveTheme), activeFill, activeBorder, idleFill, idleBorder);
        foreach (var finishBtn in new[] { FolioLight, FolioSmoke, FinishBlackPearlBtn, FinishChampagneBtn, FinishGlacierBtn, FinishGraphiteBtn, FinishPorcelainBtn, FinishMidnightBtn })
            SetPillState(finishBtn, string.Equals(_config.ActiveTheme.ToString(), finishBtn.Tag as string, StringComparison.OrdinalIgnoreCase), activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(HeightCompactBtn, _config.BarHeight <= 51, activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(HeightSpaciousBtn, _config.BarHeight > 51, activeFill, activeBorder, idleFill, idleBorder);
        foreach (var choice in new[] { SpinBtn, PulseBtn, OffBtn })
            SetPillState(choice, _config.LaunchMotion == (string)choice.Tag, activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(ThemeObsidianBtn, _config.ActiveTheme == ThemePreset.FrostedObsidian, activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(ThemeStudioBtn, _config.ActiveTheme == ThemePreset.StudioMissionControl, activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(ThemeAdaptiveBtn, _config.ActiveTheme == ThemePreset.AdaptiveGlass, activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(EdgeBottomBtn, _config.DockEdge == DockEdge.Bottom, activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(EdgeTopBtn, _config.DockEdge == DockEdge.Top, activeFill, activeBorder, idleFill, idleBorder);

        WidgetDrawerCheck.IsChecked = _config.IsWidgetEnabled("drawer");
        WidgetAppsCheck.IsChecked = _config.IsWidgetEnabled("apps");
        WidgetCenterCheck.IsChecked = _config.IsWidgetEnabled("center");
        WidgetSystemCheck.IsChecked = _config.IsWidgetEnabled("system");
        WidgetAiCheck.IsChecked = _config.IsWidgetEnabled("ai");
        AiMonitorOptionsCard.Visibility = _config.IsWidgetEnabled("ai") ? Visibility.Visible : Visibility.Collapsed;
        WidgetNetworkCheck.IsChecked = _config.IsWidgetEnabled("network");
        WidgetWeatherCheck.IsChecked = _config.IsWidgetEnabled("weather");
        WidgetDevicesCheck.IsChecked = _config.IsWidgetEnabled("devices");
        WidgetClockCheck.IsChecked = _config.IsWidgetEnabled("clock");

        _syncingUtility = true;
        string selectedUtility = string.Equals(_config.CenterUtility, "Clipboard", StringComparison.OrdinalIgnoreCase)
            ? "KinDesk"
            : _config.CenterUtility;
        foreach (ComboBoxItem item in CenterUtilityCombo.Items)
        {
            if (string.Equals(item.Tag as string, selectedUtility, StringComparison.OrdinalIgnoreCase))
            {
                CenterUtilityCombo.SelectedItem = item;
                break;
            }
        }
        if (CenterUtilityCombo.SelectedItem is null && CenterUtilityCombo.Items.Count > 0)
            CenterUtilityCombo.SelectedIndex = 0;
        CustomUtilityInput.Text = _config.CenterUtilityCustomCommand;
        CustomUtilityHint.Visibility = string.IsNullOrEmpty(CustomUtilityInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        CustomUtilityRow.Visibility = string.Equals(_config.CenterUtility, "Custom", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;
        UserNameInput.Text = _config.UserDisplayName;
        UserNameHint.Visibility = string.IsNullOrEmpty(UserNameInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        _syncingUtility = false;

        SetPillState(PreviewBtn, _config.SafePreviewMode, activeFill, activeBorder, idleFill, idleBorder);
        SetPillState(ReplaceBtn, !_config.SafePreviewMode, activeFill, activeBorder, idleFill, idleBorder);
        AutoReplaceStartupCheck.IsChecked = _config.ShouldReplaceTaskbarOnStartup(Services.UserInstall.IsWindowsInstall);
        FullscreenHideCheck.IsChecked = _config.FullscreenAutoHide;
        ModeBadgeText.Text = _config.SafePreviewMode ? "SAFE PREVIEW" : "REPLACEMENT";
    }

    private static void SetPillState(Button btn, bool active, Brush activeFill, Brush activeBorder, Brush idleFill, Brush idleBorder)
    {
        btn.Background = active ? activeFill : idleFill;
        btn.BorderBrush = active ? activeBorder : idleBorder;
    }

    private void OnEmphasis(object sender, RoutedEventArgs e)
    {
        _config.EmphasizeCenter = Emphasis.IsChecked == true;
        _layoutChanged();
    }

    private void OnSignature(object sender, RoutedEventArgs e)  => SetLayout(true);
    private void OnUnified(object sender, RoutedEventArgs e) => SetLayout(_config.SignatureLayout, unified: Unified.IsChecked == true);
    private void OnFloating(object sender, RoutedEventArgs e) => SetLayout(false);
    private void OnFreeform(object sender, RoutedEventArgs e) => SetLayout(false, freeform: true);

    private void SetLayout(bool signature, bool freeform = false, bool? unified = null)
    {
        _switchingLayout = true;
        try
        {
            _config.FolioLayout = false;
            if (unified.HasValue) _config.FloatingLayout = !unified.Value;
            _config.FreeformLayout = freeform;
            _config.SignatureLayout = signature;
            if (signature) _config.GetOrCreateLayoutState(_config.ActiveProfile, "center", 2).IsLinked = true;
            _layoutChanged();
            SyncUi();
        }
        finally
        {
            Dispatcher.InvokeAsync(() =>
            {
                _switchingLayout = false;
                if (IsVisible) Activate();
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
    }

    private void OnLockLayout(object sender, RoutedEventArgs e)
    {
        _config.LayoutLocked = LockLayout.IsChecked == true;
        _layoutChanged();
    }

    private void OnGapChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _syncingGap || (int)e.NewValue == _config.IslandSpacing) return;
        _config.IslandSpacing = (int)e.NewValue;
        _layoutChanged();
    }

    private void OnThemePremiumClick(object sender, RoutedEventArgs e) => SaveGlass(sender, e);
    private void OnFinishClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<ThemePreset>(tag, ignoreCase: true, out var preset))
        {
            if (preset is ThemePreset.FolioPorcelain or ThemePreset.FolioSmokedGlass)
            {
                _config.FolioLayout = true;
                _config.FreeformLayout = false;
            }
            _config.GlassAccent = ThemeManager.DefaultAccentHex(preset);
            _setTheme(preset);
            SyncUi();
        }
    }
    private void OnBarCompact(object sender, RoutedEventArgs e) { _config.BarHeight = 50; _layoutChanged(); SyncUi(); }
    private void OnBarSpacious(object sender, RoutedEventArgs e) { _config.BarHeight = 54; _layoutChanged(); SyncUi(); }

    private void OnExportTheme(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export KinBar Theme JSON",
            Filter = "KinBar Theme (*.json)|*.json",
            FileName = "kinbar-theme.json"
        };
        _switchingLayout = true;
        try
        {
            if (dlg.ShowDialog() == true)
            {
                _config.ApplyGlassOptions(_themeManager);
                System.IO.File.WriteAllText(dlg.FileName, _themeManager.ExportThemeJson(_config.ActiveTheme));
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not export theme.\n\n{ex.Message}", "KinBar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _switchingLayout = false;
        }
    }

    private void OnImportTheme(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import KinBar Theme JSON",
            Filter = "KinBar Theme (*.json)|*.json"
        };
        _switchingLayout = true;
        try
        {
            if (dlg.ShowDialog() == true &&
                ThemeManager.TryParseThemeJson(System.IO.File.ReadAllText(dlg.FileName), out var dto) &&
                dto is not null)
            {
                _config.GlassOpacity = Math.Clamp(dto.GlassOpacity, 0, 100);
                _config.GlassAccent = dto.GlassAccent;
                _config.WallpaperEdges = dto.WallpaperEdges;
                _config.ReactiveLight = dto.ReactiveLight;
                _config.CircadianGlass = dto.CircadianGlass;
                _setTheme(dto.BasePreset);
                SyncUi();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not import theme.\n\n{ex.Message}", "KinBar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _switchingLayout = false;
        }
    }
    private void SaveGlass(object sender, RoutedEventArgs e)
    {
        _setTheme(ThemeManager.IsLivingGlass(_config.ActiveTheme) ? _config.ActiveTheme : ThemePreset.PremiumGlass);
        SyncUi();
    }

    private void OnAccent(object sender, RoutedEventArgs e)
    {
        _config.GlassAccent = (string)((Button)sender).Tag;
        SaveGlass(sender, e);
    }

    private void OnDisplayPreferenceChanged(object sender, RoutedEventArgs e) =>
        _setTheme(_config.ActiveTheme);

    private void OnMotion(object sender, RoutedEventArgs e)
    {
        _config.LaunchMotion = (string)((Button)sender).Tag;
        _setTheme(_config.ActiveTheme);
        SyncUi();
    }

    private void OnThemeObsidianClick(object sender, RoutedEventArgs e) { _setTheme(ThemePreset.FrostedObsidian); SyncUi(); }
    private void OnThemeStudioClick(object sender, RoutedEventArgs e) { _setTheme(ThemePreset.StudioMissionControl); SyncUi(); }
    private void OnThemeAdaptiveClick(object sender, RoutedEventArgs e) { _setTheme(ThemePreset.AdaptiveGlass); SyncUi(); }
    private void OnEdgeBottomClick(object sender, RoutedEventArgs e) { _setEdge(DockEdge.Bottom); SyncUi(); }
    private void OnEdgeTopClick(object sender, RoutedEventArgs e) { _setEdge(DockEdge.Top); SyncUi(); }

    private readonly Action _metricsChanged;

    public Action? OpenMonitor { get; set; }
    private void OnOpenMonitor(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenMonitor?.Invoke();
    }

    private void OnMetricChanged(object sender, RoutedEventArgs e) => _metricsChanged();

    private void OnCenterUtilityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _syncingUtility || CenterUtilityCombo.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        _config.CenterUtility = id;
        CustomUtilityRow.Visibility = string.Equals(id, "Custom", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;
        _metricsChanged();
    }

    private void OnCustomUtilityTextChanged(object sender, TextChangedEventArgs e) =>
        CustomUtilityHint.Visibility = string.IsNullOrEmpty(CustomUtilityInput.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void OnCustomUtilityChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _syncingUtility) return;
        string value = CustomUtilityInput.Text?.Trim() ?? string.Empty;
        if (string.Equals(value, _config.CenterUtilityCustomCommand, StringComparison.Ordinal)) return;
        _config.CenterUtilityCustomCommand = value;
        _metricsChanged();
    }

    private void OnCustomUtilityKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _config.CenterUtilityCustomCommand = CustomUtilityInput.Text?.Trim() ?? string.Empty;
        _metricsChanged();
    }

    private void OnUserNameTextChanged(object sender, TextChangedEventArgs e) =>
        UserNameHint.Visibility = string.IsNullOrEmpty(UserNameInput.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void OnUserNameChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _syncingUtility) return;
        string value = UserNameInput.Text?.Trim() ?? string.Empty;
        if (string.Equals(value, _config.UserDisplayName, StringComparison.Ordinal)) return;
        _config.UserDisplayName = value;
        _metricsChanged();
    }

    private void OnUserNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _config.UserDisplayName = UserNameInput.Text?.Trim() ?? string.Empty;
        _metricsChanged();
    }

    private void OnBrowseCustomUtility(object sender, RoutedEventArgs e)
    {
        _switchingLayout = true;
        try
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose App or File for Main Center Utility",
                Filter = "Applications & Shortcuts (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                CustomUtilityInput.Text = dlg.FileName;
                _config.CenterUtilityCustomCommand = dlg.FileName;
                _metricsChanged();
            }
        }
        finally
        {
            Dispatcher.InvokeAsync(() =>
            {
                _switchingLayout = false;
                if (IsVisible) Activate();
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
    }

    private void OnWidgetToggleClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: string id } cb)
        {
            _setWidgetEnabled(id, cb.IsChecked == true);
            SyncUi();
        }
    }

    public void RefreshMode() => SyncUi();
    private void OnPreview(object sender, RoutedEventArgs e) => _setSafePreview(true);
    private void OnReplace(object sender, RoutedEventArgs e)
    {
        _setSafePreview(false);
        SyncUi();
    }
    private void OnAutoReplaceStartupChanged(object sender, RoutedEventArgs e)
    {
        _config.ReplaceTaskbarOnStartup = AutoReplaceStartupCheck.IsChecked == true;
        _metricsChanged();
    }
    private void OnFullscreenHideChanged(object sender, RoutedEventArgs e) { _setFullscreenHide(FullscreenHideCheck.IsChecked == true); SyncUi(); }
    private void OnRelinkAllClick(object sender, RoutedEventArgs e) { _relinkAll(); Hide(); }
    private void OnResetLayoutClick(object sender, RoutedEventArgs e) { _resetLayout(); Hide(); }
    private void OnExitClick(object sender, RoutedEventArgs e) => _exitApp();

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Hide();
    }

    private void DragSettings(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void CloseSettings(object sender, RoutedEventArgs e) => Hide();

    private void OnTrayAction(object sender, RoutedEventArgs e)
    {
        _config.TrayAction = (string)((Button)sender).Tag;
        _layoutChanged();
        SyncUi();
    }

    private void OnPreference(object sender, RoutedEventArgs e)
    {
        if (sender == FolioGrouping)
        {
            _config.FolioLayout = FolioGrouping.IsChecked == true;
            if (_config.FolioLayout == true) _config.FreeformLayout = false;
        }
        if (sender is CheckBox { Content: "Show seconds" }) _setTheme(_config.ActiveTheme);
        if (Application.Current is App app) app.RefreshTrayStyle(_config.TrayColour);
        _metricsChanged();
        SyncUi();
    }

    private void RefreshPins()
    {
        PinsPanel.Children.Clear();
        PinsPanel.Children.Add(new TextBlock { Text = "Pin apps from the drawer or a running app’s context menu.", Margin = new Thickness(6,8,6,16) });
        foreach (var pin in _config.PinnedApps)
        {
            var row = new DockPanel { Margin = new Thickness(6) };
            void ActionButton(string text, int offset)
            {
                var b = new Button { Content = text, Style = (Style)FindResource("KinPillButtonStyle"), Margin = new Thickness(3) };
                b.Click += (_, _) =>
                {
                    int index = _config.PinnedApps.IndexOf(pin);
                    if (index < 0) return;
                    _config.PinnedApps.RemoveAt(index);
                    if (offset != 0) _config.PinnedApps.Insert(Math.Clamp(index + offset, 0, _config.PinnedApps.Count), pin);
                    _metricsChanged();
                    RefreshPins();
                };
                DockPanel.SetDock(b, Dock.Right);
                row.Children.Add(b);
            }
            ActionButton("Unpin", 0);
            ActionButton("Later", 1);
            ActionButton("Earlier", -1);
            row.Children.Add(new TextBlock { Text = pin.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            PinsPanel.Children.Add(row);
        }
    }
}
