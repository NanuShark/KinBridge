using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CoreKin.UI.Tokens;
using KinBar.App.Services;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.HoverCards;

public partial class QuickControlsCard : UserControl
{
    private readonly KinBarConfig _config;
    private readonly CenterState _center;
    private readonly ThemeManager _themeManager;
    private readonly Action _saveAndApplyAppearance;
    private readonly Action _openKinBarSettings;
    private readonly Action _hideHost;
    private bool _syncingVolume;
    private bool _syncingBrightness;
    private bool _syncingOutputDevice;
    private WifiNetworkInfo? _pendingWifiNetwork;

    private sealed record WifiRowVm(
        WifiNetworkInfo Network,
        string SignalGlyph,
        string Subtitle,
        string ActionLabel,
        Brush IconBrush,
        Brush RowBorder);

    private sealed record BluetoothRowVm(
        BluetoothDeviceInfo Device,
        string CategoryGlyph,
        string StatusText,
        string ActionLabel,
        bool CanClick,
        Brush IconBrush,
        Brush StatusBrush,
        Brush RowBorder);

    public QuickControlsCard(
        KinBarConfig config,
        CenterState center,
        ThemeManager themeManager,
        Action saveAndApplyAppearance,
        Action openKinBarSettings,
        Action hideHost)
    {
        InitializeComponent();
        _config = config;
        _center = center;
        _themeManager = themeManager;
        _saveAndApplyAppearance = saveAndApplyAppearance;
        _openKinBarSettings = openKinBarSettings;
        _hideHost = hideHost;

        RefreshVolume();
        RefreshBrightness();
        RefreshFocusTile();
        RefreshDndTile();
        Loaded += async (_, _) =>
        {
            await RefreshRadiosAsync();
            RefreshOutputDevicesAsync();
            RefreshAppMixer();
        };

        _center.Changed += RefreshFocusTile;
        _center.Changed += RefreshDndTile;
        Unloaded += (_, _) =>
        {
            _center.Changed -= RefreshFocusTile;
            _center.Changed -= RefreshDndTile;
        };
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
    private static readonly Brush DndFill = Freeze(new SolidColorBrush(Color.FromArgb(0x3A, 0xA8, 0x8B, 0xFF)));
    private static readonly Brush DndBorder = Freeze(new SolidColorBrush(Color.FromRgb(0xA8, 0x8B, 0xFF)));

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private Brush OffFill => TryFindResource("Kin.TileFillBrush") as Brush ?? Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)));
    private Brush OffBorder => TryFindResource("Kin.SubtleBorderBrush") as Brush ?? Freeze(new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)));
    private Brush AccentBrush => TryFindResource("Kin.AccentBrush") as Brush ?? Brushes.LightSkyBlue;
    private Brush SecondaryBrush => TryFindResource("Kin.TextSecondaryBrush") as Brush ?? Brushes.LightGray;
    private Brush MutedBrush => TryFindResource("Kin.TextMutedBrush") as Brush ?? Brushes.Gray;

    private async Task RefreshRadiosAsync()
    {
        WindowsQuickState s = await WindowsQuickControlsService.GetQuickStateAsync();
        ThemeTokens t = _themeManager.CurrentTokens;
        var onFill = Freeze(new SolidColorBrush(Color.FromArgb(0x3A, t.AccentColor.R, t.AccentColor.G, t.AccentColor.B)));
        var onBorder = Freeze(new SolidColorBrush(t.AccentColor));
        var offFill = OffFill;
        var offBorder = OffBorder;

        bool netOn = s.WifiOn || (!s.WifiAvailable && s.NetworkLabel != "Offline");
        SetBorderTile(WifiTileFrame, netOn, onFill, onBorder, offFill, offBorder);
        WifiSub.Text = s.WifiAvailable ? (s.WifiOn ? s.NetworkLabel : "Off") : s.NetworkLabel;
        WifiSubToggle.IsChecked = s.WifiOn;

        SetBorderTile(BtTileFrame, s.BluetoothOn, onFill, onBorder, offFill, offBorder);
        BtSub.Text = s.BluetoothAvailable ? (s.BluetoothOn ? "On" : "Off") : "No radio";
        BtSubToggle.IsChecked = s.BluetoothOn;

        SetTile(AirplaneTile, s.AirplaneModeOn, AmberFill, AmberBorder, offFill, offBorder);
        AirplaneSub.Text = s.AirplaneModeOn ? "On" : "Off";

        RefreshDndTile();

        PowerStatusText.Text = s.HasBattery
            ? $"Battery {s.BatteryPercent}%{(s.IsCharging ? " · Charging" : "")}"
            : s.BatteryPercent < 0 ? "Power unavailable" : "AC Power";
    }

    private void RefreshDndTile()
    {
        bool dnd = _config.QuietAlerts;
        SetBorderTile(DndTileFrame, dnd, DndFill, DndBorder, OffFill, OffBorder);
        DndSub.Text = dnd ? "Active" : "Off";
        DndGlyph.Text = dnd ? "\uE7ED" : "\uE708";
    }

    private void RefreshFocusTile()
    {
        bool running = _center.IsFocusRunning;
        bool paused = _center.IsFocusPaused;
        TimeSpan rem = _center.FocusDisplayRemaining;
        FocusSubText.Text = _center.IsFocusComplete
            ? "Done"
            : running ? $"{(int)rem.TotalMinutes:00}:{rem.Seconds:00}"
            : paused ? "Paused"
            : $"{_center.FocusMinutes} min";
        FocusTile.Background = running || paused ? AmberFill : OffFill;
        FocusTile.BorderBrush = running || paused ? AmberBorder : OffBorder;
    }

    private static void SetBorderTile(Border tile, bool active, Brush onFill, Brush onBorder, Brush offFill, Brush offBorder)
    {
        tile.Background = active ? onFill : offFill;
        tile.BorderBrush = active ? onBorder : offBorder;
    }

    private static void SetTile(Button tile, bool active, Brush onFill, Brush onBorder, Brush offFill, Brush offBorder)
    {
        tile.Background = active ? onFill : offFill;
        tile.BorderBrush = active ? onBorder : offBorder;
    }

    private void ShowPanel(string which)
    {
        MainQuickPanel.Visibility = which == "main" ? Visibility.Visible : Visibility.Collapsed;
        WifiSubPanel.Visibility = which == "wifi" ? Visibility.Visible : Visibility.Collapsed;
        BluetoothSubPanel.Visibility = which == "bt" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBackToMainClick(object sender, RoutedEventArgs e)
    {
        _pendingWifiNetwork = null;
        WifiPasswordPanel.Visibility = Visibility.Collapsed;
        ShowPanel("main");
        _ = RefreshRadiosAsync();
    }

    private async void OnWifiClick(object sender, RoutedEventArgs e)
    {
        bool ok = await WindowsQuickControlsService.ToggleWifiAsync();
        if (!ok)
        {
            ShowPanel("wifi");
            await LoadWifiNetworksAsync();
            return;
        }
        await Task.Delay(250);
        await RefreshRadiosAsync();
    }

    private void OnWifiRightClick(object sender, RoutedEventArgs e)
    {
        _hideHost();
        WindowTrackerService.LaunchApp("ms-settings:network-wifi");
    }

    private async void OnWifiPickerClick(object sender, RoutedEventArgs e)
    {
        ShowPanel("wifi");
        await LoadWifiNetworksAsync();
    }

    private async void OnRefreshWifiListClick(object sender, RoutedEventArgs e) =>
        await LoadWifiNetworksAsync();

    private async void OnWifiSubToggleClick(object sender, RoutedEventArgs e)
    {
        SetWifiStatus("Updating Wi-Fi…");
        bool ok = await WindowsQuickControlsService.ToggleWifiAsync();
        if (!ok)
        {
            SetWifiStatus("Could not toggle Wi-Fi adapter.");
            return;
        }
        await Task.Delay(450);
        await RefreshRadiosAsync();
        await LoadWifiNetworksAsync();
    }

    private void SetWifiStatus(string? message)
    {
        bool show = !string.IsNullOrWhiteSpace(message);
        WifiActionStatusBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        WifiActionStatus.Text = message ?? string.Empty;
    }

    private async Task LoadWifiNetworksAsync()
    {
        WifiPasswordPanel.Visibility = Visibility.Collapsed;
        _pendingWifiNetwork = null;
        WifiEmptyText.Text = "Scanning nearby networks…";
        WifiEmptyText.Visibility = WifiNetworksList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SetWifiStatus(null);

        var networks = await WindowsQuickControlsService.GetWifiNetworksAsync();
        var rows = networks.Select(n =>
        {
            string glyph = n.SignalPercent >= 75 ? "\uE701" : n.SignalPercent >= 45 ? "\uE873" : n.SignalPercent >= 20 ? "\uE872" : "\uE871";
            string sub = n.IsConnected
                ? $"Connected · {n.SignalPercent}%"
                : $"{(n.IsSaved ? "Saved" : n.IsSecured ? "Secured" : "Open")} · {n.SignalPercent}%";
            string action = n.IsConnected ? "Disconnect" : "Connect";
            return new WifiRowVm(
                n,
                glyph,
                sub,
                action,
                n.IsConnected ? AccentBrush : SecondaryBrush,
                n.IsConnected ? AccentBrush : OffBorder);
        }).ToList();

        WifiNetworksList.ItemsSource = rows;
        WifiEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WifiEmptyText.Text = WifiSubToggle.IsChecked == false
            ? "Wi-Fi is turned off"
            : "No Wi-Fi networks found";
    }

    private async void OnWifiNetworkActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WifiRowVm vm }) return;
        var net = vm.Network;

        if (net.IsConnected)
        {
            SetWifiStatus($"Disconnecting from {net.Ssid}…");
            await WindowsQuickControlsService.DisconnectWifiAsync();
            await Task.Delay(400);
            await LoadWifiNetworksAsync();
            await RefreshRadiosAsync();
            return;
        }

        if (!net.IsSaved && net.IsSecured)
        {
            _pendingWifiNetwork = net;
            WifiPasswordTitle.Text = $"Enter password for {net.Ssid}";
            WifiPasswordBox.Password = string.Empty;
            WifiPasswordPanel.Visibility = Visibility.Visible;
            WifiPasswordBox.Focus();
            return;
        }

        SetWifiStatus($"Connecting to {net.Ssid}…");
        var (ok, msg) = await WindowsQuickControlsService.ConnectWifiAsync(net.Ssid, isOpenUnsaved: !net.IsSaved && !net.IsSecured);
        SetWifiStatus(msg);
        if (ok)
        {
            await Task.Delay(900);
            await LoadWifiNetworksAsync();
            await RefreshRadiosAsync();
        }
    }

    private async void OnWifiPasswordConnectClick(object sender, RoutedEventArgs e)
    {
        if (_pendingWifiNetwork is not { } net) return;
        string pwd = WifiPasswordBox.Password;
        if (string.IsNullOrWhiteSpace(pwd))
        {
            SetWifiStatus("Please enter a network password.");
            return;
        }
        WifiPasswordPanel.Visibility = Visibility.Collapsed;
        SetWifiStatus($"Connecting to {net.Ssid}…");
        var (ok, msg) = await WindowsQuickControlsService.ConnectWifiAsync(net.Ssid, pwd);
        SetWifiStatus(msg);
        _pendingWifiNetwork = null;
        if (ok)
        {
            await Task.Delay(1200);
            await LoadWifiNetworksAsync();
            await RefreshRadiosAsync();
        }
    }

    private void OnWifiPasswordCancelClick(object sender, RoutedEventArgs e)
    {
        _pendingWifiNetwork = null;
        WifiPasswordPanel.Visibility = Visibility.Collapsed;
        SetWifiStatus(null);
    }

    private async void OnBtClick(object sender, RoutedEventArgs e)
    {
        bool ok = await WindowsQuickControlsService.ToggleBluetoothAsync();
        if (!ok)
        {
            ShowPanel("bt");
            await LoadBluetoothDevicesAsync(includeUnpaired: false);
            return;
        }
        await Task.Delay(250);
        await RefreshRadiosAsync();
    }

    private void OnBtRightClick(object sender, RoutedEventArgs e)
    {
        _hideHost();
        WindowTrackerService.LaunchApp("ms-settings:bluetooth");
    }

    private async void OnBtPickerClick(object sender, RoutedEventArgs e)
    {
        ShowPanel("bt");
        await LoadBluetoothDevicesAsync(includeUnpaired: false);
    }

    private async void OnRefreshBluetoothListClick(object sender, RoutedEventArgs e) =>
        await LoadBluetoothDevicesAsync(includeUnpaired: false);

    private async void OnScanNearbyBtClick(object sender, RoutedEventArgs e)
    {
        SetBtStatus("Scanning for nearby Bluetooth devices…");
        await LoadBluetoothDevicesAsync(includeUnpaired: true);
    }

    private async void OnBtSubToggleClick(object sender, RoutedEventArgs e)
    {
        SetBtStatus("Updating Bluetooth…");
        bool ok = await WindowsQuickControlsService.ToggleBluetoothAsync();
        if (!ok)
        {
            SetBtStatus("Could not toggle Bluetooth adapter.");
            return;
        }
        await Task.Delay(450);
        await RefreshRadiosAsync();
        await LoadBluetoothDevicesAsync(includeUnpaired: false);
    }

    private void SetBtStatus(string? message)
    {
        bool show = !string.IsNullOrWhiteSpace(message);
        BtActionStatusBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BtActionStatus.Text = message ?? string.Empty;
    }

    private async Task LoadBluetoothDevicesAsync(bool includeUnpaired)
    {
        BtEmptyText.Text = includeUnpaired ? "Scanning nearby devices…" : "Loading paired devices…";
        BtEmptyText.Visibility = BluetoothDevicesList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!includeUnpaired) SetBtStatus(null);

        var devices = await WindowsQuickControlsService.GetBluetoothDevicesAsync(includeUnpaired);
        var rows = devices.Select(d =>
        {
            string glyph = d.Category switch
            {
                "Audio" => "\uE7F6",
                "Input" => "\uE962",
                "Phone" => "\uE8EA",
                _ => "\uE702"
            };
            string status = d.IsConnected ? "Connected" : d.IsPaired ? "Paired" : "Available";
            if (d.BatteryPercent is int pct) status += $" · {pct}%";
            string action = d.IsConnected ? "Connected" : d.IsPaired ? "Connect" : "Pair";
            return new BluetoothRowVm(
                d,
                glyph,
                status,
                action,
                !d.IsConnected,
                d.IsConnected ? AccentBrush : SecondaryBrush,
                d.IsConnected ? AccentBrush : MutedBrush,
                d.IsConnected ? AccentBrush : OffBorder);
        }).ToList();

        BluetoothDevicesList.ItemsSource = rows;
        BtEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtEmptyText.Text = BtSubToggle.IsChecked == false
            ? "Bluetooth is turned off"
            : includeUnpaired ? "No nearby devices found" : "No paired Bluetooth devices";
        if (includeUnpaired) SetBtStatus(rows.Count > 0 ? $"Found {rows.Count} device{(rows.Count == 1 ? "" : "s")}" : null);
    }

    private async void OnBluetoothDeviceActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BluetoothRowVm vm } || vm.Device.IsConnected) return;
        SetBtStatus($"{(vm.Device.IsPaired ? "Connecting to" : "Pairing with")} {vm.Device.Name}…");
        var (_, msg) = await WindowsQuickControlsService.ConnectBluetoothDeviceAsync(vm.Device);
        SetBtStatus(msg);
        await Task.Delay(500);
        await LoadBluetoothDevicesAsync(includeUnpaired: false);
    }

    private void OnDndClick(object sender, RoutedEventArgs e)
    {
        _config.QuietAlerts = !_config.QuietAlerts;
        _saveAndApplyAppearance();
        _center.Refresh();
        RefreshDndTile();
    }

    private void OnDndSettingsClick(object sender, RoutedEventArgs e)
    {
        _hideHost();
        WindowTrackerService.LaunchApp("ms-settings:quiethours");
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
        _center.StartOrTogglePauseFocus();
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

    private void RefreshOutputDevicesAsync()
    {
        _ = Task.Run(SystemVolumeService.GetOutputDevices).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            var devices = t.Result;
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded) return;
                _syncingOutputDevice = true;
                if (devices.Count > 0)
                {
                    OutputDeviceRow.Visibility = Visibility.Visible;
                    OutputDeviceCombo.ItemsSource = devices;
                    OutputDeviceCombo.SelectedItem = devices.FirstOrDefault(d => d.IsDefault);
                    if (OutputDeviceCombo.SelectedIndex < 0) OutputDeviceCombo.SelectedIndex = 0;
                }
                else
                {
                    OutputDeviceRow.Visibility = Visibility.Collapsed;
                    OutputDeviceCombo.ItemsSource = null;
                }
                _syncingOutputDevice = false;
            });
        });
    }

    private void OnOutputDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingOutputDevice || !IsLoaded) return;
        if (OutputDeviceCombo.SelectedItem is AudioOutputDevice dev && !string.IsNullOrWhiteSpace(dev.Id))
        {
            if (SystemVolumeService.SetDefaultOutputDevice(dev.Id))
            {
                RefreshVolume();
                RefreshOutputDevicesAsync();
                RefreshAppMixer();
            }
        }
    }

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
