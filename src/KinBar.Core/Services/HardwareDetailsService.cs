using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using Microsoft.Win32;

namespace KinBar.Core.Services;

/// <summary>
/// Rich hardware diagnostics provider sampled ONLY while the System hover card is open.
/// Strictly AV-friendly: uses documented registry keys, DriveInfo, GlobalMemoryStatusEx, and PDH counters.
/// Zero ring-0 kernel drivers and ~0% idle CPU when hover card is closed.
/// </summary>
public sealed class HardwareDetailsService : IDisposable
{
    private readonly SystemStatusService _telemetry;
    private readonly HardwareTemperatureService _temps = new();
    private string _cpuName = "Processor";
    private int _logicalCores = Environment.ProcessorCount;
    private List<(string Name, double TotalVramGb)> _staticGpus = [];

    public SystemStatusService Telemetry => _telemetry;

    public HardwareDetailsService(SystemStatusService telemetry)
    {
        _telemetry = telemetry;
        LoadStaticSpecs();
    }

    public HardwareDetailsSnapshot SampleDetailedSnapshot()
    {
        var latest = _telemetry.LatestSnapshot;

        double memPct = latest?.MemoryPercent ?? 0;
        double memUsed = latest?.MemoryUsedGb ?? 0;
        double memTotal = latest?.MemoryTotalGb ?? 0;
        if (memTotal <= 0.1)
        {
            var mem = new NativeMethods.MEMORYSTATUSEX
            {
                dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
            };
            if (NativeMethods.GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
            {
                memTotal = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                double avail = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
                memUsed = Math.Max(0, memTotal - avail);
                memPct = mem.dwMemoryLoad;
            }
        }

        var gpus = _staticGpus.Select(g => new GpuInfoItem(g.Name, g.TotalVramGb, null, null)).ToList();

        (string nicName, string ip, bool connected) = GetActiveNetworkInfo();
        double? cpuTemp = _temps.GetCpuTemperatureC();
        double? gpuTemp = _temps.GetGpuTemperatureC();
        var baseDrives = latest?.Drives is { Count: > 0 } cached ? cached : SampleDrives();
        var drivesWithTemps = baseDrives
            .Select(d => d with { TemperatureC = _temps.GetDriveTemperatureC(d.Name) })
            .ToList();

        return new HardwareDetailsSnapshot
        {
            Timestamp = DateTime.Now,
            CpuName = _cpuName,
            LogicalCores = _logicalCores,
            CpuUtilizationPercent = latest?.CpuPercent ?? 0,
            CpuTemperatureDisplay = cpuTemp.HasValue ? $"{cpuTemp.Value:0}°C" : "Unavailable",
            CpuTemperatureC = cpuTemp,
            GpuTemperatureC = gpuTemp,
            RamUsedGb = memUsed,
            RamAvailableGb = Math.Max(0, memTotal - memUsed),
            RamTotalGb = memTotal,
            RamPercent = memPct,
            Gpus = gpus,
            Drives = drivesWithTemps,
            NetworkAdapterName = nicName,
            PrimaryIpAddress = ip,
            IsNetworkConnected = connected,
            NetDownloadKBps = latest?.NetDownloadKBps ?? 0,
            NetUploadKBps = latest?.NetUploadKBps ?? 0
        };
    }

    private void LoadStaticSpecs()
    {
        try
        {
            using RegistryKey? cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (cpuKey?.GetValue("ProcessorNameString") is string cpuStr && !string.IsNullOrWhiteSpace(cpuStr))
            {
                _cpuName = CleanSpaces(cpuStr);
            }
        }
        catch
        {
        }

        _logicalCores = Environment.ProcessorCount;

        try
        {
            const string displayClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002b10318}";
            using RegistryKey? displayClass = Registry.LocalMachine.OpenSubKey(displayClassPath);
            if (displayClass is not null)
            {
                foreach (string subName in displayClass.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !int.TryParse(subName, out _))
                    {
                        continue;
                    }

                    using RegistryKey? gpuKey = displayClass.OpenSubKey(subName);
                    if (gpuKey?.GetValue("DriverDesc") is not string desc || string.IsNullOrWhiteSpace(desc))
                    {
                        continue;
                    }

                    // Skip virtual basic display driver if real GPUs exist
                    if (desc.Contains("Basic Display", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    double vramGb = ReadVramGb(gpuKey);
                    _staticGpus.Add((desc.Trim(), vramGb));
                }
            }
        }
        catch
        {
        }

        if (_staticGpus.Count == 0)
        {
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++)
            {
                if ((device.Flags & 1) != 0 && !string.IsNullOrWhiteSpace(device.Description) &&
                    !_staticGpus.Any(g => g.Name == device.Description))
                    _staticGpus.Add((device.Description, 0));
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? name, uint index, ref DisplayDevice device, uint flags);

    private static double ReadVramGb(RegistryKey gpuKey)
    {
        object? qw = gpuKey.GetValue("HardwareInformation.qwMemorySize");
        if (qw is long l && l > 0)
        {
            return l / (1024.0 * 1024.0 * 1024.0);
        }
        if (qw is byte[] bytes && bytes.Length >= 8)
        {
            ulong u = BitConverter.ToUInt64(bytes, 0);
            if (u > 0) return u / (1024.0 * 1024.0 * 1024.0);
        }

        object? mem = gpuKey.GetValue("HardwareInformation.MemorySize");
        if (mem is int i && i > 0)
        {
            return (uint)i / (1024.0 * 1024.0 * 1024.0);
        }
        if (mem is byte[] b && b.Length >= 4)
        {
            uint u = BitConverter.ToUInt32(b, 0);
            if (u > 0) return u / (1024.0 * 1024.0 * 1024.0);
        }

        return 0;
    }

    private static readonly object DriveLock = new();
    private static IReadOnlyList<DriveHealthItem> _drives = [];
    private static long _nextDriveRead;

    public static IReadOnlyList<DriveHealthItem> SampleDrives()
    {
        lock (DriveLock)
        {
            if (Environment.TickCount64 < _nextDriveRead) return _drives;
            _nextDriveRead = Environment.TickCount64 + 15000;
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return _drives; }
            var result = new List<DriveHealthItem>();
            const double gib = 1024d * 1024 * 1024;
            foreach (var drive in drives.OrderBy(d => d.Name))
            {
                try
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    double total = drive.TotalSize / gib;
                    if (total <= 0) continue;
                    double free = Math.Clamp(drive.TotalFreeSpace / gib, 0, total);
                    string label = "";
                    try { label = drive.VolumeLabel.Trim(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    result.Add(new(drive.Name.TrimEnd('\\'), label.Length == 0 ? "Local disk" : label,
                        total - free, total, 100 * (total - free) / total, free));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A locked or disconnected volume must not hide the remaining drives.
                }
            }
            return _drives = result.AsReadOnly();
        }
    }

    private static (string Name, string Ip, bool Connected) GetActiveNetworkInfo()
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var props = nic.GetIPProperties();
                if (props.GatewayAddresses.Count == 0)
                {
                    continue;
                }

                foreach (var addr in props.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        return (nic.Name, addr.Address.ToString(), true);
                    }
                }
            }
        }
        catch
        {
        }

        return ("No active adapter", "Offline", false);
    }

    private static string CleanSpaces(string input)
    {
        var parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts);
    }

    public void Dispose() => _temps.Dispose(); // The shared telemetry service owns the PDH counters.
}
