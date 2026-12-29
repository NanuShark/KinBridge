using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CoreKin.UI.Tokens;
using KinBar.App.Services;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.HoverCards;

public partial class QuickControlsCard : UserControl
{
    private readonly CenterState _center;
    private readonly ThemeManager _themeManager;
    private readonly Action _openKinBarSettings;
    private readonly Action _hideHost;
    private bool _syncingVolume;
    private bool _syncingBrightness;

    public QuickControlsCard(
        KinBarConfig config,
        CenterState center,
        ThemeManager themeManager,
        Action saveAndApplyAppearance,
        Action openKinBarSettings,
        Action hideHost)
    {
        InitializeComponent();
        _center = center;
        _themeManager = themeManager;
        _openKinBarSettings = openKinBarSettings;
        _hideHost = hideHost;

        RefreshVolume();
        RefreshBrightness();
        RefreshFocusTile();
        Loaded += async (_, _) =>
        {
            await RefreshRadiosAsync();
            RefreshAppMixer();
        };

        _center.Changed += RefreshFocusTile;
        Unloaded += (_, _) => _center.Changed -= RefreshFocusTile;
    }

    private void RefreshVolume()
    {
        _syncingVolume = true;
        VolumeSnapshot? snap = SystemVolumeService.GetVolume();
        if (snap is { } v)
        {
            VolumeSlider.IsEnabled = true;
            MuteBtn.IsEnabled = true;
            VolumeSlider.Value = v.Percent;
            VolumePercentText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
        }
        else
        {
            VolumeSlider.IsEnabled = false;
            MuteBtn.IsEnabled = false;
            VolumePercentText.Text = "N/A";
        }
        _syncingVolume = false;
    }

    private void RefreshBrightness()
    {
        if (!ScreenBrightnessService.IsSupported)
        {
            BrightnessCard.Visibility = Visibility.Collapsed;
            return;
        }
        _syncingBrightness = true;
        BrightnessCard.Visibility = Visibility.Visible;
        int? val = ScreenBrightnessService.GetBrightness();
        BrightnessSlider.Value = val ?? 100;
        BrightnessPercentText.Text = val.HasValue ? $"{val.Value}%" : "—";
        _syncingBrightness = false;
    }

    private void OnBrightnessSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingBrightness || !IsLoaded) return;
        int val = (int)Math.Round(e.NewValue);
        ScreenBrightnessService.SetBrightness(val);
        BrightnessPercentText.Text = $"{val}%";
    }

    private static readonly Brush AmberFill = Freeze(new SolidColorBrush(Color.FromArgb(0x36, 0xFB, 0xBF, 0x24)));
    private static readonly Brush AmberBorder = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)));

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private Brush OffFill => TryFindResource("Kin.TileFillBrush") as Brush ?? Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)));
    private Brush OffBorder => TryFindResource("Kin.SubtleBorderBrush") as Brush ?? Freeze(new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)));

    private async Task RefreshRadiosAsync()
    {
        WindowsQuickState s = await WindowsQuickControlsService.GetQuickStateAsync();
        ThemeTokens t = _themeManager.CurrentTokens;
        var onFill = Freeze(new SolidColorBrush(Color.FromArgb(0x3A, t.AccentColor.R, t.AccentColor.G, t.AccentColor.B)));
        var onBorder = Freeze(new SolidColorBrush(t.AccentColor));
        var offFill = OffFill;
        var offBorder = OffBorder;

        bool netOn = s.WifiOn || (!s.WifiAvailable && s.NetworkLabel != "Offline");
        SetTile(WifiTile, netOn, onFill, onBorder, offFill, offBorder);
        WifiSub.Text = s.WifiAvailable ? (s.WifiOn ? s.NetworkLabel : "Off") : s.NetworkLabel;

        SetTile(BtTile, s.BluetoothOn, onFill, onBorder, offFill, offBorder);
        BtSub.Text = s.BluetoothAvailable ? (s.BluetoothOn ? "On" : "Off") : "No radio";

        SetTile(AirplaneTile, s.AirplaneModeOn, AmberFill, AmberBorder, offFill, offBorder);
        AirplaneSub.Text = s.AirplaneModeOn ? "On" : "Off";

        PowerStatusText.Text = s.HasBattery
            ? $"Battery {s.BatteryPercent}%{(s.IsCharging ? " · Charging" : "")}"
            : s.BatteryPercent < 0 ? "Power unavailable" : "AC Power";
    }

    private void RefreshFocusTile()
    {
        bool focusOn = _center.Focus is not null && !_center.Focus.Contains("complete", StringComparison.OrdinalIgnoreCase);
        FocusSubText.Text = _center.Focus ?? "25 min";
        FocusTile.Background = focusOn ? AmberFill : OffFill;
        FocusTile.BorderBrush = focusOn ? AmberBorder : OffBorder;
    }

    private static void SetTile(Button tile, bool active, Brush onFill, Brush onBorder, Brush offFill, Brush offBorder)
    {
        tile.Background = active ? onFill : offFill;
        tile.BorderBrush = active ? onBorder : offBorder;
    }

    private async void OnWifiClick(object sender, RoutedEventArgs e)
    {
        bool ok = await WindowsQuickControlsService.ToggleWifiAsync();
        if (!ok)
        {
            _hideHost();
            WindowTrackerService.LaunchApp("ms-settings:network-wifi");
            return;
        }
        await Task.Delay(250);
        await RefreshRadiosAsync();
    }

    private void OnWifiRightClick(object sender, MouseButtonEventArgs e)
    {
        _hideHost();
        WindowTrackerService.LaunchApp("ms-settings:network-wifi");
    }

    private async void OnBtClick(object sender, RoutedEventArgs e)
    {
        bool ok = await WindowsQuickControlsService.ToggleBluetoothAsync();
        if (!ok)
        {
            _hideHost();
            WindowTrackerService.LaunchApp("ms-settings:bluetooth");
            return;
        }
        await Task.Delay(250);
        await RefreshRadiosAsync();
    }

    private void OnBtRightClick(object sender, MouseButtonEventArgs e)
    {
        _hideHost();
        WindowTrackerService.LaunchApp("ms-settings:bluetooth");
    }

    private async void OnAirplaneClick(object sender, RoutedEventArgs e)
    {
        bool ok = await WindowsQuickControlsService.ToggleAirplaneModeAsync();
        if (!ok)
        {
            _hideHost();
            WindowTrackerService.LaunchApp("ms-settings:network-airplanemode");
            return;
        }
        await Task.Delay(250);
        await RefreshRadiosAsync();
    }

    private void OnAirplaneRightClick(object sender, MouseButtonEventArgs e)
    {
        _hideHost();
        WindowTrackerService.LaunchApp("ms-settings:network-airplanemode");
    }

    private void OnFocusClick(object sender, RoutedEventArgs e)
    {
        _center.ToggleFocus();
        RefreshFocusTile();
    }

    private void OnNightLightClick(object sender, RoutedEventArgs e)
    {
        _hideHost();
        WindowTrackerService.LaunchApp("ms-settings:nightlight");
    }

    private void OnProjectClick(object sender, RoutedEventArgs e)
    {
        _hideHost();
        WindowTrackerService.LaunchApp("DisplaySwitch.exe");
    }

    private void OnVolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingVolume || !IsLoaded) return;
        VolumeSnapshot? snap = SystemVolumeService.SetVolumeScalar((float)(e.NewValue / 100.0));
        if (snap is { } v)
        {
            VolumePercentText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
        }
    }

    private void OnMuteClick(object sender, RoutedEventArgs e)
    {
        VolumeSnapshot? snap = SystemVolumeService.ToggleMute();
        if (snap is { } v)
        {
            VolumePercentText.Text = v.IsMuted ? "MUTE" : $"{v.Percent}%";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => _hideHost();

    private void RefreshAppMixer()
    {
        var sessions = SystemVolumeService.GetActiveAudioSessions();
        AppMixerSection.Visibility = sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AppMixerList.ItemsSource = sessions.Select(s => new
        {
            s.ProcessId,
            s.DisplayName,
            s.VolumePercent,
            LabelText = s.IsMuted ? "MUTE" : $"{s.VolumePercent}%"
        }).ToList();
    }

    private void OnAppVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || sender is not Slider { Tag: uint pid }) return;
        SystemVolumeService.SetAppVolume(pid, (float)(e.NewValue / 100.0));
    }

    private void OnAppMuteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: uint pid }) return;
        SystemVolumeService.ToggleAppMute(pid);
        RefreshAppMixer();
    }
}
