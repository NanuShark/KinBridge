using System.Runtime.InteropServices;

namespace KinBar.Core.Interop;

public readonly record struct MonitorBounds(
    IntPtr Handle,
    string DeviceName,
    bool IsPrimary,
    NativeMethods.RECT MonitorRect,
    NativeMethods.RECT WorkRect);

/// <summary>
/// Documented DWM acrylic glass and multi-monitor helpers.
/// Gracefully falls back on older Windows builds without throwing.
/// </summary>
public static class DwmGlassHelper
{
    public static void ConfigureToolWindow(IntPtr hwnd, bool noActivate = false)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        // Hide from Alt+Tab / Windows taskbar
        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        if (noActivate)
        {
            exStyle |= NativeMethods.WS_EX_NOACTIVATE;
        }
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_FRAMECHANGED);

    }

    public static bool ApplyAcrylicCapsuleChrome(IntPtr hwnd, bool useRoundedCorners = true, bool noActivate = false, uint acrylicTintAbgr = 0x06101B2B)
    {
        if (hwnd == IntPtr.Zero) return false;
        ConfigureToolWindow(hwnd, noActivate);
        try
        {
            int darkMode = 1;
            _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            if (useRoundedCorners)
            {
                int corner = NativeMethods.DWMWCP_ROUND;
                _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            }

            // Disable DWM outer border so our crisp 1px top rim light & Constellation edge-pulse shine cleanly
            uint borderNone = NativeMethods.DWMWA_COLOR_NONE;
            _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref borderNone, sizeof(uint));

            // Extend the glass frame across the entire client area (required so WPF shows live DWM blur).
            var margins = new NativeMethods.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            _ = NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref margins);

            // Pure live glass blur without Windows 11's milky acrylic luminosity veil;
            // WPF's Kin.SurfaceBrush controls the exact tint cleanly from near-0% to 100%.
            var accent = new NativeMethods.ACCENT_POLICY
            {
                AccentState = NativeMethods.ACCENT_ENABLE_BLURBEHIND,
                AccentFlags = 0,
                GradientColor = 0
            };

            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new NativeMethods.WINDOWCOMPOSITIONATTRIBDATA
                {
                    Attribute = NativeMethods.WCA_ACCENT_POLICY,
                    Data = ptr,
                    SizeOfData = size
                };
                if (NativeMethods.SetWindowCompositionAttribute(hwnd, ref data) != 0)
                {
                    return true;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }

            // Fallback to Windows 11 system backdrop attribute.
            int backdrop = NativeMethods.DWMSBT_TRANSIENTWINDOW;
            int hr = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            return hr == 0;
        }
        catch
        {
            return false;
        }
    }

    public static void UpdateAcrylicTint(IntPtr hwnd, uint acrylicTintAbgr)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            bool sheer = (acrylicTintAbgr >> 24) <= 0x18;
            var accent = new NativeMethods.ACCENT_POLICY
            {
                AccentState = sheer ? NativeMethods.ACCENT_ENABLE_BLURBEHIND : NativeMethods.ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = sheer ? 0 : 2,
                GradientColor = sheer ? 0 : acrylicTintAbgr
            };

            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new NativeMethods.WINDOWCOMPOSITIONATTRIBDATA
                {
                    Attribute = NativeMethods.WCA_ACCENT_POLICY,
                    Data = ptr,
                    SizeOfData = size
                };
                _ = NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch
        {
        }
    }

    public static void MakeClickThrough(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public static IReadOnlyList<MonitorBounds> GetMonitors()
    {
        var list = new List<MonitorBounds>();
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
        {
            var info = new NativeMethods.MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
            };

            if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
            {
                list.Add(new MonitorBounds(
                    hMonitor,
                    info.szDevice,
                    (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0,
                    info.rcMonitor,
                    info.rcWork));
            }

            return true;
        }, IntPtr.Zero);

        return list;
    }

    public static MonitorBounds GetPrimaryMonitor() => SelectDisplay(GetMonitors(), null);

    public static MonitorBounds ForAnchor(NativeMethods.RECT rect)
    {
        var monitors = GetMonitors();
        int x = rect.Left + rect.Width / 2, y = rect.Top + rect.Height / 2;
        foreach (var monitor in monitors)
        {
            var bounds = monitor.MonitorRect;
            if (x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom)
                return monitor;
        }
        return SelectDisplay(monitors, null);
    }

    public static MonitorBounds SelectDisplay(IReadOnlyList<MonitorBounds> monitors, string? preferred)
    {
        if (!string.IsNullOrEmpty(preferred))
        {
            foreach (var monitor in monitors)
                if (string.Equals(monitor.DeviceName, preferred, StringComparison.OrdinalIgnoreCase)) return monitor;
        }
        foreach (MonitorBounds monitor in monitors)
        {
            if (monitor.IsPrimary)
            {
                return monitor;
            }
        }

        return monitors.Count > 0
            ? monitors[0]
            : new MonitorBounds(
                IntPtr.Zero,
                "PRIMARY",
                true,
                new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
                new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1032 });
    }
}
