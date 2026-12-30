using System.Runtime.InteropServices;

namespace KinBridge;

public static class SystemPowerProfile
{
    public static double GetTotalMemoryGb()
    {
        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0) return 0;
            return status.ullTotalPhys / (1024d * 1024d * 1024d);
        }
        catch
        {
            return 0;
        }
    }

    public static bool IsLowRamDevice() => GetTotalMemoryGb() is > 0 and <= 4.5;

    public static (bool HasBattery, bool OnBattery, bool WindowsBatterySaver) ReadPowerState()
    {
        try
        {
            if (!GetSystemPowerStatus(out var s))
                return (false, false, false);

            bool hasBattery = s.BatteryFlag != 255 && (s.BatteryFlag & 128) == 0;
            bool onBattery = hasBattery && s.ACLineStatus == 0;
            bool windowsSaver = s.SystemStatusFlag == 1;
            return (hasBattery, onBattery, windowsSaver);
        }
        catch
        {
            return (false, false, false);
        }
    }

    public static bool IsBatterySaverActive(KinPowerModeState? state)
    {
        if (state?.BatterySaverForced == true) return true;
        if (state?.BatterySaverAuto != false)
        {
            var (_, onBattery, windowsSaver) = ReadPowerState();
            return onBattery || windowsSaver;
        }
        return false;
    }

    public static bool IsLowRamActive(KinPowerModeState? state)
    {
        if (state is { LowRamExplicit: true }) return state.LowRamMode;
        return state?.LowRamMode == true || IsLowRamDevice();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
}
