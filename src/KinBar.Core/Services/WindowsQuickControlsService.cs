using System.Net.NetworkInformation;
using KinBar.Core.Interop;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace KinBar.Core.Services;

public sealed record WindowsQuickState
{
    public bool WifiAvailable { get; init; }
    public bool WifiOn { get; init; }
    public string NetworkLabel { get; init; } = "Offline";
    public bool BluetoothAvailable { get; init; }
    public bool BluetoothOn { get; init; }
    public bool AirplaneModeOn { get; init; }
    public bool HasBattery { get; init; }
    public int BatteryPercent { get; init; }
    public bool IsCharging { get; init; }
}

/// <summary>
/// Documented Windows quick-settings controller using WinRT Radio API + GetSystemPowerStatus.
/// Strictly AV-friendly, zero polling, and gracefully falls back if radios are unavailable or restricted.
/// </summary>
public static class WindowsQuickControlsService
{
    public static async Task<WindowsQuickState> GetQuickStateAsync()
    {
        bool wifiAvail = false, wifiOn = false;
        bool btAvail = false, btOn = false;
        bool airplaneOn = ReadSystemRadioStateOff();

        try
        {
            var radios = await Radio.GetRadiosAsync();
            foreach (Radio radio in radios)
            {
                if (radio.Kind == RadioKind.WiFi)
                {
                    wifiAvail = true;
                    wifiOn = radio.State == RadioState.On;
                }
                else if (radio.Kind == RadioKind.Bluetooth)
                {
                    btAvail = true;
                    btOn = radio.State == RadioState.On;
                }
            }

            if ((wifiAvail || btAvail) && !airplaneOn)
            {
                airplaneOn = (!wifiAvail || !wifiOn) && (!btAvail || !btOn);
            }
        }
        catch
        {
            // Radios unavailable or restricted in this environment.
        }

        string netLabel = ResolveFriendlyNetworkName(wifiOn);
        (bool hasBattery, int batteryPct, bool isCharging) = ReadPowerStatus();

        return new WindowsQuickState
        {
            WifiAvailable = wifiAvail,
            WifiOn = wifiOn,
            NetworkLabel = netLabel,
            BluetoothAvailable = btAvail,
            BluetoothOn = btOn,
            AirplaneModeOn = airplaneOn,
            HasBattery = hasBattery,
            BatteryPercent = batteryPct,
            IsCharging = isCharging
        };
    }

    public static Task<bool> ToggleWifiAsync() => ToggleRadioKindAsync(RadioKind.WiFi);

    public static Task<bool> ToggleBluetoothAsync() => ToggleRadioKindAsync(RadioKind.Bluetooth);

    public static async Task<bool> ToggleAirplaneModeAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            var targetRadios = radios.Where(r => r.Kind is RadioKind.WiFi or RadioKind.Bluetooth).ToList();
            if (targetRadios.Count == 0)
            {
                return false;
            }

            bool anyOn = targetRadios.Any(r => r.State == RadioState.On);
            RadioState desired = anyOn ? RadioState.Off : RadioState.On;

            bool anySuccess = false;
            foreach (Radio radio in targetRadios)
            {
                RadioAccessStatus result = await radio.SetStateAsync(desired);
                if (result == RadioAccessStatus.Allowed)
                {
                    anySuccess = true;
                }
            }
            return anySuccess;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> ToggleRadioKindAsync(RadioKind kind)
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            Radio? radio = radios.FirstOrDefault(r => r.Kind == kind);
            if (radio is null)
            {
                return false;
            }

            RadioState next = radio.State == RadioState.On ? RadioState.Off : RadioState.On;
            RadioAccessStatus status = await radio.SetStateAsync(next);
            return status == RadioAccessStatus.Allowed;
        }
        catch
        {
            return false;
        }
    }

    private static bool ReadSystemRadioStateOff()
    {
        try
        {
            object? val = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState",
                string.Empty,
                0);
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveFriendlyNetworkName(bool wifiOn)
    {
        try
        {
            var active = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .ToList();

            // Prefer physical Wi-Fi or Ethernet over VPN virtual adapters (e.g. bdvpnservice_1)
            static bool IsVirtual(NetworkInterface n) =>
                n.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase) ||
                n.Name.Contains("vpn", StringComparison.OrdinalIgnoreCase) ||
                n.Description.Contains("TAP", StringComparison.OrdinalIgnoreCase) ||
                n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase);

            var wifi = active.FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && !IsVirtual(n));
            if (wifi is not null) return "Wi-Fi";

            var eth = active.FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet && !IsVirtual(n));
            if (eth is not null) return "Ethernet";

            var anyPhysical = active.FirstOrDefault(n => !IsVirtual(n));
            if (anyPhysical is not null) return anyPhysical.Name;

            if (active.Count > 0) return "Connected (VPN)";
        }
        catch
        {
        }

        return wifiOn ? "No internet" : "Offline";
    }

    public static (bool HasBattery, int Percent, bool IsCharging) ReadPowerStatus()
    {
        try
        {
            if (NativeMethods.GetSystemPowerStatus(out var s))
            {
                if (s.BatteryFlag == 255) return (false, -1, false);
                if ((s.BatteryFlag & 128) != 0) return (false, 0, false);
                if (s.BatteryLifePercent > 100) return (false, -1, false);
                return (true, Math.Clamp((int)s.BatteryLifePercent, 0, 100), (s.BatteryFlag & 8) != 0);
            }
        }
        catch
        {
        }

        return (false, -1, false);
    }
}
