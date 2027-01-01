using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Security;
using System.Text;
using KinBar.Core.Interop;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace KinBar.Core.Services;

public sealed record WifiNetworkInfo(
    string Ssid,
    int SignalPercent,
    bool IsSecured,
    bool IsConnected,
    bool IsSaved);

public sealed record BluetoothDeviceInfo(
    string Id,
    string Name,
    bool IsConnected,
    bool IsPaired,
    string Category,
    bool IsLowEnergy,
    int? BatteryPercent = null);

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

    public static Task<List<WifiNetworkInfo>> GetWifiNetworksAsync() => Task.Run(() =>
    {
        var results = new List<WifiNetworkInfo>();
        try
        {
            string ifaceOut = RunNetsh("wlan show interfaces");
            string? connectedSsid = null;
            int connectedSignal = 0;
            foreach (string raw in ifaceOut.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) &&
                    !line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon >= 0)
                    {
                        string val = line[(colon + 1)..].Trim();
                        if (!string.IsNullOrEmpty(val)) connectedSsid = val;
                    }
                }
                else if (line.StartsWith("Signal", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon >= 0)
                    {
                        string num = line[(colon + 1)..].Trim().TrimEnd('%');
                        if (int.TryParse(num, out int s)) connectedSignal = Math.Clamp(s, 0, 100);
                    }
                }
            }

            var savedProfiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string profilesOut = RunNetsh("wlan show profiles");
            foreach (string raw in profilesOut.Split('\n'))
            {
                string line = raw.Trim();
                int idx = line.IndexOf(':');
                if (idx > 0 && line.Contains("Profile", StringComparison.OrdinalIgnoreCase))
                {
                    string name = line[(idx + 1)..].Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                        savedProfiles.Add(name);
                }
            }

            var map = new Dictionary<string, WifiNetworkInfo>(StringComparer.OrdinalIgnoreCase);
            string netOut = RunNetsh("wlan show networks mode=bssid");
            string? curSsid = null;
            bool curSecured = false;
            int curSignal = 0;

            void FlushCurrent()
            {
                if (string.IsNullOrWhiteSpace(curSsid)) return;
                bool isConn = connectedSsid is not null && string.Equals(curSsid, connectedSsid, StringComparison.OrdinalIgnoreCase);
                bool isSaved = savedProfiles.Contains(curSsid);
                int sig = isConn && connectedSignal > curSignal ? connectedSignal : curSignal;
                if (!map.TryGetValue(curSsid, out var existing) || sig > existing.SignalPercent)
                {
                    map[curSsid] = new WifiNetworkInfo(curSsid, sig, curSecured || existing?.IsSecured == true, isConn, isSaved);
                }
            }

            foreach (string raw in netOut.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase))
                {
                    FlushCurrent();
                    int colon = line.IndexOf(':');
                    curSsid = colon >= 0 ? line[(colon + 1)..].Trim() : null;
                    curSecured = false;
                    curSignal = 0;
                }
                else if (line.StartsWith("Authentication", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon >= 0)
                    {
                        string auth = line[(colon + 1)..].Trim();
                        if (!auth.Contains("Open", StringComparison.OrdinalIgnoreCase))
                            curSecured = true;
                    }
                }
                else if (line.StartsWith("Signal", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon >= 0)
                    {
                        string num = line[(colon + 1)..].Trim().TrimEnd('%');
                        if (int.TryParse(num, out int s) && s > curSignal)
                            curSignal = Math.Clamp(s, 0, 100);
                    }
                }
            }
            FlushCurrent();

            if (!string.IsNullOrWhiteSpace(connectedSsid) && !map.ContainsKey(connectedSsid))
            {
                map[connectedSsid] = new WifiNetworkInfo(
                    connectedSsid, connectedSignal, true, true, savedProfiles.Contains(connectedSsid));
            }

            results = map.Values
                .OrderByDescending(n => n.IsConnected)
                .ThenByDescending(n => n.IsSaved)
                .ThenByDescending(n => n.SignalPercent)
                .ThenBy(n => n.Ssid, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { }
        return results;
    });

    public static Task<(bool Ok, string Message)> ConnectWifiAsync(string ssid, string? password = null, bool isOpenUnsaved = false) => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(ssid))
            return (false, "Invalid network name.");
        string? tmpFile = null;
        try
        {
            if (!string.IsNullOrEmpty(password) || isOpenUnsaved)
            {
                string escSsid = SecurityElement.Escape(ssid) ?? ssid;
                string hexSsid = Convert.ToHexString(Encoding.UTF8.GetBytes(ssid));
                string authXml = isOpenUnsaved && string.IsNullOrEmpty(password)
                    ? "<MSM><security><authEncryption><authentication>open</authentication><encryption>none</encryption><useOneX>false</useOneX></authEncryption></security></MSM>"
                    : $"<MSM><security><authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption><sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{SecurityElement.Escape(password)}</keyMaterial></sharedKey></security></MSM>";
                string xml = $"""
                    <?xml version="1.0"?>
                    <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
                      <name>{escSsid}</name>
                      <SSIDConfig><SSID><hex>{hexSsid}</hex><name>{escSsid}</name></SSID></SSIDConfig>
                      <connectionType>ESS</connectionType>
                      <connectionMode>auto</connectionMode>
                      {authXml}
                    </WLANProfile>
                    """;
                tmpFile = Path.Combine(Path.GetTempPath(), $"kinbar-wlan-{Guid.NewGuid():N}.xml");
                File.WriteAllText(tmpFile, xml, Encoding.UTF8);
                try
                {
                    var fi = new FileInfo(tmpFile);
                    var sec = fi.GetAccessControl();
                    sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                    var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                    if (user is not null)
                        sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                            user,
                            System.Security.AccessControl.FileSystemRights.FullControl,
                            System.Security.AccessControl.AccessControlType.Allow));
                    fi.SetAccessControl(sec);
                }
                catch { }
                string addOut = RunNetshArgs("wlan", "add", "profile", $"filename={tmpFile}", "user=current");
                if (addOut.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                    addOut.Contains("invalid", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "Could not save Wi-Fi profile.");
                }
            }

            string connOut = RunNetshArgs("wlan", "connect", $"name={ssid}", $"ssid={ssid}");
            if (connOut.Contains("completed successfully", StringComparison.OrdinalIgnoreCase))
                return (true, $"Connecting to {ssid}…");
            if (connOut.Contains("not available", StringComparison.OrdinalIgnoreCase))
                return (false, "Network is no longer in range.");
            if (connOut.Contains("no profile", StringComparison.OrdinalIgnoreCase))
                return (false, "Password required to connect.");
            return (false, string.IsNullOrWhiteSpace(connOut) ? "Connection failed." : connOut.Split('\n')[0].Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            if (tmpFile is not null)
            {
                try { File.Delete(tmpFile); } catch { }
            }
        }
    });

    public static Task<bool> DisconnectWifiAsync() => Task.Run(() =>
    {
        try
        {
            string output = RunNetsh("wlan disconnect");
            return output.Contains("completed successfully", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    });

    private static string RunNetshArgs(params string[] arguments)
    {
        var psi = new ProcessStartInfo("netsh.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in arguments) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi);
        if (proc is null) return string.Empty;
        string output = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(3000);
        return output;
    }

    private static string RunNetsh(string args)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo("netsh.exe", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = false,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        if (!proc.Start()) return string.Empty;
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(3000);
        try { if (!proc.HasExited) proc.Kill(); } catch { }
        return stdout;
    }

    private const string BluetoothBatteryPropertyKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    internal static int? ParseBatteryPercent(object? raw)
    {
        if (raw is null) return null;
        int? parsed = raw switch
        {
            byte b => b,
            sbyte sb => sb,
            short s => s,
            ushort us => us,
            int i => i,
            uint ui when ui <= 100 => (int)ui,
            long l when l is >= 0 and <= 100 => (int)l,
            ulong ul when ul <= 100 => (int)ul,
            string str when int.TryParse(str, out int n) => n,
            _ => null
        };
        return parsed is >= 0 and <= 100 ? parsed : null;
    }

    public static async Task<List<BluetoothDeviceInfo>> GetBluetoothDevicesAsync(bool includeUnpaired = false)
    {
        string[] props = ["System.Devices.Aep.IsConnected", "System.Devices.Aep.Category", BluetoothBatteryPropertyKey];
        var byName = new Dictionary<string, BluetoothDeviceInfo>(StringComparer.OrdinalIgnoreCase);

        static string Classify(DeviceInformation info)
        {
            string name = info.Name ?? string.Empty;
            if (info.Properties.TryGetValue("System.Devices.Aep.Category", out object? catObj) &&
                catObj is string[] cats)
            {
                string joined = string.Join(" ", cats);
                if (joined.Contains("Audio", StringComparison.OrdinalIgnoreCase)) return "Audio";
                if (joined.Contains("Input", StringComparison.OrdinalIgnoreCase) ||
                    joined.Contains("Keyboard", StringComparison.OrdinalIgnoreCase) ||
                    joined.Contains("Mouse", StringComparison.OrdinalIgnoreCase)) return "Input";
                if (joined.Contains("Phone", StringComparison.OrdinalIgnoreCase)) return "Phone";
            }
            if (name.Contains("Headphone", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("AirPod", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Bud", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Speaker", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Audio", StringComparison.OrdinalIgnoreCase)) return "Audio";
            if (name.Contains("Keyboard", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Mouse", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Controller", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Xbox", StringComparison.OrdinalIgnoreCase)) return "Input";
            if (name.Contains("Phone", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("iPhone", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Galaxy", StringComparison.OrdinalIgnoreCase)) return "Phone";
            return "Device";
        }

        void AddDevices(DeviceInformationCollection? collection, bool isPaired, bool isLe)
        {
            if (collection is null) return;
            foreach (var info in collection)
            {
                if (string.IsNullOrWhiteSpace(info.Name)) continue;
                bool connected = info.Properties.TryGetValue("System.Devices.Aep.IsConnected", out object? cObj) &&
                                 cObj is bool b && b;
                int? battery = info.Properties.TryGetValue(BluetoothBatteryPropertyKey, out object? bObj)
                    ? ParseBatteryPercent(bObj)
                    : null;
                var candidate = new BluetoothDeviceInfo(info.Id, info.Name.Trim(), connected, isPaired, Classify(info), isLe, battery);
                if (!byName.TryGetValue(candidate.Name, out var existing))
                {
                    byName[candidate.Name] = candidate;
                }
                else
                {
                    bool replace = (candidate.IsConnected && !existing.IsConnected) ||
                        (!existing.IsConnected && candidate.IsPaired && !existing.IsPaired) ||
                        (!existing.IsConnected && existing.IsPaired == candidate.IsPaired && !candidate.IsLowEnergy && existing.IsLowEnergy);
                    if (replace)
                    {
                        byName[candidate.Name] = candidate.BatteryPercent.HasValue
                            ? candidate
                            : candidate with { BatteryPercent = existing.BatteryPercent };
                    }
                    else if (!existing.BatteryPercent.HasValue && candidate.BatteryPercent.HasValue)
                    {
                        byName[candidate.Name] = existing with { BatteryPercent = candidate.BatteryPercent };
                    }
                }
            }
        }

        try
        {
            AddDevices(await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true), props).AsTask().WaitAsync(TimeSpan.FromSeconds(3)), isPaired: true, isLe: false);
        }
        catch { }
        try
        {
            AddDevices(await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), props).AsTask().WaitAsync(TimeSpan.FromSeconds(3)), isPaired: true, isLe: true);
        }
        catch { }

        if (includeUnpaired)
        {
            try
            {
                AddDevices(await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(false), props).AsTask().WaitAsync(TimeSpan.FromSeconds(4)), isPaired: false, isLe: false);
            }
            catch { }
            try
            {
                AddDevices(await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(false), props).AsTask().WaitAsync(TimeSpan.FromSeconds(4)), isPaired: false, isLe: true);
            }
            catch { }
        }

        return byName.Values
            .OrderByDescending(d => d.IsConnected)
            .ThenByDescending(d => d.IsPaired)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static async Task<(bool Ok, string Message)> ConnectBluetoothDeviceAsync(BluetoothDeviceInfo device)
    {
        try
        {
            if (!device.IsPaired)
            {
                var info = await DeviceInformation.CreateFromIdAsync(device.Id);
                if (info is null) return (false, "Device not found.");
                var pair = await info.Pairing.PairAsync();
                return pair.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired
                    ? (true, $"Paired with {device.Name}")
                    : (false, "Could not pair device.");
            }

            if (device.IsLowEnergy)
            {
                using var le = await BluetoothLEDevice.FromIdAsync(device.Id);
                if (le is null) return (false, "Device unavailable.");
                var gatt = await le.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                return gatt.Status == Windows.Devices.Bluetooth.GenericAttributeProfile.GattCommunicationStatus.Success
                    ? (true, $"Connected to {device.Name}")
                    : (false, "Turn on device to connect.");
            }
            else
            {
                using var bt = await BluetoothDevice.FromIdAsync(device.Id);
                if (bt is null) return (false, "Device unavailable.");
                var rf = await bt.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
                return rf.Services.Count > 0 || bt.ConnectionStatus == BluetoothConnectionStatus.Connected
                    ? (true, $"Connected to {device.Name}")
                    : (false, "Turn on device or open Bluetooth settings.");
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
