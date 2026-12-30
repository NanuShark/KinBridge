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

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private static readonly SolidColorBrush AmberBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)));
    private static readonly SolidColorBrush CoralBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0x71, 0x85)));

    private readonly PulseConfig _config;
    private readonly Action _save;
    private IntPtr _hwnd;
    private uint _currentTint = 0x140A1424u;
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
        PositionAtAnchor(_config.Anchor);
    }

    public void ApplyGlassTint(uint tintAbgr)
    {
        _currentTint = tintAbgr;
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

        PillCpuTemp.Visibility = _config.ShowTemps ? Visibility.Visible : Visibility.Collapsed;
        PillGpuTemp.Visibility = _config.ShowTemps ? Visibility.Visible : Visibility.Collapsed;
        StackCpuTemp.Visibility = _config.ShowTemps ? Visibility.Visible : Visibility.Collapsed;
        StackGpuTemp.Visibility = _config.ShowTemps ? Visibility.Visible : Visibility.Collapsed;

        bool anyRight = _config.ShowClock || _config.ShowSessionTimer;
        PillClockDivider.Visibility = anyRight ? Visibility.Visible : Visibility.Collapsed;
        PillClock.Visibility = _config.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        PillSession.Visibility = _config.ShowSessionTimer ? Visibility.Visible : Visibility.Collapsed;
        StackClock.Visibility = _config.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        StackSessionRow.Visibility = _config.ShowSessionTimer ? Visibility.Visible : Visibility.Collapsed;

        UpdateLayout();
        PositionAtAnchor(_config.Anchor);
    }

    public void PositionAtAnchor(PulseAnchor anchor)
    {
        double w = ActualWidth > 0 ? ActualWidth : (DesiredSize.Width > 0 ? DesiredSize.Width : 360);
        double h = ActualHeight > 0 ? ActualHeight : (DesiredSize.Height > 0 ? DesiredSize.Height : 36);
        var wa = SystemParameters.WorkArea;
        const double pad = 14;

        var (left, top) = anchor switch
        {
            PulseAnchor.TopLeft => (wa.Left + pad, wa.Top + pad),
            PulseAnchor.TopCenter => (wa.Left + (wa.Width - w) / 2, wa.Top + pad),
            PulseAnchor.TopRight => (wa.Right - w - pad, wa.Top + pad),
            PulseAnchor.BottomLeft => (wa.Left + pad, wa.Bottom - h - pad),
            PulseAnchor.BottomRight => (wa.Right - w - pad, wa.Bottom - h - pad),
            _ => (_config.CustomLeft, _config.CustomTop)
        };

        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;
        Left = Math.Clamp(left, vLeft, Math.Max(vLeft, vRight - w));
        Top = Math.Clamp(top, vTop, Math.Max(vTop, vBottom - h));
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
        StackSession.Text = $"Session {sessionTxt}";

        if (remind)
        {
            PillClock.Foreground = AmberBrush;
            StackClock.Foreground = AmberBrush;
            PillPulseDot.Fill = AmberBrush;
            StackPulseDot.Fill = AmberBrush;
            PillTimeCheckBadge.Visibility = Visibility.Visible;
            StackTimeCheckBadge.Visibility = Visibility.Visible;
        }
        else
        {
            PillClock.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
            StackClock.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
            PillPulseDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Kin.AccentBrush");
            StackPulseDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Kin.AccentBrush");
            PillTimeCheckBadge.Visibility = Visibility.Collapsed;
            StackTimeCheckBadge.Visibility = Visibility.Collapsed;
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
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);
    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);
    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);
}
