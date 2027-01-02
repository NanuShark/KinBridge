using System.Windows;
using CoreKin.UI.Tokens;
using KinBridge;
using KinPulse.App.Models;
using KinPulse.App.Services;
using KinPulse.App.Windows;
using Microsoft.Win32;

namespace KinPulse.App.Coordination;

public sealed class PulseCoordinator : IDisposable
{
    private readonly PulsePersistenceService _persistence;
    private readonly ThemeManager _themeManager;
    private readonly KinBridgeNode _bridge;
    private readonly PulseTelemetryService _telemetry;
    private readonly PulseHotkeyService _hotkeys = new();
    private readonly FullscreenGameDetector _gameDetector;

    private PulseConfig _config = new();
    private KinPowerModeState? _powerMode;
    private HudOverlayWindow? _hud;
    private DateTime _sessionStartUtc = DateTime.UtcNow;
    private DateTime? _lastFullscreenExitUtc;
    private bool _disposed;

    public PulseConfig Config => _config;

    public PulseCoordinator(PulsePersistenceService persistence, ThemeManager themeManager, KinBridgeNode bridge)
    {
        _persistence = persistence;
        _themeManager = themeManager;
        _bridge = bridge;
        _telemetry = new PulseTelemetryService(Application.Current.Dispatcher);
        _gameDetector = new FullscreenGameDetector(Application.Current.Dispatcher);

        _bridge.MessageReceived += OnBridgeMessage;
        _telemetry.SampleUpdated += OnSampleUpdated;
        _hotkeys.ToggleVisibilityRequested += () => Application.Current?.Dispatcher.InvokeAsync(ToggleVisibility);
        _hotkeys.ToggleLockRequested += () => Application.Current?.Dispatcher.InvokeAsync(ToggleLock);
        _gameDetector.FullscreenChanged += OnFullscreenChanged;
    }

    public void Initialize()
    {
        _config = _persistence.Load();
        _powerMode = _bridge.LoadPowerMode();
        ApplyPowerProfile();
        ApplySharedThemeOrDefault();

        _hud = new HudOverlayWindow(_config, Save);
        if (_config.IsVisible)
        {
            _hud.Show();
            _telemetry.SetPaused(false);
        }
        else
        {
            _telemetry.SetPaused(true);
        }

        _telemetry.Start();
        _gameDetector.SetIgnoredProcesses(_config.IgnoredFullscreenProcesses);
        if (!_config.HasAttemptedSensorSetup && PawnIoSensorBridge.NeedsSensorSetup())
        {
            _config.HasAttemptedSensorSetup = true;
            Save();
            _ = Task.Run(() => PawnIoSensorBridge.LaunchElevatedSetup(out _));
        }
        _hotkeys.Start();
        _gameDetector.Start();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _bridge.Start();
    }

    private void ApplyPowerProfile()
    {
        bool saver = SystemPowerProfile.IsBatterySaverActive(_powerMode);
        bool lowRam = SystemPowerProfile.IsLowRamActive(_powerMode);
        _telemetry.SetInterval((saver || lowRam) ? TimeSpan.FromSeconds(3) : TimeSpan.FromMilliseconds(1500));
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (_disposed || e.Mode != PowerModes.StatusChange) return;
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed) ApplyPowerProfile();
        });
    }

    private void OnSampleUpdated(object? sender, PulseSample sample)
    {
        if (_disposed || _hud is null || !_hud.IsVisible) return;
        _hud.UpdateSample(sample, DateTime.UtcNow - _sessionStartUtc);
    }

    private void OnFullscreenChanged(bool isFullscreen)
    {
        if (_disposed || !_config.AutoShowInGames) return;
        if (isFullscreen)
        {
            // Only reset the session timer after a sustained gap (>5 min) so brief Alt-Tabs don't reset playtime reminders.
            if (_lastFullscreenExitUtc is { } exited && DateTime.UtcNow - exited > TimeSpan.FromMinutes(5))
                _sessionStartUtc = DateTime.UtcNow;
            _lastFullscreenExitUtc = null;
            SetVisible(true, persist: false, targetMonitor: _gameDetector.FullscreenMonitorHandle);
            _hud?.EnsureTopmost();
        }
        else
        {
            _lastFullscreenExitUtc = DateTime.UtcNow;
        }
    }

    public void ToggleVisibility() => SetVisible(!_config.IsVisible, persist: true);

    private void SetVisible(bool visible, bool persist, IntPtr? targetMonitor = null)
    {
        _config.IsVisible = visible;
        if (_hud is not null)
        {
            if (visible)
            {
                _hud.Show();
                _hud.PositionAtAnchor(_config.Anchor, targetMonitor);
                _hud.EnsureTopmost();
                _telemetry.SetPaused(false);
            }
            else
            {
                _hud.Hide();
                _telemetry.SetPaused(true);
            }
        }
        if (persist) Save();
    }

    public void ToggleLock()
    {
        _config.IsClickThrough = !_config.IsClickThrough;
        _hud?.ApplyWindowStyles();
        if (!_config.IsVisible) SetVisible(true, persist: true);
        else Save();
    }

    public void ToggleAutoShowInGames()
    {
        _config.AutoShowInGames = !_config.AutoShowInGames;
        Save();
    }

    public void SetLayout(PulseLayout layout)
    {
        _config.Layout = layout;
        _hud?.ApplyLayoutAndConfig();
        Save();
    }

    public void SetAnchor(PulseAnchor anchor)
    {
        _config.Anchor = anchor;
        _hud?.PositionAtAnchor(anchor);
        Save();
    }

    public void SetTransparency(PulseTransparency level)
    {
        _config.Transparency = level;
        ApplySharedThemeOrDefault();
        Save();
    }

    private int GetTransparencyOpacity() => _config.Transparency switch
    {
        PulseTransparency.Light => 52,
        PulseTransparency.Frosted => 72,
        _ => 34
    };

    public void SetupOrRepairSensors()
    {
        _ = Task.Run(() =>
        {
            if (!PawnIoSensorBridge.LaunchElevatedSetup(out string err) && !string.IsNullOrWhiteSpace(err))
            {
                Application.Current?.Dispatcher.InvokeAsync(() =>
                    MessageBox.Show(err, "KinPulse Sensor Bridge", MessageBoxButton.OK, MessageBoxImage.Warning));
            }
        });
    }

    public void RemoveSensorTask()
    {
        _ = Task.Run(() =>
        {
            if (!PawnIoSensorBridge.LaunchElevatedRemoveTask(out string err) && !string.IsNullOrWhiteSpace(err))
            {
                Application.Current?.Dispatcher.InvokeAsync(() =>
                    MessageBox.Show(err, "KinPulse Sensor Bridge", MessageBoxButton.OK, MessageBoxImage.Warning));
            }
        });
    }

    public void SetReminderMinutes(int minutes)
    {
        _config.ReminderMinutes = Math.Max(0, minutes);
        if (_telemetry.Latest is { } s && _hud is not null)
            _hud.UpdateSample(s, DateTime.UtcNow - _sessionStartUtc);
        Save();
    }

    public void ToggleReadout(string key)
    {
        switch (key)
        {
            case "cpu": _config.ShowCpu = !_config.ShowCpu; break;
            case "gpu": _config.ShowGpu = !_config.ShowGpu; break;
            case "ram": _config.ShowRam = !_config.ShowRam; break;
            case "temps": _config.ShowTemps = !_config.ShowTemps; break;
            case "clock": _config.ShowClock = !_config.ShowClock; break;
            case "session": _config.ShowSessionTimer = !_config.ShowSessionTimer; break;
        }
        _hud?.ApplyLayoutAndConfig();
        Save();
    }

    public void ResetSession()
    {
        _sessionStartUtc = DateTime.UtcNow;
        if (_telemetry.Latest is { } s && _hud is not null)
            _hud.UpdateSample(s, TimeSpan.Zero);
    }

    public void SyncThemeFromBridge() => ApplySharedThemeOrDefault();

    private void ApplySharedThemeOrDefault()
    {
        var shared = _bridge.LoadSharedTheme();
        if (shared is not null)
        {
            ApplySharedTheme(shared);
            return;
        }
        var opacity = GetTransparencyOpacity();
        _themeManager.GlassOpacity = opacity;
        _themeManager.GlassAccent = "#80E6FF";
        _themeManager.ApplyTheme(ThemePreset.PremiumGlass, Application.Current.Resources);
    }

    private void ApplySharedTheme(KinSharedThemeState state)
    {
        if (!Enum.TryParse<ThemePreset>(state.ActiveTheme, ignoreCase: true, out var preset))
            preset = ThemePreset.PremiumGlass;

        var opacity = GetTransparencyOpacity();
        if (preset is ThemePreset.FolioPorcelain or ThemePreset.FolioSmokedGlass)
        {
            int folioBase = state.GlassOpacity > 0 ? state.GlassOpacity : (preset == ThemePreset.FolioPorcelain ? 94 : 84);
            opacity = _config.Transparency switch
            {
                PulseTransparency.Sheer => Math.Clamp(folioBase - 18, 45, 95),
                PulseTransparency.Light => Math.Clamp(folioBase - 10, 55, 95),
                _ => Math.Clamp(folioBase, 65, 95)
            };
        }
        _themeManager.StudioRadius = state.CornerRadius is int r ? Math.Clamp(r, 0, 30) : null;
        _themeManager.GlassOpacity = opacity;
        _themeManager.GlassAccent = string.IsNullOrWhiteSpace(state.GlassAccent) ? "#80E6FF" : state.GlassAccent;
        _themeManager.WallpaperEdges = state.WallpaperEdges;
        _themeManager.ReactiveLight = state.ReactiveLight;
        _themeManager.CircadianGlass = state.CircadianGlass;
        _themeManager.ColorMatchMode = state.ColorMatchMode?.ToLowerInvariant() switch
        {
            "windows" => "windows",
            "wallpaper" => "wallpaper",
            _ => "custom"
        };
        _themeManager.ApplyTheme(preset, Application.Current.Resources);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.Color or UserPreferenceCategory.General)
        {
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                _themeManager.RefreshAdaptiveTheme(invalidateWallpaperCache: true);
            });
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _hud?.PositionAtAnchor(_config.Anchor);
        });
    }

    private void OnBridgeMessage(object? sender, KinBridgeMessage message)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            switch (message.Topic)
            {
                case KinBridgeTopics.RequestExit when message.FromApp == "kinstudio":
                    PawnIoSensorBridge.SendExitSignal();
                    Application.Current.Shutdown();
                    break;
                case KinBridgeTopics.ThemeSync:
                    var theme = KinBridgeNode.DeserializePayload<KinSharedThemeState>(message);
                    if (theme is not null) ApplySharedTheme(theme);
                    break;
                case KinBridgeTopics.PowerModeSync:
                    _powerMode = KinBridgeNode.DeserializePayload<KinPowerModeState>(message) ?? _bridge.LoadPowerMode();
                    ApplyPowerProfile();
                    break;
                case KinBridgeTopics.PulseToggle:
                    ToggleVisibility();
                    break;
            }
        });
    }

    private void Save() => _persistence.Save(_config);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _bridge.MessageReceived -= OnBridgeMessage;
        _telemetry.SampleUpdated -= OnSampleUpdated;
        _gameDetector.FullscreenChanged -= OnFullscreenChanged;
        _gameDetector.Dispose();
        _hotkeys.Dispose();
        _telemetry.Dispose();
        _hud?.ForceClose();
        _hud = null;
    }
}
