using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KinBar.Core.Interop;
using KinBar.Core.Services;

namespace KinBar.App.Windows;

/// <summary>
/// Click-through, non-activating, topmost volume OSD pill displayed over fullscreen apps/games
/// whenever KinBar's Center bar is hidden.
/// </summary>
public partial class VolumeOsdOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const uint MDT_EFFECTIVE_DPI = 0;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private readonly DispatcherTimer _hideTimer;
    private IntPtr _hwnd;
    private bool _allowClose;

    public VolumeOsdOverlayWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1800)
        };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            FadeOutAndHide();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public void ShowVolume(VolumeSnapshot snap, IntPtr monitorHandle)
    {
        if (_allowClose) return;

        VolumeGlyph.Text = snap.IsMuted || snap.Percent == 0 ? "\uE74F"
            : snap.Percent < 34 ? "\uE993"
            : snap.Percent < 67 ? "\uE994"
            : "\uE995";
        VolumeBar.Value = snap.IsMuted ? 0 : Math.Clamp(snap.Percent, 0, 100);
        VolumeText.Text = snap.IsMuted ? "Mute" : $"{snap.Percent}%";

        BeginAnimation(OpacityProperty, null);
        Opacity = 1.0;

        if (!IsVisible)
            Show();
        UpdateLayout();

        PositionOnMonitor(monitorHandle);

        if (_hwnd != IntPtr.Zero)
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void PositionOnMonitor(IntPtr monitorHandle)
    {
        IntPtr hMon = monitorHandle;
        if (hMon == IntPtr.Zero)
            hMon = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon == IntPtr.Zero || !GetMonitorInfo(hMon, ref mi)) return;

        uint dpiX = 96, dpiY = 96;
        try { _ = GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out dpiX, out dpiY); } catch { }
        double scaleX = dpiX / 96.0;
        double scaleY = dpiY / 96.0;

        double wDip = ActualWidth > 0 ? ActualWidth : 230;
        int wPx = (int)Math.Ceiling(wDip * scaleX);
        int topOffsetPx = (int)Math.Ceiling(28 * scaleY);
        int x = mi.rcMonitor.Left + (mi.rcMonitor.Right - mi.rcMonitor.Left - wPx) / 2;
        int y = mi.rcMonitor.Top + topOffsetPx;

        if (_hwnd != IntPtr.Zero)
            SetWindowPos(_hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void FadeOutAndHide()
    {
        if (!IsVisible) return;
        if (!SystemParameters.ClientAreaAnimation)
        {
            Hide();
            return;
        }
        var fade = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(220))
        {
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) =>
        {
            if (!_hideTimer.IsEnabled && !_allowClose)
            {
                Hide();
                Opacity = 1.0;
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    public void ForceClose()
    {
        _allowClose = true;
        _hideTimer.Stop();
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            _hideTimer.Stop();
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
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
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, uint dpiType, out uint dpiX, out uint dpiY);
}
