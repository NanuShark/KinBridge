using System.Runtime.InteropServices;

namespace KinBar.Core.Services;

/// <summary>
/// Documented powrprof.dll laptop screen brightness controller.
/// Automatically reports IsSupported=false on desktops without a battery/brightness policy.
/// </summary>
public static class ScreenBrightnessService
{
    private static readonly Guid VideoSubgroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid VideoBrightness = new("aded5e82-b909-4619-9949-f5d71dac0bcb");

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid powerSettingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid powerSettingGuid, out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid powerSettingGuid, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid powerSettingGuid, uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static bool? _isSupported;

    public static bool IsSupported
    {
        get
        {
            if (_isSupported.HasValue) return _isSupported.Value;
            try
            {
                bool hasBattery = WindowsQuickControlsService.ReadPowerStatus().HasBattery;
                _isSupported = hasBattery && GetBrightness().HasValue;
            }
            catch
            {
                _isSupported = false;
            }
            return _isSupported.Value;
        }
    }

    public static int? GetBrightness()
    {
        IntPtr schemePtr = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out schemePtr) != 0 || schemePtr == IntPtr.Zero)
                return null;
            Guid scheme = Marshal.PtrToStructure<Guid>(schemePtr);
            Guid subgroup = VideoSubgroup;
            Guid setting = VideoBrightness;

            uint value;
            bool onBattery = GetSystemPowerStatus(out var pwr) && pwr.ACLineStatus == 0;
            uint status = onBattery
                ? PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value)
                : PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value);
            if (status != 0)
            {
                status = onBattery
                    ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value)
                    : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value);
            }

            if (status != 0) return null;
            return (int)Math.Clamp(value, 0u, 100u);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (schemePtr != IntPtr.Zero) LocalFree(schemePtr);
        }
    }

    public static bool SetBrightness(int percent)
    {
        IntPtr schemePtr = IntPtr.Zero;
        try
        {
            uint clamped = (uint)Math.Clamp(percent, 0, 100);
            if (PowerGetActiveScheme(IntPtr.Zero, out schemePtr) != 0 || schemePtr == IntPtr.Zero)
                return false;
            Guid scheme = Marshal.PtrToStructure<Guid>(schemePtr);
            Guid subgroup = VideoSubgroup;
            Guid setting = VideoBrightness;

            uint ac = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, clamped);
            uint dc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, clamped);
            if (ac != 0 && dc != 0) return false;
            return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (schemePtr != IntPtr.Zero) LocalFree(schemePtr);
        }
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

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
}
