using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace KinDeck.App.Services;

/// <summary>
/// Win32 DWM glass chrome, desktop-host ownership &amp; HWND_BOTTOM pinning, cached shell icon extraction, clamping, and launch helpers.
/// </summary>
public static class DesktopLayerHelper
{
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_HWNDPARENT = -8;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int WM_MOVING = 0x0216;
    private const int WM_EXITSIZEMOVE = 0x0232;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    [Flags]
    public enum SnapEdges
    {
        None = 0,
        Left = 1,
        Top = 2,
        Right = 4,
        Bottom = 8
    }

    public readonly record struct SnapState(
        SnapEdges ScreenEdges,
        SnapEdges SiblingEdges,
        bool IsDragging,
        IntPtr SnappedSiblingHwnd = default,
        SnapEdges SiblingMirrorEdges = SnapEdges.None);

    private sealed class SnapRegistration
    {
        public required Func<IEnumerable<IntPtr>> GetSiblingHwnds { get; init; }
        public required Action<SnapState> OnSnapChanged { get; init; }
        public SnapState LastState { get; set; }
    }

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const int MaxIconCacheEntries = 1000;
    private const double MinVisibleHeaderWidth = 64;
    private const double MinVisibleHeaderHeight = 24;
    private const double HeaderStripHeight = 38;

    private static readonly ConcurrentDictionary<string, BitmapSource> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<IntPtr, bool> AttachedHooks = new();
    private static readonly ConcurrentDictionary<IntPtr, SnapRegistration> SnapHandlers = new();
    private static readonly ConcurrentDictionary<IntPtr, bool> PeekModeWindows = new();

    public static void SetCorners(IntPtr hwnd, bool rounded)
    {
        if (hwnd == IntPtr.Zero) return;
        int corner = rounded ? DWMWCP_ROUND : 1; // DWMWCP_DONOTROUND
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
    }

    public static void ConfigureDesktopToolWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            exStyle |= WS_EX_TOOLWINDOW;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
            SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        catch { }
    }

    public static bool ApplyGlassChrome(IntPtr hwnd, uint tintAbgr = 0x08101B2Bu, bool rounded = true)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            exStyle |= WS_EX_TOOLWINDOW;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
            SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);

            int dark = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            SetCorners(hwnd, rounded);

            uint noBorder = DWMWA_COLOR_NONE;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));

            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            return SetAccent(hwnd, tintAbgr);
        }
        catch
        {
            return false;
        }
    }

    public static void UpdateGlassTint(IntPtr hwnd, uint tintAbgr)
    {
        if (hwnd == IntPtr.Zero) return;
        try { _ = SetAccent(hwnd, tintAbgr); } catch { }
    }

    private static bool SetAccent(IntPtr hwnd, uint tintAbgr)
    {
        bool sheer = (tintAbgr >> 24) <= 0x18;
        var accent = new ACCENT_POLICY
        {
            AccentState = sheer ? ACCENT_ENABLE_BLURBEHIND : ACCENT_ENABLE_ACRYLICBLURBEHIND,
            AccentFlags = sheer ? 0 : 2,
            GradientColor = sheer ? 0 : tintAbgr
        };

        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size
            };
            return SetWindowCompositionAttribute(hwnd, ref data) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    public static IntPtr FindDesktopHostHwnd()
    {
        try
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                return progman;

            IntPtr workerWithIcons = IntPtr.Zero;
            EnumWindows((topLevel, _) =>
            {
                if (FindWindowEx(topLevel, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                {
                    workerWithIcons = topLevel;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            return workerWithIcons != IntPtr.Zero ? workerWithIcons : progman;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    public static void AttachToDesktopLayer(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        IntPtr desktopHost = FindDesktopHostHwnd();
        if (desktopHost != IntPtr.Zero)
            SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, desktopHost);

        if (AttachedHooks.TryAdd(hwnd, true))
        {
            var source = HwndSource.FromHwnd(hwnd);
            if (source is not null)
                source.AddHook(DesktopBottomWndProc);
            else
                AttachedHooks.TryRemove(hwnd, out _);
        }

        SendToDesktopBottom(hwnd);
    }

    public static void RefreshDesktopAttachment(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        IntPtr currentOwner = GetWindowLongPtr(hwnd, GWLP_HWNDPARENT);
        IntPtr desktopHost = FindDesktopHostHwnd();
        if (desktopHost != IntPtr.Zero && (currentOwner == IntPtr.Zero || !IsWindow(currentOwner) || currentOwner != desktopHost))
            SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, desktopHost);

        SendToDesktopBottom(hwnd);
    }

    public static void RegisterSnapHandler(
        IntPtr hwnd,
        Func<IEnumerable<IntPtr>> getSiblingHwnds,
        Action<SnapState> onSnapChanged)
    {
        if (hwnd == IntPtr.Zero) return;
        SnapHandlers[hwnd] = new SnapRegistration
        {
            GetSiblingHwnds = getSiblingHwnds,
            OnSnapChanged = onSnapChanged
        };
    }

    public static void UnregisterSnapHandler(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        SnapHandlers.TryRemove(hwnd, out _);
    }

    public static void SetPeekMode(IntPtr hwnd, bool peeking)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            if (peeking)
            {
                PeekModeWindows[hwnd] = true;
                SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            }
            else
            {
                PeekModeWindows.TryRemove(hwnd, out _);
                SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                RefreshDesktopAttachment(hwnd);
            }
        }
        catch { }
    }

    public static void DetachFromDesktopLayer(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            PeekModeWindows.TryRemove(hwnd, out _);
            UnregisterSnapHandler(hwnd);
            if (AttachedHooks.TryRemove(hwnd, out _))
            {
                var source = HwndSource.FromHwnd(hwnd);
                source?.RemoveHook(DesktopBottomWndProc);
            }
            SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        }
        catch { }
    }

    public static void SendToDesktopBottom(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private static Point TransformFromDevice(IntPtr hwnd, double x, double y)
    {
        if (hwnd != IntPtr.Zero)
        {
            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget is { } target)
                return target.TransformFromDevice.Transform(new Point(x, y));
        }

        double scale = 96.0 / GetDpiSafe(hwnd);
        return new Point(x * scale, y * scale);
    }

    public static Rect TransformRectFromDevice(IntPtr hwnd, Int32Rect physicalRect)
    {
        Point topLeft = TransformFromDevice(hwnd, physicalRect.X, physicalRect.Y);
        Point bottomRight = TransformFromDevice(hwnd, physicalRect.X + physicalRect.Width, physicalRect.Y + physicalRect.Height);
        return new Rect(topLeft, bottomRight);
    }

    public static Point GetCursorPositionDips(IntPtr hwnd)
    {
        try
        {
            if (GetCursorPos(out POINT pt))
                return TransformFromDevice(hwnd, pt.X, pt.Y);
        }
        catch { }
        return default;
    }

    public static bool TryGetMonitorWorkAreaDips(IntPtr hwnd, out Rect workAreaDips)
    {
        workAreaDips = Rect.Empty;
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            if (!GetWindowRect(hwnd, out RECT rc)) return false;
            IntPtr hMon = MonitorFromRect(ref rc, MONITOR_DEFAULTTONEAREST);
            if (hMon == IntPtr.Zero) return false;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMon, ref mi)) return false;
            Point topLeft = TransformFromDevice(hwnd, mi.rcWork.Left, mi.rcWork.Top);
            Point bottomRight = TransformFromDevice(hwnd, mi.rcWork.Right, mi.rcWork.Bottom);
            workAreaDips = new Rect(topLeft, bottomRight);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static uint GetDpiSafe(IntPtr hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi : 96u;
        }
        catch
        {
            return 96u;
        }
    }

    private static int ScalePx(IntPtr hwnd, int basePx) =>
        (int)Math.Round(basePx * (GetDpiSafe(hwnd) / 96.0));

    private static IntPtr DesktopBottomWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING && lParam != IntPtr.Zero)
        {
            if (!PeekModeWindows.ContainsKey(hwnd))
            {
                var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                if ((wp.flags & SWP_NOZORDER) == 0 && wp.hwndInsertAfter != HWND_BOTTOM)
                {
                    wp.hwndInsertAfter = HWND_BOTTOM;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
        }
        else if (msg == WM_MOVING && lParam != IntPtr.Zero && SnapHandlers.TryGetValue(hwnd, out var reg))
        {
            HandleMovingSnap(hwnd, lParam, reg);
        }
        else if (msg == WM_EXITSIZEMOVE && SnapHandlers.TryGetValue(hwnd, out var exitReg))
        {
            var settled = new SnapState(exitReg.LastState.ScreenEdges, exitReg.LastState.SiblingEdges, IsDragging: false);
            exitReg.LastState = settled;
            exitReg.OnSnapChanged(settled);
        }
        return IntPtr.Zero;
    }

    public static bool GetCursorPosPhysical(out int x, out int y)
    {
        if (GetCursorPos(out var pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }
        x = y = 0;
        return false;
    }

    public static bool GetWindowRectPhysical(IntPtr hwnd, out RECT rect)
    {
        rect = default;
        return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out rect);
    }

    public static void MoveWindowPhysical(IntPtr hwnd, int x, int y, bool topmost)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, topmost ? HWND_TOPMOST : HWND_BOTTOM, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static bool IsWindowOccludedByForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == hwnd || !IsWindowVisible(fg) || IsIconic(fg))
                return false;

            string cls = GetWindowClassName(fg);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "ForegroundStaging")
                return false;

            if (!GetWindowRect(hwnd, out RECT me) || !GetWindowRect(fg, out RECT cover))
                return false;

            return cover.Left <= me.Left && cover.Top <= me.Top &&
                   cover.Right >= me.Right && cover.Bottom >= me.Bottom;
        }
        catch
        {
            return false;
        }
    }

    public static (RECT Snapped, SnapState State) ComputeSnappedBounds(
        IntPtr hwnd,
        RECT rawRect,
        IEnumerable<IntPtr> siblingHwnds,
        bool bypassSnap = false)
    {
        RECT rc = rawRect;
        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;

        int snapPx = ScalePx(hwnd, 10);
        int siblingGapPx = ScalePx(hwnd, 8);

        SnapEdges screenEdges = SnapEdges.None;
        SnapEdges siblingEdges = SnapEdges.None;
        IntPtr snappedSibling = IntPtr.Zero;
        SnapEdges siblingMirrorEdges = SnapEdges.None;

        IntPtr hMon = MonitorFromRect(ref rc, MONITOR_DEFAULTTONEAREST);
        if (hMon != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                RECT work = mi.rcWork;
                int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
                int vRight = vLeft + Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
                bool isLeftmost = work.Left <= vLeft + 4;
                bool isRightmost = work.Right >= vRight - 4;

                // Always keep window reachable inside work area vertically (including true work.Top = 0).
                if (rc.Top < work.Top)
                {
                    rc.Top = work.Top;
                    rc.Bottom = rc.Top + h;
                }
                else if (rc.Bottom > work.Bottom)
                {
                    rc.Bottom = work.Bottom;
                    rc.Top = rc.Bottom - h;
                }

                if (!bypassSnap)
                {
                    if (rc.Left <= work.Left + snapPx && (rc.Left >= work.Left - snapPx || isLeftmost))
                    {
                        rc.Left = work.Left;
                        rc.Right = rc.Left + w;
                        screenEdges |= SnapEdges.Left;
                    }
                    else if (rc.Right >= work.Right - snapPx && (rc.Right <= work.Right + snapPx || isRightmost))
                    {
                        rc.Right = work.Right;
                        rc.Left = rc.Right - w;
                        screenEdges |= SnapEdges.Right;
                    }

                    if (Math.Abs(rc.Top - work.Top) <= snapPx)
                    {
                        rc.Top = work.Top;
                        rc.Bottom = rc.Top + h;
                        screenEdges |= SnapEdges.Top;
                    }
                    else if (Math.Abs(rc.Bottom - work.Bottom) <= snapPx)
                    {
                        rc.Bottom = work.Bottom;
                        rc.Top = rc.Bottom - h;
                        screenEdges |= SnapEdges.Bottom;
                    }
                }
            }
        }

        if (!bypassSnap)
        {
            bool snappedX = (screenEdges & (SnapEdges.Left | SnapEdges.Right)) != 0;
            bool snappedY = (screenEdges & (SnapEdges.Top | SnapEdges.Bottom)) != 0;

            if (!snappedX || !snappedY)
            {
                foreach (IntPtr sibHwnd in siblingHwnds)
                {
                    if (sibHwnd == IntPtr.Zero || sibHwnd == hwnd) continue;
                    if (!GetWindowRect(sibHwnd, out RECT sib)) continue;

                    bool nearY = rawRect.Bottom >= sib.Top - snapPx && rawRect.Top <= sib.Bottom + snapPx;
                    bool nearX = rawRect.Right >= sib.Left - snapPx && rawRect.Left <= sib.Right + snapPx;

                    // 1. Adjacency snapping (8px gap, evaluated strictly against unsnapped cursor rawRect)
                    if (!snappedX && nearY)
                    {
                        if (Math.Abs(rawRect.Left - (sib.Right + siblingGapPx)) <= snapPx)
                        {
                            rc.Left = sib.Right + siblingGapPx;
                            rc.Right = rc.Left + w;
                            siblingEdges |= SnapEdges.Left;
                            if (snappedSibling == IntPtr.Zero) snappedSibling = sibHwnd;
                            if (snappedSibling == sibHwnd) siblingMirrorEdges |= SnapEdges.Right;
                            snappedX = true;
                        }
                        else if (Math.Abs(rawRect.Right - (sib.Left - siblingGapPx)) <= snapPx)
                        {
                            rc.Right = sib.Left - siblingGapPx;
                            rc.Left = rc.Right - w;
                            siblingEdges |= SnapEdges.Right;
                            if (snappedSibling == IntPtr.Zero) snappedSibling = sibHwnd;
                            if (snappedSibling == sibHwnd) siblingMirrorEdges |= SnapEdges.Left;
                            snappedX = true;
                        }
                    }

                    if (!snappedY && nearX)
                    {
                        if (Math.Abs(rawRect.Top - (sib.Bottom + siblingGapPx)) <= snapPx)
                        {
                            rc.Top = sib.Bottom + siblingGapPx;
                            rc.Bottom = rc.Top + h;
                            siblingEdges |= SnapEdges.Top;
                            if (snappedSibling == IntPtr.Zero) snappedSibling = sibHwnd;
                            if (snappedSibling == sibHwnd) siblingMirrorEdges |= SnapEdges.Bottom;
                            snappedY = true;
                        }
                        else if (Math.Abs(rawRect.Bottom - (sib.Top - siblingGapPx)) <= snapPx)
                        {
                            rc.Bottom = sib.Top - siblingGapPx;
                            rc.Top = rc.Bottom - h;
                            siblingEdges |= SnapEdges.Bottom;
                            if (snappedSibling == IntPtr.Zero) snappedSibling = sibHwnd;
                            if (snappedSibling == sibHwnd) siblingMirrorEdges |= SnapEdges.Top;
                            snappedY = true;
                        }
                    }

                    // 2. Flush edge alignment ONLY when not overlapping on the orthogonal axis
                    bool sideBySide = rawRect.Left >= sib.Right || rawRect.Right <= sib.Left;
                    bool stacked = rawRect.Top >= sib.Bottom || rawRect.Bottom <= sib.Top;

                    if (!snappedY && sideBySide)
                    {
                        if (Math.Abs(rawRect.Top - sib.Top) <= snapPx)
                        {
                            rc.Top = sib.Top;
                            rc.Bottom = rc.Top + h;
                            siblingEdges |= SnapEdges.Top;
                            snappedY = true;
                        }
                        else if (Math.Abs(rawRect.Bottom - sib.Bottom) <= snapPx)
                        {
                            rc.Bottom = sib.Bottom;
                            rc.Top = rc.Bottom - h;
                            siblingEdges |= SnapEdges.Bottom;
                            snappedY = true;
                        }
                    }

                    if (!snappedX && stacked)
                    {
                        if (Math.Abs(rawRect.Left - sib.Left) <= snapPx)
                        {
                            rc.Left = sib.Left;
                            rc.Right = rc.Left + w;
                            siblingEdges |= SnapEdges.Left;
                            snappedX = true;
                        }
                        else if (Math.Abs(rawRect.Right - sib.Right) <= snapPx)
                        {
                            rc.Right = sib.Right;
                            rc.Left = rc.Right - w;
                            siblingEdges |= SnapEdges.Right;
                            snappedX = true;
                        }
                    }

                    if (snappedX && snappedY) break;
                }
            }
        }

        return (rc, new SnapState(screenEdges, siblingEdges, IsDragging: true, snappedSibling, siblingMirrorEdges));
    }

    private static void HandleMovingSnap(IntPtr hwnd, IntPtr lParam, SnapRegistration reg)
    {
        try
        {
            RECT raw = Marshal.PtrToStructure<RECT>(lParam);
            var (rc, state) = ComputeSnappedBounds(hwnd, raw, reg.GetSiblingHwnds());
            Marshal.StructureToPtr(rc, lParam, false);

            if (state != reg.LastState)
            {
                reg.LastState = state;
                reg.OnSnapChanged(state);
            }
        }
        catch { }
    }

    public static (double Left, double Top) ClampToVisibleDesktop(double left, double top, double width, double height)
    {
        var workAreas = new List<Rect>();
        try
        {
            foreach (var screen in System.Windows.Forms.Screen.AllScreens)
            {
                var wa = screen.WorkingArea;
                workAreas.Add(new Rect(wa.Left, wa.Top, wa.Width, wa.Height));
            }
        }
        catch { }

        if (workAreas.Count > 0)
        {
            double cx = left + width / 2;
            double cy = top + height / 2;
            Rect target = workAreas[0];
            double bestDist = double.MaxValue;
            foreach (var area in workAreas)
            {
                if (area.Contains(cx, cy))
                {
                    target = area;
                    break;
                }
                double px = Math.Clamp(cx, area.Left, area.Right);
                double py = Math.Clamp(cy, area.Top, area.Bottom);
                double d = (cx - px) * (cx - px) + (cy - py) * (cy - py);
                if (d < bestDist)
                {
                    bestDist = d;
                    target = area;
                }
            }

            double maxL = Math.Max(target.Left, target.Right - Math.Min(width, target.Width));
            double maxT = Math.Max(target.Top, target.Bottom - Math.Min(height, target.Height));
            return (Math.Clamp(left, target.Left, maxL), Math.Clamp(top, target.Top, maxT));
        }

        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        double maxLeft = Math.Max(vLeft, vRight - Math.Min(width, vRight - vLeft));
        double maxTop = Math.Max(vTop, vBottom - Math.Min(height, vBottom - vTop));
        return (Math.Clamp(left, vLeft, maxLeft), Math.Clamp(top, vTop, maxTop));
    }

    public static bool TryGetCachedIcon(string path, out BitmapSource? icon)
    {
        if (!string.IsNullOrWhiteSpace(path) && IconCache.TryGetValue(path, out var cached))
        {
            icon = cached;
            return true;
        }
        icon = null;
        return false;
    }

    public static void InvalidateIcon(string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            IconCache.TryRemove(path, out _);
    }

    public static BitmapSource? ExtractIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (DesktopShellHelper.IsVirtualShellPath(path))
        {
            string? clsid = DesktopShellHelper.ExtractClsidFromShellPath(path);
            bool isRecycleBin = string.Equals(clsid, DesktopShellHelper.RecycleBinClsid, StringComparison.OrdinalIgnoreCase);
            if (!isRecycleBin && IconCache.TryGetValue(path, out var virtualCached))
                return virtualCached;
            var virtualIcon = DesktopShellHelper.ExtractShellItemIcon(path);
            if (!isRecycleBin && virtualIcon is not null)
            {
                if (IconCache.Count >= MaxIconCacheEntries)
                    IconCache.Clear();
                IconCache[path] = virtualIcon;
            }
            return virtualIcon;
        }
        if (IconCache.TryGetValue(path, out var cached)) return cached;

        BitmapSource? result = null;
        try
        {
            var shfi = new SHFILEINFO();
            uint size = (uint)Marshal.SizeOf<SHFILEINFO>();
            IntPtr ok = SHGetFileInfo(path, 0, ref shfi, size, SHGFI_ICON | SHGFI_LARGEICON);
            if (ok != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
            {
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(
                        shfi.hIcon,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    result = bmp;
                }
                finally
                {
                    DestroyIcon(shfi.hIcon);
                }
            }
        }
        catch
        {
            result = null;
        }

        if (result is not null)
        {
            if (IconCache.Count >= MaxIconCacheEntries)
                IconCache.Clear();
            IconCache[path] = result;
        }

        return result;
    }

    public static bool LaunchTarget(string path, string? args = null, bool asAdmin = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (DesktopShellHelper.IsVirtualShellPath(path))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }
        try
        {
            string? workingDir = Directory.Exists(path)
                ? path
                : (File.Exists(path) ? Path.GetDirectoryName(path) : null);

            var psi = new ProcessStartInfo(path)
            {
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(args))
                psi.Arguments = args;
            if (!string.IsNullOrEmpty(workingDir))
                psi.WorkingDirectory = workingDir;
            if (asAdmin)
                psi.Verb = "runas";

            Process.Start(psi);
            return true;
        }
        catch
        {
            if (!asAdmin)
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"")
                    {
                        UseShellExecute = true
                    });
                    return true;
                }
                catch { }
            }
            return false;
        }
    }

    public static bool IsCursorOverWindow(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero) return false;
        try
        {
            if (!GetCursorPos(out var pt)) return false;
            IntPtr hit = WindowFromPoint(pt);
            for (int i = 0; i < 16 && hit != IntPtr.Zero; i++)
            {
                if (hit == targetHwnd) return true;
                hit = GetParent(hit);
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsCursorOverDesktop()
    {
        try
        {
            if (!GetCursorPos(out var pt)) return false;
            IntPtr hit = WindowFromPoint(pt);
            if (hit == IntPtr.Zero) return false;
            string cls = GetWindowClassName(hit);
            if (string.Equals(cls, "SysListView32", StringComparison.Ordinal))
            {
                IntPtr parent = GetParent(hit);
                return parent != IntPtr.Zero &&
                       string.Equals(GetWindowClassName(parent), "SHELLDLL_DefView", StringComparison.Ordinal);
            }
            if (string.Equals(cls, "SHELLDLL_DefView", StringComparison.Ordinal) ||
                string.Equals(cls, "Progman", StringComparison.Ordinal))
                return true;

            if (string.Equals(cls, "WorkerW", StringComparison.Ordinal))
                return FindWindowEx(hit, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new System.Text.StringBuilder(128);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    public readonly record struct ResizeSnapResult(
        double Left,
        double Top,
        double Width,
        double Height,
        bool MatchedWidth,
        bool MatchedHeight,
        string? WidthMatchTitle,
        string? HeightMatchTitle);

    public static ResizeSnapResult ComputeResizedBounds(
        Rect startRect,
        double dx,
        double dy,
        string resizeTag,
        double minWidth,
        double minHeight,
        IReadOnlyList<(string Title, double Width, double Height)> siblings,
        bool bypassSnap,
        double snapToleranceDips = 8.0)
    {
        double left = startRect.Left;
        double top = startRect.Top;
        double right = startRect.Right;
        double bottom = startRect.Bottom;

        bool resizeLeft = resizeTag.Contains('L');
        bool resizeRight = resizeTag.Contains('R');
        bool resizeTop = resizeTag.Contains('T');
        bool resizeBottom = resizeTag.Contains('B');

        if (resizeLeft)
            left = Math.Min(right - minWidth, startRect.Left + dx);
        if (resizeRight)
            right = Math.Max(left + minWidth, startRect.Right + dx);
        if (resizeTop)
            top = Math.Min(bottom - minHeight, startRect.Top + dy);
        if (resizeBottom)
            bottom = Math.Max(top + minHeight, startRect.Bottom + dy);

        double width = Math.Max(minWidth, right - left);
        double height = Math.Max(minHeight, bottom - top);
        bool matchedW = false;
        bool matchedH = false;
        string? widthTitle = null;
        string? heightTitle = null;

        if (!bypassSnap && siblings.Count > 0)
        {
            if (resizeLeft || resizeRight)
            {
                double bestDiff = snapToleranceDips + 0.001;
                foreach (var s in siblings)
                {
                    if (s.Width < minWidth) continue;
                    double diff = Math.Abs(s.Width - width);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        width = s.Width;
                        widthTitle = s.Title;
                        matchedW = true;
                    }
                }
                if (matchedW)
                {
                    if (resizeLeft) left = right - width;
                    else right = left + width;
                }
            }

            if (resizeTop || resizeBottom)
            {
                double bestDiff = snapToleranceDips + 0.001;
                foreach (var s in siblings)
                {
                    if (s.Height < minHeight) continue;
                    double diff = Math.Abs(s.Height - height);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        height = s.Height;
                        heightTitle = s.Title;
                        matchedH = true;
                    }
                }
                if (matchedH)
                {
                    if (resizeTop) top = bottom - height;
                    else bottom = top + height;
                }
            }
        }

        return new ResizeSnapResult(left, top, width, height, matchedW, matchedH, widthTitle, heightTitle);
    }

    public static void RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || DesktopShellHelper.IsVirtualShellPath(path)) return;
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ACCENT_POLICY
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string? lpszClass, string? lpszWindow);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT lprc, uint dwFlags);
    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);
    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);
    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
