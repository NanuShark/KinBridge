using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KinPulse.App.Models;
using KinPulse.App.Services;

namespace KinPulse.App.Windows;

public partial class HudOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const uint MDT_EFFECTIVE_DPI = 0;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private static readonly SolidColorBrush AmberBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0xBC, 0x7B)));
    private static readonly SolidColorBrush CoralBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0x8A, 0x6C)));

    private readonly PulseConfig _config;
    private readonly Action _save;
    private IntPtr _hwnd;
    private IntPtr _targetMonitor;
    private bool _allowClose;

    public HudOverlayWindow(PulseConfig config, Action save)
    {
        InitializeComponent();
        _config = config;
        _save = save;
        SizeChanged += (_, _) =>
        {
            if (_config.Anchor != PulseAnchor.Custom)
                PositionAtAnchor(_config.Anchor);
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget is not null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        ApplyWindowStyles();
        ApplyGlassChrome();
        ApplyLayoutAndConfig();
        PositionAtAnchor(_config.Anchor, _targetMonitor != IntPtr.Zero ? _targetMonitor : null);
    }

    public void EnsureTopmost()
    {
        if (_hwnd == IntPtr.Zero) return;
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public void ApplyWindowStyles()
    {
        if (_hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        if (_config.IsClickThrough) ex |= WS_EX_TRANSPARENT;
        else ex &= ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        MoveHintBar.Visibility = _config.IsClickThrough ? Visibility.Collapsed : Visibility.Visible;
        ShellBorder.SetResourceReference(
            Border.BorderBrushProperty,
            _config.IsClickThrough ? "Kin.DirectionalRimBrush" : "Kin.AccentBrush");
        Cursor = _config.IsClickThrough ? Cursors.Arrow : Cursors.SizeAll;
    }

    public void ApplyLayoutAndConfig()
    {
        bool isPill = _config.Layout == PulseLayout.CompactPill;
        PillPanel.Visibility = isPill ? Visibility.Visible : Visibility.Collapsed;
        StackPanelLayout.Visibility = isPill ? Visibility.Collapsed : Visibility.Visible;

        PillCpuGroup.Visibility = _config.ShowCpu ? Visibility.Visible : Visibility.Collapsed;
        PillGpuGroup.Visibility = _config.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
        PillRamGroup.Visibility = _config.ShowRam ? Visibility.Visible : Visibility.Collapsed;
        StackCpuRow.Visibility = _config.ShowCpu ? Visibility.Visible : Visibility.Collapsed;
        StackGpuRow.Visibility = _config.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
        StackRamRow.Visibility = _config.ShowRam ? Visibility.Visible : Visibility.Collapsed;

        // Avoid trailing margin on the last visible metric in pill layout.
        var lastMetric = _config.ShowRam ? PillRamGroup : _config.ShowGpu ? PillGpuGroup : _config.ShowCpu ? PillCpuGroup : null;
        bool anyRight = _config.ShowClock || _config.ShowSessionTimer;
        PillCpuGroup.Margin = new Thickness(0, 0, _config.ShowGpu || _config.ShowRam || anyRight ? 11 : 0, 0);
        PillGpuGroup.Margin = new Thickness(0, 0, _config.ShowRam || anyRight ? 11 : 0, 0);
        PillRamGroup.Margin = new Thickness(0, 0, anyRight ? 11 : 0, 0);

        StackCpuRow.Margin = new Thickness(0, 0, 0, _config.ShowGpu || _config.ShowRam ? 7 : 0);
        StackGpuRow.Margin = new Thickness(0, 0, 0, _config.ShowRam ? 7 : 0);

        PillCpuTemp.Visibility = _config.ShowTemps ? Visibility.Visible : Visibility.Collapsed;
        PillGpuTemp.Visibility = _config.ShowTemps ? Visibility.Visible : Visibility.Collapsed;
        StackCpuTemp.Visibility = _config.ShowTemps ? Visibility.Visible : Visibility.Collapsed;
        StackGpuTemp.Visibility = _config.ShowTemps ? Visibility.Visible : Visibility.Collapsed;

        PillClockDivider.Visibility = lastMetric != null && anyRight ? Visibility.Visible : Visibility.Collapsed;
        PillClock.Visibility = _config.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        PillSession.Visibility = _config.ShowSessionTimer ? Visibility.Visible : Visibility.Collapsed;
        PillSession.Margin = new Thickness(_config.ShowClock ? 11 : 0, 0, 0, 0);
        StackClock.Visibility = _config.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        StackSessionRow.Visibility = _config.ShowSessionTimer ? Visibility.Visible : Visibility.Collapsed;
        StackSessionDivider.Visibility = _config.ShowSessionTimer && lastMetric != null ? Visibility.Visible : Visibility.Collapsed;

        UpdateLayout();
        PositionAtAnchor(_config.Anchor);
    }

    public void PositionAtAnchor(PulseAnchor anchor, IntPtr? targetMonitor = null)
    {
        if (targetMonitor.HasValue)
            _targetMonitor = targetMonitor.Value;

        double wDip = ActualWidth > 0 ? ActualWidth : (DesiredSize.Width > 0 ? DesiredSize.Width : 360);
        double hDip = ActualHeight > 0 ? ActualHeight : (DesiredSize.Height > 0 ? DesiredSize.Height : 36);

        if (anchor == PulseAnchor.Custom)
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vRight = vLeft + SystemParameters.VirtualScreenWidth;
            double vBottom = vTop + SystemParameters.VirtualScreenHeight;
            Left = Math.Clamp(_config.CustomLeft, vLeft, Math.Max(vLeft, vRight - wDip));
            Top = Math.Clamp(_config.CustomTop, vTop, Math.Max(vTop, vBottom - hDip));
            return;
        }

        IntPtr hMon = _targetMonitor;
        if (hMon == IntPtr.Zero)
            hMon = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref mi))
        {
            uint dpiX = 96, dpiY = 96;
            try { _ = GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out dpiX, out dpiY); } catch { }
            double scaleX = dpiX / 96.0;
            double scaleY = dpiY / 96.0;

            int wPx = (int)Math.Ceiling(wDip * scaleX);
            int hPx = (int)Math.Ceiling(hDip * scaleY);
            int padX = (int)Math.Ceiling(14 * scaleX);
            int padY = (int)Math.Ceiling(14 * scaleY);
            RECT area = mi.rcMonitor;

            int x = anchor switch
            {
                PulseAnchor.TopLeft or PulseAnchor.BottomLeft => area.Left + padX,
                PulseAnchor.TopCenter => area.Left + (area.Right - area.Left - wPx) / 2,
                _ => area.Right - wPx - padX
            };
            int y = anchor switch
            {
                PulseAnchor.BottomLeft or PulseAnchor.BottomRight => area.Bottom - hPx - padY,
                _ => area.Top + padY
            };

            if (_hwnd != IntPtr.Zero)
            {
                SetWindowPos(_hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
                return;
            }
            Left = x / scaleX;
            Top = y / scaleY;
            return;
        }

        var wa = SystemParameters.WorkArea;
        const double pad = 14;
        var (left, top) = anchor switch
        {
            PulseAnchor.TopLeft => (wa.Left + pad, wa.Top + pad),
            PulseAnchor.TopCenter => (wa.Left + (wa.Width - wDip) / 2, wa.Top + pad),
            PulseAnchor.BottomLeft => (wa.Left + pad, wa.Bottom - hDip - pad),
            PulseAnchor.BottomRight => (wa.Right - wDip - pad, wa.Bottom - hDip - pad),
            _ => (wa.Right - wDip - pad, wa.Top + pad)
        };
        Left = left;
        Top = top;
    }

    public void UpdateSample(PulseSample s, TimeSpan sessionElapsed)
    {
        string cpuTxt = $"{s.CpuPercent:0}%";
        string gpuTxt = s.GpuPercent.HasValue ? $"{s.GpuPercent.Value:0}%" : "—";
        string ramTxt = $"{s.RamPercent:0}%";
        string cpuTemp = s.CpuTempC.HasValue ? $"{s.CpuTempC.Value:0}°" : "";
        string gpuTemp = s.GpuTempC.HasValue ? $"{s.GpuTempC.Value:0}°" : "";
        string clockTxt = s.LocalNow.ToString("HH:mm");
        string sessionTxt = FormatElapsed(sessionElapsed);

        bool remind = _config.ReminderMinutes > 0 && sessionElapsed.TotalMinutes >= _config.ReminderMinutes;

        PillCpuVal.Text = cpuTxt;
        StackCpuVal.Text = cpuTxt;
        SetLoadBrush(PillCpuVal, s.CpuPercent);
        SetLoadBrush(StackCpuVal, s.CpuPercent);

        PillGpuVal.Text = gpuTxt;
        StackGpuVal.Text = gpuTxt;
        if (s.GpuPercent.HasValue)
        {
            SetLoadBrush(PillGpuVal, s.GpuPercent.Value);
            SetLoadBrush(StackGpuVal, s.GpuPercent.Value);
        }
        else
        {
            PillGpuVal.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            StackGpuVal.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
        }

        PillRamVal.Text = ramTxt;
        StackRamVal.Text = ramTxt;
        SetLoadBrush(PillRamVal, s.RamPercent);
        SetLoadBrush(StackRamVal, s.RamPercent);
        StackRamGb.Text = s.RamTotalGb > 0 ? $"{s.RamUsedGb:0.0}G" : "";

        PillCpuTemp.Text = cpuTemp;
        StackCpuTemp.Text = cpuTemp;
        SetTempBrush(PillCpuTemp, s.CpuTempC);
        SetTempBrush(StackCpuTemp, s.CpuTempC);

        PillGpuTemp.Text = gpuTemp;
        StackGpuTemp.Text = gpuTemp;
        SetTempBrush(PillGpuTemp, s.GpuTempC);
        SetTempBrush(StackGpuTemp, s.GpuTempC);

        PillClock.Text = clockTxt;
        StackClock.Text = clockTxt;
        PillSession.Text = sessionTxt;
        StackSession.Text = sessionTxt;

        bool cpuHot = s.CpuTempC >= 85;
        bool gpuHot = s.GpuTempC >= 85;
        bool heatAlert = cpuHot || gpuHot;

        if (heatAlert || remind)
        {
            PillPulseDot.Fill = AmberBrush;
            StackPulseDot.Fill = AmberBrush;
            if (heatAlert)
            {
                AlertTitleText.Text = "Temperature elevated";
                AlertDetailText.Text = cpuHot && gpuHot
                    ? $"CPU {s.CpuTempC:0}°C · GPU {s.GpuTempC:0}°C"
                    : cpuHot
                        ? $"CPU {s.CpuTempC:0}°C"
                        : $"GPU {s.GpuTempC:0}°C";
            }
            else
            {
                AlertTitleText.Text = "A little time check";
                AlertDetailText.Text = $"{sessionTxt} session · take a breather";
            }
            AlertBar.Visibility = Visibility.Visible;
        }
        else
        {
            PillPulseDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Kin.AccentBrush");
            StackPulseDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Kin.AccentBrush");
            AlertBar.Visibility = Visibility.Collapsed;
        }
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
            return $"{(int)elapsed.TotalHours}h {elapsed.Minutes:00}m";
        return $"{Math.Max(0, (int)elapsed.TotalMinutes)}m";
    }

    private static void SetLoadBrush(TextBlock tb, double pct)
    {
        if (pct >= 92) tb.Foreground = CoralBrush;
        else if (pct >= 80) tb.Foreground = AmberBrush;
        else tb.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
    }

    private static void SetTempBrush(TextBlock tb, double? tempC)
    {
        if (tempC >= 85) tb.Foreground = CoralBrush;
        else if (tempC >= 75) tb.Foreground = AmberBrush;
        else tb.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
    }

    private void OnOverlayMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_config.IsClickThrough || e.ButtonState != MouseButtonState.Pressed) return;
        try
        {
            DragMove();
            _config.Anchor = PulseAnchor.Custom;
            _config.CustomLeft = Left;
            _config.CustomTop = Top;
            _save();
        }
        catch { }
    }

    private void ApplyGlassChrome()
    {
        ShellBorder.SetResourceReference(Border.BackgroundProperty, "Kin.SurfaceBrush");
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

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
