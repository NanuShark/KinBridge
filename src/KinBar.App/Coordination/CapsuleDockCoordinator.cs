using System.Windows;
using System.Windows.Threading;
using CoreKin.UI.Tokens;
using KinBar.App.Capsules;
using KinBar.App.HoverCards;
using KinBar.App.Windows;
using KinBar.App.Services;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;
using KinBar.Core.Widgets;
using KinBridge;

namespace KinBar.App.Coordination;

/// <summary>
/// Orchestrates the seamless zero-gap LinkedDockWindow + unlinked floating CapsuleWindows,
/// Magnetic Link/Unlink drag physics, Snap-Glow insertion preview, App Drawer,
/// universal hover popovers, widget toggles, fullscreen auto-hide, and Corin Constellation pulse.
/// </summary>
public sealed class CapsuleDockCoordinator : IDisposable
{
    private const int SafePreviewMarginPx = 6;
    private const int BarHeightPx = 50;
    private const int UnlinkVerticalThresholdPx = 36;
    private const int SnapBackVerticalThresholdPx = 68;
    private const int SnapBackHorizontalPadPx = 140;

    private readonly KinBarConfig _config;
    private readonly LayoutPersistenceService _persistence;
    private readonly ThemeManager _themeManager;
    private readonly WidgetPackRegistry _registry;
    private readonly IconCacheService _iconCache;
    private readonly StartMenuIndexService _startMenu;
    private readonly WindowTrackerService _windowTracker;
    private readonly FullscreenGuardService _fullscreenGuard;
    private readonly AppBarService _appBarService;
    private TaskbarGuardian? _guardian;
    private readonly SmtcMediaService _mediaService;
    private readonly CenterState _center;
    private readonly WeatherService _weather;
    private readonly ClipboardHistoryService _clipboard;
    private readonly QuickNotesService _notes = new();
    private readonly SystemStatusService _systemStatus;
    private readonly HardwareDetailsService _hardwareDetails;
    private readonly CorinBridgeService _corinBridge;
    private readonly KinBridgeNode? _kinBridge;
    private readonly TrayHostService? _trayHost;
    private readonly SystemVolumeService.VolumeMonitor _volumeMonitor = new();
    private readonly CalendarReminderService _reminders = new();
    private readonly VolumeOsdOverlayWindow _volumeOsd = new();
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;
    private readonly HoverFlyoutController _hoverController;
    private readonly Action<string> _log;
    private readonly Action _exitRequested;

    private readonly LinkedDockWindow _linkedDock = new();
    private readonly Dictionary<string, CapsuleWindow> _floatingWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly SnapGlowWindow _snapGlow = new();
    private readonly TetherOverlayWindow _tether = new();
    private readonly DispatcherTimer _circadianTimer = new() { Interval = TimeSpan.FromMinutes(15) };

    private AiDashboard? _aiDashboard;
    private ClockWidgetView? _clockView;
    private CenterHubWidgetView? _centerView;
    private AppDrawerWindow? _appDrawer;
    private HomeOverviewWindow? _homeOverview;
    private SettingsFlyoutWindow? _settingsFlyout;

    // Active drag state
    private string? _draggingId;
    private bool _draggingFromLinked;
    private NativeMethods.POINT _dragStartCursor;
    private NativeMethods.RECT _dragStartRect;
    private int _dragOffsetX;
    private int _dragOffsetY;
    private CapsuleWindow? _activeFloatingDrag;
    private bool _isSnapPreviewVisible;
    private int _pendingSnapOrder = -1;
    private bool _pendingHideEmptyLinkedDock;
    private bool _hasLinkedWidgets;
    private bool _positionQueued;
    private bool _currentFloating;
    private bool _currentLocked;
    private bool _reportedSignature;
    private bool _currentSignature;
    private bool _currentEmphasis;
    private bool _currentFreeform;
    private bool Folio => !_config.FreeformLayout &&
        (_config.FolioLayout ?? _config.ActiveTheme is ThemePreset.FolioPorcelain or ThemePreset.FolioSmokedGlass);
    private bool UsesIslands => !Folio && _config.UsesIslands;
    private bool Signature => !Folio && !_config.FreeformLayout && _config.SignatureLayout;
    private bool _currentFolio;
    private bool Featured(CapsuleWindow win) => UsesIslands && _config.EmphasizeCenter && win.CapsuleId == "center";

    private void StyleIsland(CapsuleWindow win)
    {
        bool featured = Featured(win);
        bool pinned = Signature && win.CapsuleId == "center";
        win.SetLocked(_config.LayoutLocked || pinned);
        win.SetFeatured(featured, pinned);
        int height = Math.Clamp(_config.BarHeight, 48, 60) + (featured ? 8 : 0);
        win.Height = win.MinHeight = win.MaxHeight = height;
    }
    private readonly DispatcherTimer _layoutSave = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _disposed;

    public CapsuleDockCoordinator(
        KinBarConfig config,
        LayoutPersistenceService persistence,
        ThemeManager themeManager,
        WidgetPackRegistry registry,
        IconCacheService iconCache,
        StartMenuIndexService startMenu,
        WindowTrackerService windowTracker,
        FullscreenGuardService fullscreenGuard,
        AppBarService appBarService,
        SmtcMediaService mediaService,
        ClipboardHistoryService clipboard,
        SystemStatusService systemStatus,
        HardwareDetailsService hardwareDetails,
        CorinBridgeService corinBridge,
        Action<string> log,
        Action exitRequested,
        TrayHostService? trayHost = null,
        KinBridgeNode? kinBridge = null)
    {
        _config = config;
        _trayHost = trayHost;
        _kinBridge = kinBridge;
        _center = new CenterState(config);
        _weather = new WeatherService(config, () => persistence.Save(config));
        _persistence = persistence;
        _themeManager = themeManager;
        _themeManager.CardTabs = kinBridge?.LoadSharedTheme()?.CardTabs ?? false;
        _registry = registry;
        _iconCache = iconCache;
        _startMenu = startMenu;
        _windowTracker = windowTracker;
        _fullscreenGuard = fullscreenGuard;
        _appBarService = appBarService;
        _mediaService = mediaService;
        _clipboard = clipboard;
        _clipboard.SetRetention(config.ClipboardRetentionMinutes);
        _systemStatus = systemStatus;
        _hardwareDetails = hardwareDetails;
        _corinBridge = corinBridge;
        _log = log;
        _exitRequested = exitRequested;

        _hoverController = new HoverFlyoutController(Application.Current.Dispatcher, () => _config.DockEdge, () => _config.PanelTilt, () => _config.HoverPreviews, _log);

        _circadianTimer.Tick += (_, _) =>
        {
            if (_config.CircadianGlass && ThemeManager.IsLivingGlass(_config.ActiveTheme))
            {
                _themeManager.ApplyTheme(_config.ActiveTheme);
            }
        };

        _linkedDock.SizeChanged += (_, _) =>
        {
            if (_draggingId is null) PositionLinkedDock();
        };
        _linkedDock.SlotDragStarted += OnLinkedSlotDragStarted;
        _linkedDock.SlotDragMoved += OnLinkedSlotDragMoved;
        _linkedDock.SlotDragEnded += OnLinkedSlotDragEnded;
        _linkedDock.RelinkAllRequested += RelinkAllWidgets;
        _linkedDock.OpenSettingsRequested += OpenSettings;
        _linkedDock.SystemThemeOrWallpaperChanged += () => _themeManager.RefreshAdaptiveTheme();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _layoutSave.Tick += (_, _) =>
        {
            _layoutSave.Stop();
            _persistence.Save(_config);
        };
        _linkedDock.DisplayTopologyChanged += RefreshDesktop;
        _linkedDock.ExplorerRestarted += () =>
        {
            if (_disposed) return;
            _pinStamp = null;
            _windowTracker.RefreshNow();
            RefreshDesktop();
            _log("Explorer restarted. Refreshed dock and window tracking.");
        };

        _fullscreenGuard.FullscreenStateChanged += OnFullscreenStateChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _windowTracker.MaximizedStateChanged += OnMaximizedStateChanged;
        _corinBridge.StatusChanged += OnCorinStatusChanged;
    }

    private void OnFullscreenStateChanged(object? sender, FullscreenStateChangedEventArgs e) => UpdateFullscreenVisibility();
    private void OnMaximizedStateChanged(object? sender, bool hasMax) => InvokeOnUi(() => ApplyDynamicGlassState(hasMax));

    private void InvokeOnUi(Action action)
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        _dispatcher.InvokeAsync(() =>
        {
            if (!_disposed) action();
        });
    }

    private void OnVolumeMonitorChanged(VolumeSnapshot snap)
    {
        // Hotkey/slider calls already tagged with KinBarVolumeEventContext update UI directly without spawning native OSD.
        if (snap.IsFromKinBar) return;
        if (_config.ShowVolumeHud && _config.HideWindowsVolumeOsd)
            NativeVolumeOsdSuppressor.ScheduleHide();
        InvokeOnUi(() => ShowVolumeFeedback(snap));
    }

    private void ShowVolumeFeedback(VolumeSnapshot snap)
    {
        if (_disposed || !_config.ShowVolumeHud) return;
        bool centerVisible = _centerView is not null &&
            (_floatingWindows.TryGetValue(WidgetPackRegistry.CapsuleCenter, out var cw) ? cw.IsVisible : _linkedDock.IsVisible);
        if (centerVisible)
        {
            _centerView!.ShowVolumeTakeover(snap);
            return;
        }
        if (_config.ShowFullscreenVolumeHud)
        {
            IntPtr mon = _fullscreenGuard.FullscreenMonitorHandle;
            if (mon == IntPtr.Zero)
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg != IntPtr.Zero)
                    mon = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
            }
            _volumeOsd.ShowVolume(snap, mon);
        }
    }

    public void SyncVolumeSuppressor()
    {
        if (_disposed) return;
        if (_config.ShowVolumeHud && _config.HideWindowsVolumeOsd)
        {
            NativeVolumeOsdSuppressor.Start(snap => InvokeOnUi(() => ShowVolumeFeedback(snap)));
        }
        else
        {
            NativeVolumeOsdSuppressor.Stop();
        }
    }

    public void Initialize()
    {
        KinSharedThemeState? savedTheme = null;
        if (_kinBridge != null)
        {
            _kinBridge.MessageReceived += OnManagerMessage;
            savedTheme = _kinBridge.LoadSharedTheme();
            if (savedTheme is { UpdatedByApp: "kinstudio" })
                ApplyStudioTheme(savedTheme);
            _powerMode = _kinBridge.LoadPowerMode();
        }
        ApplyPowerAndMemoryProfile();
        // Keep a message target for Explorer, display and wallpaper changes even with no unified rail.
        new System.Windows.Interop.WindowInteropHelper(_linkedDock).EnsureHandle();
        _appBarService.Configure(_config.SafePreviewMode, _config.DockEdge, BarHeightPx + SafePreviewMarginPx);
        RebuildWidgets();
        PositionAllWindows();

        _center.Changed += SyncAiVisibility;
        _systemStatus.TelemetryUpdated += OnFolioTelemetry;
        _weather.WeatherUpdated += OnFolioWeather;
        _center.Start();
        if (_config.IsWidgetEnabled(WidgetPackRegistry.CapsuleWeather))
            _weather.Start();
        _volumeMonitor.VolumeChanged += OnVolumeMonitorChanged;
        _volumeMonitor.Start();
        SyncVolumeSuppressor();
        SyncCircadianTimer();
        ApplyBarHeight();
        ApplyDynamicGlassState(_windowTracker.HasMaximizedWindow);
        _pinTimer.Tick += CheckWindowsPins;
        CheckWindowsPins(null, EventArgs.Empty);
        if (savedTheme?.UpdatedByApp != "kinstudio") PublishSharedTheme();
        var activeIds = _registry.ResolveActiveWidgets(_config).Select(w => w.Id);
        _log($"Initialized {(UsesIslands ? "floating" : "unified")} bar ({string.Join(", ", activeIds)}) | SafePreviewMode={_config.SafePreviewMode} | Theme={_config.ActiveTheme} | Corin={_config.CorinIntegrationEnabled} | PinnedApps={_config.PinnedApps.Count}");
    }

    public void PlayStartupAnimation()
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        if (_linkedDock.IsVisible)
            _linkedDock.ShellBorder.Reveal(_linkedDock.WidgetRailPanel);
        else if (_floatingWindows.TryGetValue(WidgetPackRegistry.CapsuleCenter, out var center) && center.IsVisible)
            center.ShellBorder.Reveal(center.IslandContent);
    }

    public void SetTheme(ThemePreset preset)
    {
        if (_config.ActiveTheme != preset && preset is (ThemePreset.FolioPorcelain or ThemePreset.FolioSmokedGlass))
        {
            _config.FolioLayout = true;
            _config.StudioRadius = 26;
            _config.GlassOpacity = preset == ThemePreset.FolioPorcelain ? 94 : 84;
            _config.GlassAccent = ThemeManager.DefaultAccentHex(preset);
            _config.WallpaperEdges = _config.CircadianGlass = false;
            _config.ColorMatchMode = "custom";
        }
        _config.ActiveTheme = preset;
        _config.ApplyGlassOptions(_themeManager);
        ApplyDynamicGlassState(_windowTracker.HasMaximizedWindow, reapplyTheme: false);
        _themeManager.ApplyTheme(preset);
        SyncCircadianTimer();
        ApplyDynamicGlassState(_windowTracker.HasMaximizedWindow, reapplyTheme: false);
        _persistence.Save(_config);
        PublishSharedTheme();
        RefreshFolioLayout();
        PositionAllWindows();
        _log($"Theme switched to {preset}");
    }

    private KinPowerModeState? _powerMode;
    private bool _powerSaverActive;
    private bool _lowRamActive;
    private bool _gamingModeForced;

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (_disposed || e.Mode != Microsoft.Win32.PowerModes.StatusChange) return;
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed) ApplyPowerAndMemoryProfile();
        });
    }

    private void ApplyPowerAndMemoryProfile()
    {
        _powerSaverActive = SystemPowerProfile.IsBatterySaverActive(_powerMode);
        _lowRamActive = SystemPowerProfile.IsLowRamActive(_powerMode);
        _gamingModeForced = _powerMode?.GamingModeForced == true;

        if (Application.Current is not null)
            Application.Current.Resources["Kin.PowerSaver"] = _powerSaverActive || _lowRamActive;

        TimeSpan interval = (_powerSaverActive, _lowRamActive) switch
        {
            (true, true) => TimeSpan.FromSeconds(5),
            (true, false) or (false, true) => TimeSpan.FromSeconds(3),
            _ => TimeSpan.FromSeconds(1)
        };
        _systemStatus.SetInterval(interval);
        _clipboard.SetMaxEntries(_lowRamActive ? 8 : 15);
        SyncCircadianTimer();
        UpdateFullscreenVisibility();
    }

    private void OnManagerMessage(object? sender, KinBridgeMessage message)
    {
        if (message.FromApp != "kinstudio") return;
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            if (message.Topic == KinBridgeTopics.RequestExit) _exitRequested();
            else if (message.Topic == KinBridgeTopics.ThemeSync && _kinBridge?.LoadSharedTheme() is { UpdatedByApp: "kinstudio" } state)
            {
                ApplyStudioTheme(state);
                RefreshFolioLayout();
                PositionAllWindows();
                _settingsFlyout?.RefreshMode();
            }
            else if (message.Topic == KinBridgeTopics.PowerModeSync)
            {
                _powerMode = KinBridgeNode.DeserializePayload<KinPowerModeState>(message) ?? _kinBridge?.LoadPowerMode();
                ApplyPowerAndMemoryProfile();
            }
        });
    }

    private void ApplyStudioTheme(KinSharedThemeState theme)
    {
        if (!Enum.TryParse<ThemePreset>(theme.ActiveTheme, ignoreCase: true, out var preset))
            preset = ThemePreset.PremiumGlass;

        if (_config.ActiveTheme != preset && preset is (ThemePreset.FolioPorcelain or ThemePreset.FolioSmokedGlass))
            _config.FolioLayout = true;
        _config.ActiveTheme = preset;
        _config.GlassOpacity = Math.Clamp(theme.GlassOpacity, 4, 95);
        _config.GlassAccent = string.IsNullOrWhiteSpace(theme.GlassAccent) ? _config.GlassAccent : theme.GlassAccent;
        _config.WallpaperEdges = theme.WallpaperEdges;
        _config.ReactiveLight = theme.ReactiveLight;
        _config.CircadianGlass = theme.CircadianGlass;
        _config.ColorMatchMode = theme.ColorMatchMode?.ToLowerInvariant() switch
        {
            "windows" => "windows",
            "wallpaper" => "wallpaper",
            _ => "custom"
        };
        _themeManager.CardTabs = theme.CardTabs;
        _config.StudioRadius = theme.CornerRadius is int r ? Math.Clamp(r, 0, 30) : null;
        _config.ApplyGlassOptions(_themeManager);
        _themeManager.ApplyTheme(_config.ActiveTheme);
        SyncCircadianTimer();
        ApplyDynamicGlassState(_windowTracker.HasMaximizedWindow, reapplyTheme: false);
        _persistence.Save(_config);
    }

    private void PublishSharedTheme()
    {
        if (_kinBridge is null || _persistence.IsTemporary) return;
        var previous = _kinBridge.LoadSharedTheme();
        var state = new KinSharedThemeState(
            ActiveTheme: _config.ActiveTheme.ToString(),
            GlassOpacity: _config.GlassOpacity,
            GlassAccent: _config.GlassAccent,
            WallpaperEdges: _config.WallpaperEdges,
            ReactiveLight: _config.ReactiveLight,
            CircadianGlass: _config.CircadianGlass,
            UpdatedByApp: KinBridgeAppIds.KinBar,
            UpdatedUtc: DateTimeOffset.UtcNow,
            CornerRadius: _config.StudioRadius,
            ColorMatchMode: _config.ColorMatchMode,
            FenceRadius: previous?.FenceRadius, CardTabs: previous?.CardTabs ?? false);
        _ = _kinBridge.PublishSharedThemeAsync(state);
    }

    public void ToggleKinDeckFences()
    {
        if (_kinBridge != null && KinDeckAccess.Running(_kinBridge) != null)
        {
            _ = _kinBridge.SendAsync(KinBridgeAppIds.KinDeck, KinBridgeTopics.FencesToggle);
            return;
        }

        if (!KinDeckAccess.TryLaunch())
            _center.Notify("KinDeck", "Couldn't open KinDeck.");
    }

    private void SyncCircadianTimer()
    {
        bool shouldRun = _config.CircadianGlass && ThemeManager.IsLivingGlass(_config.ActiveTheme) &&
                         !_powerSaverActive && !_lowRamActive;
        if (shouldRun && !_circadianTimer.IsEnabled) _circadianTimer.Start();
        else if (!shouldRun && _circadianTimer.IsEnabled) _circadianTimer.Stop();
    }

    private void RefreshFolioLayout()
    {
        if (_currentFolio == Folio) return;
        _hoverController.HideNow();
        RebuildWidgets(refreshContent: true);
    }

    private void ApplyBarHeight()
    {
        int h = Folio ? (_config.CompactFolio ? 44 : 52) : Math.Clamp(_config.BarHeight, 48, 60);
        _linkedDock.Height = _linkedDock.MinHeight = _linkedDock.MaxHeight = h;
        foreach (CapsuleWindow fw in _floatingWindows.Values)
        {
            StyleIsland(fw);
        }
    }

    private uint _currentAcrylicTint = 0x06101B2Bu;

    private void ApplyDynamicGlassState(bool hasMaximized, bool reapplyTheme = true)
    {
        if (_disposed) return;
        bool dynamicOn = _config.DynamicGlass && ThemeManager.IsLivingGlass(_config.ActiveTheme);
        if (dynamicOn)
        {
            _themeManager.DynamicOpacityOffset = hasMaximized ? 10 : 0;
            _currentAcrylicTint = hasMaximized ? 0x0C101B2Bu : 0x02101B2Bu;
        }
        else
        {
            _themeManager.DynamicOpacityOffset = 0;
            _currentAcrylicTint = 0x04101B2Bu;
        }
        if (ThemeManager.IsLivingGlass(_config.ActiveTheme))
        {
            if (reapplyTheme)
            {
                _config.ApplyGlassOptions(_themeManager);
                _themeManager.ApplyTheme(_config.ActiveTheme);
            }
            _linkedDock.ShellBorder.UpdateTint(_linkedDock.Hwnd, _currentAcrylicTint);
            foreach (CapsuleWindow fw in _floatingWindows.Values)
            {
                fw.ShellBorder.UpdateTint(fw.Hwnd, _currentAcrylicTint);
            }
            _hoverController.UpdateAcrylicTint(_currentAcrylicTint);
            _appDrawer?.UpdateAcrylicTint(_currentAcrylicTint);
            _settingsFlyout?.UpdateAcrylicTint(_currentAcrylicTint);
        }
    }

    public void CycleTheme()
    {
        int index = ((int)_themeManager.CurrentPreset + 1) % ThemeManager.AllPresets.Count;
        ThemePreset next = ThemeManager.AllPresets[index];
        SetTheme(next);
    }

    public void SetDockEdge(DockEdge edge)
    {
        _hoverController.HideNow();
        _config.DockEdge = edge;
        RefreshDesktop();
        _persistence.Save(_config);
        PositionAllWindows();
    }

    public void SetWidgetEnabled(string widgetId, bool enabled)
    {
        _hoverController.HideNow();
        _config.SetWidgetEnabled(widgetId, enabled);
        if (widgetId == WidgetPackRegistry.CapsuleAi)
        {
            if (!enabled)
            {
                _aiDashboard?.ForceClose();
                _aiDashboard = null;
            }
            _center.Refresh();
        }
        if (!_config.IsWidgetEnabled(WidgetPackRegistry.CapsuleApps)) RestoreTaskbar();

        if (widgetId is WidgetPackRegistry.CapsuleSystem or WidgetPackRegistry.CapsuleNetwork)
            _systemStatus.SetPaused(!_config.IsWidgetEnabled("system") && !_config.IsWidgetEnabled("network"));
        if (string.Equals(widgetId, WidgetPackRegistry.CapsuleWeather, StringComparison.OrdinalIgnoreCase))
        {
            if (enabled) _weather.Start();
            else _weather.Pause();
        }

        RebuildWidgets();
        _persistence.Save(_config);
        PositionAllWindows();
        _log($"Widget '{widgetId}' enabled={enabled}");
    }

    private readonly DispatcherTimer _pinTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? _pinStamp;

    private async void CheckWindowsPins(object? sender, EventArgs e)
    {
        _pinTimer.Stop();
        try
        {
            var update = await Task.Run(() => WindowsTaskbarImportService.CheckForChanges(_pinStamp));
            if (_disposed || update.Pins == null) return;
            if (WindowsTaskbarImportService.ApplyWindowsPins(_config, update.Pins))
            {
                _hoverController.HideNow();
                _windowTracker.UpdatePinnedApps(_config.PinnedApps);
                _persistence.Save(_config);
                _log($"Detected {update.Pins.Count} Windows pins");
            }
            _pinStamp = update.Stamp;
        }
        catch (Exception ex)
        {
            _log($"Windows pin detection failed: {ex.Message}");
        }
        finally
        {
            if (!_disposed) _pinTimer.Start();
        }
    }

    public void RestoreTaskbar()
    {
        if (_guardian == null) return;
        var guardian = _guardian;
        _guardian = null;
        _config.SafePreviewMode = true;
        guardian.Dispose();
        _appBarService.Unregister();
        _log("Guardian released. Preview Mode restored.");
        if (_disposed) return;
        _clockView?.SetSafePreviewBadge(true);
        _settingsFlyout?.RefreshMode();
        PositionAllWindows();
    }

    internal void AttachEarlyGuardian(TaskbarGuardian guardian)
    {
        if (_disposed || _persistence.IsTemporary || _guardian != null)
        {
            guardian.Dispose();
            return;
        }
        _guardian = guardian;
        _guardian.Stopped += RestoreTaskbar;
        if (_guardian.HasStopped)
        {
            RestoreTaskbar();
            return;
        }
        _config.SafePreviewMode = false;
        _log("Replacement Mode active early (before first bar frame). Guardian is watching this session.");
    }

    public void ApplyStartupTaskbarMode(bool isWindowsInstall, bool isSmokeRun)
    {
        if (_disposed || _persistence.IsTemporary || isSmokeRun || _guardian != null) return;
        if (!_config.ShouldReplaceTaskbarOnStartup(isWindowsInstall)) return;

        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed && _guardian == null && _config.SafePreviewMode)
                SetSafePreviewMode(false, persistChoice: false, silent: true);
        }, DispatcherPriority.Loaded);
    }

    public void SetSafePreviewMode(bool safePreview) =>
        SetSafePreviewMode(safePreview, persistChoice: true, silent: false);

    public void SetSafePreviewMode(bool safePreview, bool persistChoice, bool silent)
    {
        if (persistChoice && !_persistence.IsTemporary)
        {
            _config.ReplaceTaskbarOnStartup = !safePreview;
            _persistence.Save(_config);
        }
        if (safePreview)
        {
            RestoreTaskbar();
            return;
        }
        if (_persistence.IsTemporary)
        {
            if (!silent)
                MessageBox.Show("Complete installation before replacing the Windows taskbar.", "KinBar temporary test");
            return;
        }
        if (_guardian != null || _disposed) return;
        try
        {
            if (!_config.IsWidgetEnabled(WidgetPackRegistry.CapsuleApps))
                throw new InvalidOperationException("Enable Taskbar Apps first.");
            _guardian = new TaskbarGuardian();
            _guardian.Stopped += RestoreTaskbar;
            _guardian.Start();
            _config.SafePreviewMode = false;
            _clockView?.SetSafePreviewBadge(false);
            RefreshDesktop();
            _log("Replacement Mode active. Guardian is watching this session.");
        }
        catch (Exception ex)
        {
            RestoreTaskbar();
            _log($"Replacement Mode unavailable: {ex.Message}");
            if (!silent)
                MessageBox.Show($"KinBar stayed in Preview Mode. {ex.Message}", "KinBar",
                    MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void RefreshDesktop()
    {
        if (_disposed) return;
        _appBarService.Unregister();
        _appBarService.Configure(_config.SafePreviewMode, _config.DockEdge, DockHeight() + SafePreviewMarginPx, _config.DockDisplay);
        PositionAllWindows();
    }

    private MonitorBounds DockMonitor => DwmGlassHelper.SelectDisplay(DwmGlassHelper.GetMonitors(), _config.DockDisplay);

    private int DockHeight()
    {
        int height = UsesIslands && _floatingWindows.Count > 0
            ? _floatingWindows.Values.Where(w => _config.GetOrCreateLayoutState(_config.ActiveProfile, w.CapsuleId, 99).IsLinked)
                .Select(w => w.GetPhysicalBounds().Height).DefaultIfEmpty(BarHeightPx).Max()
            : _linkedDock.GetPhysicalBounds().Height;
        return height > 0 ? height : BarHeightPx;
    }

    public void SetFullscreenAutoHide(bool enabled)
    {
        _config.FullscreenAutoHide = enabled;
        _fullscreenGuard.SetEnabled(enabled);
        _persistence.Save(_config);
    }

    public void SetCorinEnabled(bool enabled)
    {
        _hoverController.HideNow();
        _config.CorinIntegrationEnabled = enabled;
        _corinBridge.SetEnabled(enabled);
        RebuildWidgets();
        _persistence.Save(_config);
        PositionAllWindows();
        _log($"CorinIntegrationEnabled changed to {enabled}");
    }

    public void RelinkAllWidgets()
    {
        _hoverController.HideNow();
        foreach (ICapsuleDescriptor desc in _registry.ResolveActiveWidgets(_config))
        {
            var state = _config.GetOrCreateLayoutState(_config.ActiveProfile, desc.Id, desc.DefaultOrder);
            if (_config.FreeformLayout) state.FreeformX = state.FreeformY = null;
            else state.IsLinked = true;
        }

        RebuildWidgets();
        _persistence.Save(_config);
        PositionAllWindows();
        if (!UsesIslands) _linkedDock.PlaySnapConfirmShimmer();
        _log("Returned all widgets to the dock");
    }

    public void ResetLayout()
    {
        _config.FreeformLayout = false;
        _config.FolioLayout = null;
        _config.FloatingLayout = _config.SignatureLayout = _config.EmphasizeCenter = true;
        _config.IslandSpacing = 10;
        _config.LayoutLocked = false;
        _config.ProfileLayouts[_config.ActiveProfile] = [];
        RelinkAllWidgets();
    }

    public void OpenHomeOverview()
    {
        _hoverController.HideNow();
        _appDrawer?.Hide();
        _settingsFlyout?.Hide();
        _aiDashboard?.Hide();
        _homeOverview ??= new HomeOverviewWindow(
            _config,
            _startMenu,
            _iconCache,
            _windowTracker,
            _mediaService,
            _clipboard,
            _center,
            () => _persistence.Save(_config),
            _systemStatus,
            OpenSettings,
            OpenAiDashboard);
        _homeOverview.ShowOnMonitor(DockMonitor);
    }

    public void OpenAppDrawer(FrameworkElement? anchor = null)
    {
        _hoverController.HideNow();
        _aiDashboard?.Hide();
        _appDrawer ??= new AppDrawerWindow(
            _config,
            _startMenu,
            _iconCache,
            () => _persistence.Save(_config),
            PinEntryToBar,
            OpenSettings,
            _kinBridge,
            msg => _center.Notify("KinDeck", msg));
        _appDrawer.UpdateAcrylicTint(_currentAcrylicTint);

        if (_appDrawer.IsVisible)
        {
            _appDrawer.Hide();
            return;
        }

        NativeMethods.RECT rect = anchor is not null && PresentationSource.FromVisual(anchor) is not null
            ? GetElementScreenRect(anchor)
            : AnchorFor(WidgetPackRegistry.CapsuleDrawer);

        _appDrawer.ShowNear(rect, _config.DockEdge);
        var selected = GlassFrame.Select(anchor, true, _config.DockEdge);
        void Release(object sender, DependencyPropertyChangedEventArgs args)
        {
            if (_appDrawer.IsVisible) return;
            GlassFrame.Select(selected, false);
            _appDrawer.IsVisibleChanged -= Release;
        }
        _appDrawer.IsVisibleChanged += Release;
    }

    public void OpenSettings() => OpenSettingsOnTab(null);

    public void OpenSettingsOnTab(string? tab)
    {
        _hoverController.HideNow();
        _appDrawer?.Hide();
        _aiDashboard?.Hide();
        _settingsFlyout ??= new SettingsFlyoutWindow(
            _config,
            _themeManager,
            _corinBridge,
            SetTheme,
            SetDockEdge,
            display =>
            {
                _config.DockDisplay = display;
                _persistence.Save(_config);
                RefreshDesktop();
            },
            SetWidgetEnabled,
            () =>
            {
                _hoverController.HideNow();
                _persistence.Save(_config);
                _center.Refresh();
                RebuildWidgets(refreshContent: true);
                PositionAllWindows();
            },
            LayoutChanged,
            SetSafePreviewMode,
            SetFullscreenAutoHide,
            SetCorinEnabled,
            RelinkAllWidgets,
            ResetLayout,
            _exitRequested);

        _settingsFlyout.StartupOption.Visibility = _persistence.IsTemporary ? Visibility.Collapsed : Visibility.Visible;
        _settingsFlyout.OpenMonitor = OpenAiDashboard;
        _settingsFlyout.UpdateAcrylicTint(_currentAcrylicTint);
        _settingsFlyout.ShowNear(AnchorFor(WidgetPackRegistry.CapsuleClock), _config.DockEdge, tab);
    }

    private NativeMethods.RECT AnchorFor(string id)
    {
        if (_floatingWindows.TryGetValue(id, out var island) && island.IsVisible)
            return island.GetPhysicalBounds();
        if (_linkedDock.IsVisible) return _linkedDock.GetPhysicalBounds();
        return _floatingWindows.Values.FirstOrDefault(w => w.IsVisible)?.GetPhysicalBounds() ?? DockMonitor.WorkRect;
    }

    private void LayoutChanged()
    {
        _hoverController.HideNow();
        ApplyBarHeight();
        ApplyDynamicGlassState(_windowTracker.HasMaximizedWindow);
        if (_config.FreeformLayout && !_currentFreeform)
        {
            foreach (var (id, fw) in _floatingWindows)
            {
                if (!fw.IsVisible) continue;
                var state = _config.GetOrCreateLayoutState(_config.ActiveProfile, id, 99);
                if (state.FreeformX is not null && state.FreeformY is not null) continue;
                var r = fw.GetPhysicalBounds();
                if (r.Width > 40 && r.Height > 10)
                {
                    state.FreeformX = r.Left;
                    state.FreeformY = r.Top;
                }
            }
        }
        bool rebuild = Folio != _currentFolio || UsesIslands != _currentFloating || _config.LayoutLocked != _currentLocked ||
            _config.FreeformLayout != _currentFreeform || Signature != _currentSignature || _config.EmphasizeCenter != _currentEmphasis;
        if (rebuild) RebuildWidgets();
        else if (Folio) _linkedDock.FolioGap = Math.Clamp(_config.IslandSpacing, 4, 28);
        PositionAllWindows();
        _layoutSave.Stop();
        if (rebuild)
        {
            _persistence.Save(_config);
            _log($"Layout changed: Floating={_currentFloating}, Locked={_currentLocked}");
        }
        else _layoutSave.Start();
    }

    private bool _aiVisible;
    private long _lastLoad;
    private int _busySamples;

    private void OnFolioTelemetry(object? sender, SystemTelemetrySnapshot sample)
    {
        if (_disposed || !Folio || !_config.AutoResources) return;
        _linkedDock.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed || !Folio || !_config.AutoResources) return;
            bool busy = sample.CpuPercent >= 80 || sample.MemoryPercent >= 85 || sample.Performance.GpuPercent >= 80;
            _busySamples = busy ? Math.Min(2, _busySamples + 1) : 0;
            if (_busySamples >= 2) _lastLoad = Environment.TickCount64;
            UpdateFolioWidgets();
        });
    }

    private void OnFolioWeather(WeatherSnapshot? sample) =>
        _linkedDock.Dispatcher.InvokeAsync(UpdateFolioWidgets);

    private void UpdateFolioWidgets()
    {
        if (_disposed || !Folio) return;
        _linkedDock.ShowFolioWidget("system", !_config.AutoResources ||
            (_lastLoad != 0 && Environment.TickCount64 - _lastLoad < 15000));
        var weather = _weather.LatestSnapshot;
        _linkedDock.ShowFolioWidget("weather", !_config.AutoWeather ||
            weather is { RainChancePercent: >= 60 } or { WeatherCode: >= 51 });
    }

    private void SyncAiVisibility()
    {
        bool visible = _config.IsWidgetEnabled("ai") && _center.ActiveTools.Length > 0;
        if (_disposed || _draggingId != null || visible == _aiVisible) return;
        _log($"AI Monitor {(visible ? "active" : "idle")}: {string.Join(", ", _center.ActiveTools.Select(x => x.Name))}");
        _aiVisible = visible;
        RebuildWidgets();
        PositionAllWindows();
    }

    private void RebuildWidgets(bool refreshContent = false)
    {
        _reportedSignature = false;
        _currentSignature = Signature;
        _currentFreeform = _config.FreeformLayout;
        _linkedDock.PinCenter = Signature;
        _currentEmphasis = _config.EmphasizeCenter;
        _currentFloating = UsesIslands;
        _currentFolio = Folio;
        ApplyBarHeight();
        _currentLocked = _config.LayoutLocked;
        _linkedDock.LayoutLocked = _currentLocked;
        var active = _registry.ResolveActiveWidgets(_config)
            .Where(d => d.Id != WidgetPackRegistry.CapsuleAi || _aiVisible).ToList();
        var activeIds = new HashSet<string>(active.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);

        // Close any floating windows whose widget is now disabled
        foreach (string fid in _floatingWindows.Keys.ToList())
        {
            if (!activeIds.Contains(fid))
            {
                _floatingWindows[fid].DetachContent();
                _floatingWindows[fid].Close();
                _floatingWindows.Remove(fid);
            }
        }

        var linkedList = new List<(string Id, int Order, UIElement View)>();
        var unlinkedList = new List<ICapsuleDescriptor>();

        foreach (ICapsuleDescriptor desc in active)
        {
            CapsuleLayoutState state = _config.GetOrCreateLayoutState(_config.ActiveProfile, desc.Id, desc.DefaultOrder);

            if (Signature && desc.Id == "center") state.IsLinked = true;
            if (state.IsLinked && !UsesIslands)
            {
                if (_floatingWindows.Remove(desc.Id, out CapsuleWindow? floating))
                {
                    floating.DetachContent();
                    floating.Close();
                }

                var view = CreateWidgetView(desc.Id);
                if (view is CenterHubWidgetView hub) hub.SetFeatured(!Folio && _config.EmphasizeCenter);
                linkedList.Add((desc.Id, state.LinkedOrder, view));
            }
            else
            {
                unlinkedList.Add(desc);
            }
        }

        _clockView?.ConfigureClock(_config);
        _hasLinkedWidgets = linkedList.Count > 0;
        linkedList.Sort((a, b) => a.Order.CompareTo(b.Order));

        _linkedDock.FolioGap = Math.Clamp(_config.IslandSpacing, 4, 28);
        _linkedDock.SetLinkedWidgets(linkedList.Select(x => (x.Id, x.View)).ToList(), Folio);
        UpdateFolioWidgets();
        if (linkedList.Count > 0)
        {
            _pendingHideEmptyLinkedDock = false;
            if (!_linkedDock.IsVisible) _linkedDock.Show();
            _linkedDock.SetCorinEdgePulse(_corinBridge.CurrentStatus.ActivePulse);
            SchedulePositionLinkedDock();
        }
        else if (_linkedDock.IsMouseCaptured)
        {
            // Keep LinkedDockWindow alive while it owns active drag capture; hide cleanly on mouse-up.
            _pendingHideEmptyLinkedDock = true;
        }
        else if (_linkedDock.IsVisible)
        {
            _pendingHideEmptyLinkedDock = false;
            _linkedDock.Hide();
        }

        // Create/show floating windows for unlinked widgets
        foreach (var desc in unlinkedList)
        {
            if (_floatingWindows.TryGetValue(desc.Id, out var existing))
            {
                if (refreshContent) existing.ReplaceContent(CreateWidgetView(desc.Id));
                StyleIsland(existing);
            }
            else
            {
                var fw = new CapsuleWindow(desc.Id, desc.DisplayName, CreateWidgetView(desc.Id));
                StyleIsland(fw);
                fw.SizeChanged += (_, _) => QueueIslandLayout();
                fw.DragStarted += OnFloatingDragStarted;
                fw.DragMoved += OnFloatingDragMoved;
                fw.DragEnded += OnFloatingDragEnded;
                fw.SnapBackRequested += OnFloatingSnapBackRequested;
                fw.RelinkAllRequested += RelinkAllWidgets;
                fw.OpenSettingsRequested += OpenSettings;
                _floatingWindows[desc.Id] = fw;
                fw.Show();
                fw.SetCorinEdgePulse(_corinBridge.CurrentStatus.ActivePulse);
            }
        }

        UpdateFullscreenVisibility();
        QueueIslandLayout();
    }

    private UIElement CreateWidgetView(string id) => id switch
    {
        WidgetPackRegistry.CapsuleDrawer => new DrawerWidgetView(anchor => OpenAppDrawer(anchor), OpenHomeOverview),
        WidgetPackRegistry.CapsuleApps => new AppsCapsuleView(
            _config, _windowTracker, TogglePinApp, MovePin, () => _hoverController.HideNow(),
            (item, anchor) => _hoverController.RequestHoverOpen(
                $"app:{item.Key}",
                anchor,
                () => new AppPreviewCard(item, _windowTracker, () => _hoverController.HideNow())),
            () => _hoverController.RequestHoverClose()),
        WidgetPackRegistry.CapsuleCenter => _centerView = new CenterHubWidgetView(
            _center, _mediaService,
            _clipboard,
            anchor => _hoverController.RequestHoverOpen(
                "center",
                anchor,
                () => CenterDeckCard.CreateGlance(_center, _mediaService)),
            () => _hoverController.RequestHoverClose(),
            anchor =>
            {
                _hoverController.TogglePinned("center", anchor,
                    () => new CenterDeckCard(_mediaService, _clipboard, _center, () => _persistence.Save(_config),
                        _hoverController.DismissAnimated, _hoverController.KeepOpen, _notes, "Auto", _systemStatus, OpenSettings, OpenAiDashboard));
            },
            ToggleQuickControls,
            anchor => _hoverController.TogglePinned("notifications", anchor,
                () => new CenterDeckCard(_mediaService, _clipboard, _center, () => _persistence.Save(_config),
                    _hoverController.DismissAnimated, _hoverController.KeepOpen, _notes, "Alerts", _systemStatus, OpenSettings, OpenAiDashboard)),
            anchor =>
            {
                bool activeMedia = CenterDeckCard.OpeningActivity(_center, _mediaService.CurrentState) == "Media";
                string tab = activeMedia ? "Overview" : "Media";
                _hoverController.TogglePinned("media-shortcut", anchor,
                    () => new CenterDeckCard(_mediaService, _clipboard, _center, () => _persistence.Save(_config),
                        _hoverController.DismissAnimated, _hoverController.KeepOpen, _notes, tab, _systemStatus, OpenSettings, OpenAiDashboard));
            },
            () => _persistence.Save(_config),
            () => OpenSettingsOnTab("Widgets"),
            _hoverController.HideNow,
            OpenHomeOverview),
        WidgetPackRegistry.CapsuleAi => new AiMonitorView(_center,
            anchor => _hoverController.RequestHoverOpen("ai-hover", anchor, () => AiDashboard.Preview(_center, OpenAiDashboard)),
            () => _hoverController.RequestHoverClose(),
            () => { _hoverController.HideNow(); ToggleAiDashboard(); }),
        WidgetPackRegistry.CapsuleNetwork => new NetworkView(_systemStatus, _themeManager,
            anchor => _hoverController.RequestHoverOpen("network-hover", anchor, () => NetworkView.Card(_systemStatus, false)),
            () => _hoverController.RequestHoverClose(),
            anchor => _hoverController.TogglePinned("network-detail", anchor, () => NetworkView.Card(_systemStatus, true, _hoverController.HideNow))),
        WidgetPackRegistry.CapsuleWeather => new WeatherView(_weather, _config,
            anchor => _hoverController.RequestHoverOpen("weather-hover", anchor, () => WeatherView.Card(_weather, _config, interactive: false)),
            () => _hoverController.RequestHoverClose(),
            anchor => _hoverController.TogglePinned("weather-detail", anchor, () => WeatherView.Card(_weather, _config, interactive: true, _hoverController.DismissAnimated))),
        WidgetPackRegistry.CapsuleDevices => new DevicesView(
            anchor => _hoverController.RequestHoverOpen("devices-hover", anchor, () => DevicesView.Card()),
            () => _hoverController.RequestHoverClose(),
            anchor => _hoverController.TogglePinned("devices-detail", anchor, () => DevicesView.Card(_hoverController.DismissAnimated, openAudio: () => ToggleQuickControls(anchor)))),
        WidgetPackRegistry.CapsuleSystem => new SystemStatusCapsuleView(_config,
            _systemStatus,
            anchor => _hoverController.RequestHoverOpen(
                "system-hover:cpu",
                anchor,
                () => new ResourceGlanceCard(ResourceKind.Cpu, _hardwareDetails)),
            () => _hoverController.RequestHoverClose(),
            anchor => _hoverController.TogglePinned("system-detail:cpu", anchor,
                () => new HardwareMonitorCard(_hardwareDetails, _themeManager, _config, ResourceKind.Cpu, _hoverController.HideNow)),
            (kind, anchor) => _hoverController.RequestHoverOpen(
                $"system-hover:{kind}",
                anchor,
                () => new ResourceGlanceCard(kind, _hardwareDetails)),
            (kind, anchor) => _hoverController.TogglePinned(
                $"system-detail:{kind}",
                anchor,
                () => new HardwareMonitorCard(_hardwareDetails, _themeManager, _config, kind, _hoverController.HideNow))),
        WidgetPackRegistry.CapsuleClock => _clockView = new ClockWidgetView(
            _themeManager,
            _config.SafePreviewMode,
            anchor => _hoverController.RequestHoverOpen("clock-hover", anchor, () => new ClockDetailCard(reminders: _reminders)),
            () => _hoverController.RequestHoverClose(),
            OpenSettings,
            anchor => _hoverController.TogglePinned("clock-detail", anchor, () => new ClockDetailCard(_hoverController.DismissAnimated, _reminders, _hoverController.KeepOpen)),
            _hoverController.HideNow,
            toggleTrayOverflow: anchor => _hoverController.TogglePinned(
                "tray",
                anchor,
                () => new TrayOverflowCard(_iconCache, _trayHost, _hoverController.HideNow)),
            openSystemMenu: anchor => _hoverController.TogglePinned(
                "system-menu",
                anchor,
                () => new SystemPowerMenuCard(
                    OpenSettings,
                    CycleTheme,
                    RelinkAllWidgets,
                    RestartApplication,
                    _exitRequested,
                    _hoverController.HideNow,
                    openAiMonitor: _config.IsWidgetEnabled(WidgetPackRegistry.CapsuleAi) ? OpenAiDashboard : null))),
        WidgetPackRegistry.CapsuleCorin => new CorinCapsuleView(
            _corinBridge,
            anchor => _hoverController.RequestHoverOpen("corin", anchor, () => new CorinStatusCard(_corinBridge)),
            () => _hoverController.RequestHoverClose()),
        _ => new System.Windows.Controls.TextBlock { Text = id }
    };

    private void RestartApplication()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch { }
        _exitRequested();
    }

    private void OpenAiDashboard() => OpenAiDashboard(toggle: false);

    private void ToggleAiDashboard() => OpenAiDashboard(toggle: true);

    private void OpenAiDashboard(bool toggle)
    {
        _hoverController.HideNow();
        if (toggle && _aiDashboard is not null && (_aiDashboard.IsVisible || _aiDashboard.WasJustDeactivated))
        {
            _aiDashboard.Hide();
            return;
        }
        _appDrawer?.Hide();
        _settingsFlyout?.Hide();
        _center.Refresh();
        _center.RefreshQuotas(force: true);
        if (_aiDashboard == null)
        {
            _aiDashboard = new AiDashboard(_center, _startMenu, () => _persistence.Save(_config));
            _aiDashboard.Closed += (_, _) => _aiDashboard = null;
            _aiDashboard.ShowNear(AnchorFor(_aiVisible ? WidgetPackRegistry.CapsuleAi : WidgetPackRegistry.CapsuleCenter), _config.DockEdge);
            return;
        }
        if (_aiDashboard.WindowState == WindowState.Minimized) _aiDashboard.WindowState = WindowState.Normal;
        _aiDashboard.ShowNear(AnchorFor(_aiVisible ? WidgetPackRegistry.CapsuleAi : WidgetPackRegistry.CapsuleCenter), _config.DockEdge);
    }

    private void ToggleQuickControls(FrameworkElement anchor) =>
        _hoverController.TogglePinned(
            "quick",
            anchor,
            () => new QuickControlsCard(
                _config,
                _center,
                _themeManager,
                () =>
                {
                    _config.ApplyGlassOptions(_themeManager);
                    _themeManager.ApplyTheme(_config.ActiveTheme);
                    SyncCircadianTimer();
                    _persistence.Save(_config);
                    PublishSharedTheme();
                },
                OpenSettings,
                _hoverController.HideNow));

    private void PinEntryToBar(PinnedAppEntry entry)
    {
        bool exists = _config.PinnedApps.Any(p =>
            string.Equals(p.LaunchTarget, entry.LaunchTarget, StringComparison.OrdinalIgnoreCase));
        if (!exists)
        {
            _config.PinnedApps.Add(entry);
            _persistence.Save(_config);
            _windowTracker.UpdatePinnedApps(_config.PinnedApps);
        }
    }

    private void MovePin(string source, string target)
    {
        var pins = _config.PinnedApps;
        int from = pins.FindIndex(p => p.LaunchTarget == source);
        int to = pins.FindIndex(p => p.LaunchTarget == target);
        if (from < 0 || to < 0 || from == to) return;
        var pin = pins[from];
        pins.RemoveAt(from);
        pins.Insert(to, pin);
        _persistence.Save(_config);
        _windowTracker.UpdatePinnedApps(pins);
    }

    private void TogglePinApp(RunningAppItem item)
    {
        int idx = _config.PinnedApps.FindIndex(p =>
            string.Equals(p.LaunchTarget, item.LaunchTarget, StringComparison.OrdinalIgnoreCase));

        if (idx >= 0)
        {
            _config.PinnedApps.RemoveAt(idx);
        }
        else
        {
            _config.PinnedApps.Add(new PinnedAppEntry
            {
                DisplayName = item.Title,
                ExecutablePath = item.ExecutablePath,
                ShortcutPath = item.ShortcutPath,
                Arguments = item.Arguments
            });
        }

        _persistence.Save(_config);
        _windowTracker.UpdatePinnedApps(_config.PinnedApps);
    }

    private void QueueIslandLayout()
    {
        if (_disposed || _positionQueued || !UsesIslands) return;
        _positionQueued = true;
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _positionQueued = false;
            if (!_disposed && UsesIslands && _draggingId == null) PositionAllWindows();
        }, DispatcherPriority.Loaded);
    }

    private List<CapsuleWindow> RailIslands() => _floatingWindows.Values
        .Select(w => (Window: w, State: _config.GetOrCreateLayoutState(_config.ActiveProfile, w.CapsuleId, 99)))
        .Where(pair => _config.FreeformLayout || pair.State.IsLinked)
        .OrderBy(pair => pair.State.LinkedOrder)
        .Select(pair => pair.Window).ToList();

    private void ArrangeIslands()
    {
        var row = RailIslands();
        if (row.Count == 0) return;
        var monitor = DockMonitor;
        var bounds = Signature ? monitor.MonitorRect : monitor.WorkRect;
        var rects = row.Select(w => w.GetPhysicalBounds()).ToArray();
        var widths = rects.Select(r => r.Width).ToArray();
        int height = rects.Max(r => r.Height);
        int gap = (int)Math.Round(Math.Clamp(_config.IslandSpacing, 4, 28) * height / (double)BarHeightPx);
        bool top = _config.DockEdge == DockEdge.Top;
        int center = Signature ? row.FindIndex(w => w.CapsuleId == "center") : -1;
        var slots = IslandLayout.Signature(widths, center, bounds.Left + 6, bounds.Width - 12,
            GetDockRailY(monitor), height, gap, top);
        var monitors = _config.FreeformLayout ? DwmGlassHelper.GetMonitors() : null;
        for (int i = 0; i < row.Count; i++)
        {
            var current = rects[i];
            int y = slots[i].Y + (height - current.Height) / 2;
            int x = slots[i].X;
            if (row[i].IsDragging) continue;
            if (monitors != null)
            {
                var state = _config.GetOrCreateLayoutState(_config.ActiveProfile, row[i].CapsuleId, 99);
                if ((state.FreeformX is null || state.FreeformY is null) && current.Width > 40 && current.Height > 10)
                {
                    state.FreeformX = x;
                    state.FreeformY = y;
                }
                var point = LayoutPersistenceService.ClampToAvailableMonitors(
                    state.FreeformX ?? x, state.FreeformY ?? y, current.Width, current.Height, monitors);
                x = (int)Math.Round(point.X);
                y = (int)Math.Round(point.Y);
            }
            if (current.Left != x || current.Top != y) row[i].MovePhysical(x, y);
        }
        if (center >= 0 && !_reportedSignature && widths[center] > 100)
        {
            _reportedSignature = true;
            var placed = row[center].GetPhysicalBounds();
            _log($"Signature center={(placed.Left + placed.Right) / 2}, monitor midpoint={(bounds.Left + bounds.Right) / 2}, rows={slots.Select(slot => slot.Y).Distinct().Count()}, order={string.Join(",", row.Select(w => w.CapsuleId))}");
        }
    }

    private void PositionAllWindows()
    {
        if (_disposed) return;
        if (_config.FreeformLayout)
        {
            ArrangeIslands();
            return;
        }
        if (UsesIslands) ArrangeIslands();
        else PositionLinkedDock();

        var monitors = DwmGlassHelper.GetMonitors();
        foreach (var (id, fw) in _floatingWindows)
        {
            if (fw.IsDragging) continue;
            var state = _config.GetOrCreateLayoutState(_config.ActiveProfile, id, 99);
            if (state.IsLinked) continue;
            NativeMethods.RECT r = fw.GetPhysicalBounds();
            (double cx, double cy) = LayoutPersistenceService.ClampToAvailableMonitors(
                state.UnlinkedX, state.UnlinkedY, Math.Max(60, r.Width), Math.Max(BarHeightPx, r.Height), monitors);
            fw.MovePhysical((int)Math.Round(cx), (int)Math.Round(cy));
        }
    }

    private void SchedulePositionLinkedDock()
    {
        Application.Current.Dispatcher.BeginInvoke(PositionLinkedDock, DispatcherPriority.Loaded);
    }

    private void PositionLinkedDock()
    {
        if (_disposed || !_linkedDock.IsVisible || _pendingHideEmptyLinkedDock)
        {
            return;
        }

        MonitorBounds primary = DockMonitor;
        var bounds = _config.SafePreviewMode ? primary.WorkRect : primary.MonitorRect;
        _linkedDock.MaxWidth = Folio
            ? Math.Max(1, bounds.Width - 12) / System.Windows.Media.VisualTreeHelper.GetDpi(_linkedDock).DpiScaleX
            : double.PositiveInfinity;
        _linkedDock.UpdateLayout();
        NativeMethods.RECT rect = _linkedDock.GetPhysicalBounds();
        int widthPx = rect.Width > 40 ? rect.Width : 400;
        int minX = bounds.Left + 6;
        int maxX = Math.Max(minX, bounds.Right - widthPx - 6);
        int x = primary.WorkRect.Left + (primary.WorkRect.Width - widthPx) / 2;
        // Keep the launcher and status groups still as Prism expands to the left.
        if (Folio && _linkedDock.HasSlot("center"))
        {
            var prism = _linkedDock.GetSlotScreenBounds("center");
            x -= (prism.Width - (int)Math.Round(44 * System.Windows.Media.VisualTreeHelper.GetDpi(_linkedDock).DpiScaleX)) / 2;
        }
        if (Signature && _linkedDock.HasSlot("center"))
        {
            var slot = _linkedDock.GetSlotScreenBounds("center");
            var screen = primary.MonitorRect;
            x = IslandLayout.UnifiedSignatureLeft(screen.Left, screen.Width, slot.Left - rect.Left, slot.Width);
        }
        x = Math.Clamp(x, minX, maxX);
        int y = GetDockRailY(primary);
        _linkedDock.MovePhysical(x, y);
    }

    private int GetDockRailY(MonitorBounds primary)
    {
        var bounds = _config.SafePreviewMode ? primary.WorkRect : primary.MonitorRect;
        int inset = _config.SafePreviewMode ? SafePreviewMarginPx : 3;
        return _config.DockEdge == DockEdge.Top ? bounds.Top + inset : bounds.Bottom - DockHeight() - inset;
    }

    private void OnLinkedSlotDragStarted(string id, FrameworkElement slot, NativeMethods.POINT cursor)
    {
        _hoverController.HideNow();
        _draggingId = id;
        _draggingFromLinked = true;
        _dragStartCursor = cursor;
        _dragStartRect = _linkedDock.GetSlotScreenBounds(id);
        _dragOffsetX = Math.Clamp(cursor.X - _dragStartRect.Left, 12, Math.Max(12, _dragStartRect.Width - 12));
        _dragOffsetY = Math.Clamp(cursor.Y - _dragStartRect.Top, 12, BarHeightPx - 12);
        _isSnapPreviewVisible = false;
        _pendingSnapOrder = -1;
    }

    private void OnLinkedSlotDragMoved(string id, NativeMethods.POINT cursor)
    {
        if (_draggingId != id)
        {
            return;
        }

        MonitorBounds primary = DockMonitor;
        int railY = GetDockRailY(primary);

        // Already detached earlier in this drag — forward cursor movement to floating CapsuleWindow!
        if (!_draggingFromLinked && _activeFloatingDrag is not null)
        {
            int newX = cursor.X - _dragOffsetX;
            int newY = cursor.Y - _dragOffsetY;
            _activeFloatingDrag.MovePhysical(newX, newY);
            UpdateFloatingSnapPreview(_activeFloatingDrag, newX, newY, primary, railY);
            return;
        }

        int dx = Math.Abs(cursor.X - _dragStartCursor.X);
        int dy = Math.Abs(cursor.Y - _dragStartCursor.Y);

        // Once pulled off the unified bar, detach smoothly into a floating CapsuleWindow
        if (dy > UnlinkVerticalThresholdPx)
        {
            _tether.HideTether();
            _draggingFromLinked = false;
            var state = _config.GetOrCreateLayoutState(_config.ActiveProfile, id, 99);
            state.IsLinked = false;
            state.UnlinkedX = cursor.X - _dragOffsetX;
            state.UnlinkedY = cursor.Y - _dragOffsetY;

            RebuildWidgets();
            SchedulePositionLinkedDock();

            if (_floatingWindows.TryGetValue(id, out CapsuleWindow? fw))
            {
                fw.MovePhysical((int)Math.Round(state.UnlinkedX), (int)Math.Round(state.UnlinkedY));
                fw.PlayRimRipple(_themeManager.CurrentTokens.AccentColor);
                _activeFloatingDrag = fw;
            }
            _linkedDock.PlayRimRipple(_themeManager.CurrentTokens.AccentColor);
            _log($"Unlinked widget '{id}' from unified bar");
            return;
        }

        // Elastic light-tether hint as widget stretches vertically toward detach threshold
        if (dy > 8)
        {
            double tension = dy / (double)UnlinkVerticalThresholdPx;
            int anchorX = (_dragStartRect.Left + _dragStartRect.Right) / 2;
            int anchorY = _config.DockEdge == DockEdge.Bottom ? _dragStartRect.Top : _dragStartRect.Bottom;
            _tether.ShowTether(anchorX, anchorY, cursor.X, cursor.Y, tension, _themeManager.CurrentTokens.AccentColor);
        }
        else
        {
            _tether.HideTether();
        }

        // Only display reorder slot preview once the user drags horizontally > 10px
        if (dx > 10)
        {
            var (slotX, slotOrder) = ComputeInsertionSlot(id, cursor.X, primary);
            _pendingSnapOrder = slotOrder;
            _isSnapPreviewVisible = true;
            _snapGlow.ShowAtPhysical(slotX, railY, Math.Max(60, _dragStartRect.Width), BarHeightPx);
        }
        else if (_isSnapPreviewVisible)
        {
            _isSnapPreviewVisible = false;
            _pendingSnapOrder = -1;
            _snapGlow.HideGlow();
        }
    }

    private void OnLinkedSlotDragEnded(string id, NativeMethods.POINT cursor)
    {
        _snapGlow.HideGlow();
        _tether.HideTether();

        if (_draggingId == id)
        {
            if (_draggingFromLinked && _isSnapPreviewVisible && _pendingSnapOrder >= 0)
            {
                ReassignLinkedOrder(id, _pendingSnapOrder);
                RebuildWidgets();
                SchedulePositionLinkedDock();
                _linkedDock.PlaySnapConfirmShimmer();
                _persistence.Save(_config);
            }
            else if (!_draggingFromLinked && _activeFloatingDrag is not null)
            {
                var state = _config.GetOrCreateLayoutState(_config.ActiveProfile, id, 99);
                if (_isSnapPreviewVisible && _pendingSnapOrder >= 0)
                {
                    state.IsLinked = true;
                    ReassignLinkedOrder(id, _pendingSnapOrder);
                    RebuildWidgets();
                    SchedulePositionLinkedDock();
                    _linkedDock.PlaySnapConfirmShimmer();
                    _log($"Magnetically merged '{id}' back into unified bar");
                }
                else
                {
                    NativeMethods.RECT r = _activeFloatingDrag.GetPhysicalBounds();
                    var monitors = DwmGlassHelper.GetMonitors();
                    (double cx, double cy) = LayoutPersistenceService.ClampToAvailableMonitors(
                        r.Left, r.Top, Math.Max(60, r.Width), Math.Max(BarHeightPx, r.Height), monitors);
                    state.UnlinkedX = cx;
                    state.UnlinkedY = cy;
                    _activeFloatingDrag.MovePhysical((int)Math.Round(cx), (int)Math.Round(cy));
                }
                _persistence.Save(_config);
            }
        }

        if (_pendingHideEmptyLinkedDock)
        {
            _pendingHideEmptyLinkedDock = false;
            if (_linkedDock.IsVisible) _linkedDock.Hide();
        }

        _draggingId = null;
        _draggingFromLinked = false;
        _activeFloatingDrag = null;
        _isSnapPreviewVisible = false;
        _pendingSnapOrder = -1;
    }

    private void OnFloatingDragStarted(CapsuleWindow fw, NativeMethods.POINT cursor)
    {
        _hoverController.HideNow();
        _draggingId = fw.CapsuleId;
        _draggingFromLinked = false;
        _activeFloatingDrag = fw;
        _dragStartCursor = cursor;
        _dragStartRect = fw.GetPhysicalBounds();
        _isSnapPreviewVisible = false;
        _pendingSnapOrder = -1;
    }

    private void OnFloatingDragMoved(CapsuleWindow fw, NativeMethods.POINT cursor)
    {
        if (_activeFloatingDrag != fw) return;

        int newX = _dragStartRect.Left + (cursor.X - _dragStartCursor.X);
        int newY = _dragStartRect.Top + (cursor.Y - _dragStartCursor.Y);
        fw.MovePhysical(newX, newY);

        MonitorBounds primary = DockMonitor;
        int railY = GetDockRailY(primary);
        UpdateFloatingSnapPreview(fw, newX, newY, primary, railY);
    }

    private void UpdateFloatingSnapPreview(CapsuleWindow fw, int newX, int newY, MonitorBounds primary, int railY)
    {
        if (_config.FreeformLayout) return;
        NativeMethods.RECT rect = fw.GetPhysicalBounds();
        int winWidth = Math.Max(60, rect.Width);
        int centerX = newX + winWidth / 2;
        if (UsesIslands)
        {
            var rows = RailIslands().Where(w => w != fw).Select(w => w.GetPhysicalBounds().Top);
            railY = rows.Append(railY).MinBy(y => Math.Abs(newY - y));
        }

        bool nearRail = Math.Abs(newY - railY) <= SnapBackVerticalThresholdPx &&
                        centerX >= primary.WorkRect.Left - SnapBackHorizontalPadPx &&
                        centerX <= primary.WorkRect.Right + SnapBackHorizontalPadPx;

        if (nearRail)
        {
            if (UsesIslands) centerX = newX + _dragStartCursor.X - _dragStartRect.Left;
            (int slotX, int slotOrder) = ComputeInsertionSlot(fw.CapsuleId, centerX, primary, railY);
            _pendingSnapOrder = slotOrder;
            _isSnapPreviewVisible = true;
            int slotWidth = UsesIslands ? Math.Min(winWidth, 60) : winWidth;
            _snapGlow.ShowAtPhysical(slotX, railY, slotWidth, rect.Height);
            double proximity = 1.0 - Math.Clamp(Math.Abs(newY - railY) / (double)SnapBackVerticalThresholdPx, 0, 1);
            int targetY = _config.DockEdge == DockEdge.Bottom ? railY : railY + rect.Height;
            _tether.ShowTether(slotX + slotWidth / 2, targetY, centerX, newY + rect.Height / 2, proximity, _themeManager.CurrentTokens.AccentColor);
        }
        else if (_isSnapPreviewVisible)
        {
            _isSnapPreviewVisible = false;
            _pendingSnapOrder = -1;
            _snapGlow.HideGlow();
            _tether.HideTether();
        }
    }

    private void OnFloatingDragEnded(CapsuleWindow fw, NativeMethods.POINT cursor)
    {
        _snapGlow.HideGlow();
        _tether.HideTether();
        var state = _config.GetOrCreateLayoutState(_config.ActiveProfile, fw.CapsuleId, 99);

        if (_isSnapPreviewVisible && _pendingSnapOrder >= 0)
        {
            state.IsLinked = true;
            ReassignLinkedOrder(fw.CapsuleId, _pendingSnapOrder);
            if (!UsesIslands)
            {
                RebuildWidgets();
                PositionLinkedDock();
                _linkedDock.PlaySnapConfirmShimmer();
            }
            _log($"Magnetically merged '{fw.CapsuleId}' back into unified bar");
        }
        else
        {
            var finalRect = fw.GetPhysicalBounds();
            if (!_config.FreeformLayout && (finalRect.Left != _dragStartRect.Left || finalRect.Top != _dragStartRect.Top))
                state.IsLinked = false;
            var monitors = DwmGlassHelper.GetMonitors();
            (double cx, double cy) = LayoutPersistenceService.ClampToAvailableMonitors(
                finalRect.Left, finalRect.Top, Math.Max(60, finalRect.Width), Math.Max(BarHeightPx, finalRect.Height), monitors);
            if (_config.FreeformLayout)
                (state.FreeformX, state.FreeformY) = (cx, cy);
            else
                (state.UnlinkedX, state.UnlinkedY) = (cx, cy);
            fw.MovePhysical((int)Math.Round(cx), (int)Math.Round(cy));
        }

        _draggingId = null;
        _activeFloatingDrag = null;
        _isSnapPreviewVisible = false;
        _pendingSnapOrder = -1;
        PositionAllWindows();
        _persistence.Save(_config);
    }

    private void OnFloatingSnapBackRequested(CapsuleWindow fw)
    {
        var state = _config.GetOrCreateLayoutState(_config.ActiveProfile, fw.CapsuleId, 99);
        if (_config.FreeformLayout) state.FreeformX = state.FreeformY = null;
        else state.IsLinked = true;
        RebuildWidgets();
        PositionAllWindows();
        if (!UsesIslands) _linkedDock.PlaySnapConfirmShimmer();
        _persistence.Save(_config);
    }

    private (int SlotX, int SlotOrder) ComputeInsertionSlot(string movingId, int cursorX, MonitorBounds primary, int railY = 0)
    {
        if (UsesIslands)
        {
            var rects = RailIslands().Where(w => w.CapsuleId != movingId).Select(w => w.GetPhysicalBounds()).ToList();
            int index = 0;
            bool top = _config.DockEdge == DockEdge.Top;
            foreach (var rect in rects)
            {
                if (Math.Abs(rect.Top - railY) < rect.Height / 2 ? cursorX > rect.Left + rect.Width / 2 :
                    top ? rect.Top < railY : rect.Top > railY) index++;
            }
            int x = index < rects.Count ? rects[index].Left : rects.Count > 0 ? rects[^1].Right : cursorX;
            return (x, index);
        }
        var slots = _linkedDock.GetAllSlotBounds()
            .Where(s => !string.Equals(s.Id, movingId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        int insertIndex = 0;
        for (int i = 0; i < slots.Count; i++)
        {
            int center = (slots[i].Bounds.Left + slots[i].Bounds.Right) / 2;
            if (cursorX > center)
            {
                insertIndex = i + 1;
            }
        }

        if (slots.Count == 0)
        {
            return (primary.WorkRect.Left + primary.WorkRect.Width / 2 - 60, 0);
        }

        int slotX = insertIndex < slots.Count
            ? slots[insertIndex].Bounds.Left
            : slots[^1].Bounds.Right - 40;

        return (slotX, insertIndex);
    }

    private void ReassignLinkedOrder(string movingId, int targetIndex)
    {
        var ordered = _registry.ResolveActiveWidgets(_config)
            .Where(w => w.Id != WidgetPackRegistry.CapsuleAi || _aiVisible)
            .Select(w => w.Id)
            .Where(id => !string.Equals(id, movingId, StringComparison.OrdinalIgnoreCase))
            .Select(id => _config.GetOrCreateLayoutState(_config.ActiveProfile, id, 99))
            .Where(s => s.IsLinked)
            .OrderBy(s => s.LinkedOrder)
            .ToList();

        var moving = _config.GetOrCreateLayoutState(_config.ActiveProfile, movingId, 99);
        int clamped = Math.Clamp(targetIndex, 0, ordered.Count);
        ordered.Insert(clamped, moving);

        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].LinkedOrder = i;
        }
    }

    private void UpdateFullscreenVisibility()
    {
        bool hideActive = _gamingModeForced || (_config.FullscreenAutoHide && _fullscreenGuard.IsFullscreenActive);
        IntPtr fsMon = _gamingModeForced ? IntPtr.Zero : _fullscreenGuard.FullscreenMonitorHandle;

        if (hideActive)
        {
            _hoverController.HideNow();
            _appDrawer?.Hide();
            _aiDashboard?.Hide();
        }

        bool hideLinked = hideActive && (fsMon == IntPtr.Zero || _linkedDock.GetMonitorHandle() == fsMon);
        if (hideLinked && _linkedDock.IsVisible) _linkedDock.Hide();
        else if (!hideLinked && _hasLinkedWidgets && !_linkedDock.IsVisible)
        {
            _linkedDock.Show();
            SchedulePositionLinkedDock();
        }

        bool anyVisible = !hideLinked && _hasLinkedWidgets;
        foreach (CapsuleWindow fw in _floatingWindows.Values)
        {
            bool hideFw = hideActive && (fsMon == IntPtr.Zero || fw.GetMonitorHandle() == fsMon);
            if (hideFw && fw.IsVisible) fw.Hide();
            else if (!hideFw && !fw.IsVisible) fw.Show();
            if (!hideFw) anyVisible = true;
        }

        bool Visible(string id) => _config.IsWidgetEnabled(id) &&
            (_floatingWindows.TryGetValue(id, out var island) ? island.IsVisible : !hideLinked);
        _systemStatus.SetPaused(!Visible("system") && !Visible("network"));

        if (!anyVisible)
        {
            _pinTimer.Stop();
            _circadianTimer.Stop();
            _weather.Pause();
        }
        else
        {
            if (!_pinTimer.IsEnabled) _pinTimer.Start();
            SyncCircadianTimer();
            if (_config.IsWidgetEnabled(WidgetPackRegistry.CapsuleWeather)) _weather.Start();
        }
    }

    private void OnCorinStatusChanged(object? sender, CorinStatusSnapshot status)
    {
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            _themeManager.SetCorinPulseActive(status.ActivePulse);
            _linkedDock.SetCorinEdgePulse(status.ActivePulse);
            if (status.ActivePulse)
            {
                _linkedDock.PlayRimRipple(_themeManager.CurrentTokens.CorinPulsePrimaryColor);
            }
            foreach (CapsuleWindow fw in _floatingWindows.Values)
            {
                fw.SetCorinEdgePulse(status.ActivePulse);
                if (status.ActivePulse)
                {
                    fw.PlayRimRipple(_themeManager.CurrentTokens.CorinPulsePrimaryColor);
                }
            }
        });
    }

    private static NativeMethods.RECT GetElementScreenRect(FrameworkElement el)
    {
        Point tl = el.PointToScreen(new Point(0, 0));
        Point br = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
        return new NativeMethods.RECT
        {
            Left = (int)Math.Round(tl.X),
            Top = (int)Math.Round(tl.Y),
            Right = (int)Math.Round(br.X),
            Bottom = (int)Math.Round(br.Y)
        };
    }

    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.Desktop or
            Microsoft.Win32.UserPreferenceCategory.Color or
            Microsoft.Win32.UserPreferenceCategory.General)
        {
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                _themeManager.RefreshAdaptiveTheme(invalidateWallpaperCache: true);
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        if (_kinBridge != null) _kinBridge.MessageReceived -= OnManagerMessage;
        RestoreTaskbar();
        if (_layoutSave.IsEnabled)
        {
            _layoutSave.Stop();
            _persistence.Save(_config);
        }
        _pinTimer.Stop();
        _circadianTimer.Stop();
        _fullscreenGuard.FullscreenStateChanged -= OnFullscreenStateChanged;
        _windowTracker.MaximizedStateChanged -= OnMaximizedStateChanged;
        _volumeMonitor.VolumeChanged -= OnVolumeMonitorChanged;
        _volumeOsd.ForceClose();
        _aiDashboard?.ForceClose();
        NativeVolumeOsdSuppressor.Stop();
        _volumeMonitor.Dispose();
        _center.Changed -= SyncAiVisibility;
        _systemStatus.TelemetryUpdated -= OnFolioTelemetry;
        _weather.WeatherUpdated -= OnFolioWeather;
        _center.Dispose();
        _weather.Dispose();
        _pinTimer.Tick -= CheckWindowsPins;
        _corinBridge.StatusChanged -= OnCorinStatusChanged;
        _hoverController.Dispose();
        _homeOverview?.ForceClose();
        _appDrawer?.ForceClose();
        _settingsFlyout?.ForceClose();
        _tether.Close();
        _snapGlow.Close();
        foreach (CapsuleWindow fw in _floatingWindows.Values)
        {
            fw.Close();
        }
        _floatingWindows.Clear();
        _linkedDock.Close();
    }
}
