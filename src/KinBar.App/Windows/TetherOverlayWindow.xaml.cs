using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using KinBar.Core.Interop;

namespace KinBar.App.Windows;

/// <summary>
/// Click-through transparent elastic light-tether drawn between a widget and the dock rail
/// during magnetic unlink and snap-back drags. Hidden completely when idle (0% CPU).
/// </summary>
public partial class TetherOverlayWindow : Window
{
    private IntPtr _hwnd;

    public TetherOverlayWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        DwmGlassHelper.MakeClickThrough(_hwnd);
    }

    public void ShowTether(int x1Px, int y1Px, int x2Px, int y2Px, double tension01, Color accent)
    {
        if (SystemParameters.HighContrast)
        {
            HideTether();
            return;
        }

        double t = Math.Clamp(tension01, 0.0, 1.0);
        const int padPx = 28;
        int minX = Math.Min(x1Px, x2Px) - padPx;
        int minY = Math.Min(y1Px, y2Px) - padPx;
        int widthPx = Math.Max(48, Math.Abs(x2Px - x1Px) + padPx * 2);
        int heightPx = Math.Max(48, Math.Abs(y2Px - y1Px) + padPx * 2);

        if (!IsVisible)
        {
            Show();
        }

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                minX,
                minY,
                widthPx,
                heightPx,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        Point p1 = new((x1Px - minX) / dpi.DpiScaleX, (y1Px - minY) / dpi.DpiScaleY);
        Point p2 = new((x2Px - minX) / dpi.DpiScaleX, (y2Px - minY) / dpi.DpiScaleY);

        double sag = (1.0 - t) * 14.0;
        Point ctrl = new((p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5 + sag);

        var geom = new PathGeometry();
        var fig = new PathFigure { StartPoint = p1, IsClosed = false };
        fig.Segments.Add(new QuadraticBezierSegment(ctrl, p2, true));
        geom.Figures.Add(fig);

        Color bright = Color.FromArgb(255, (byte)Math.Min(255, accent.R + 55), (byte)Math.Min(255, accent.G + 55), (byte)Math.Min(255, accent.B + 55));
        var coreBrush = new LinearGradientBrush(accent, bright, p1, p2);
        var haloBrush = new SolidColorBrush(accent);

        TetherHalo.Data = geom;
        TetherHalo.Stroke = haloBrush;
        TetherHalo.StrokeThickness = 5.0 + t * 5.0;
        TetherHalo.Opacity = 0.22 + t * 0.30;

        TetherCore.Data = geom;
        TetherCore.Stroke = coreBrush;
        TetherCore.StrokeThickness = 1.6 + t * 1.4;
        TetherCore.Opacity = 0.72 + t * 0.28;

        StartDot.Fill = haloBrush;
        EndDot.Fill = new SolidColorBrush(bright);
        Canvas.SetLeft(StartDot, p1.X - 4);
        Canvas.SetTop(StartDot, p1.Y - 4);
        Canvas.SetLeft(EndDot, p2.X - 4);
        Canvas.SetTop(EndDot, p2.Y - 4);
    }

    public void HideTether()
    {
        if (IsVisible)
        {
            Hide();
        }
    }
}
