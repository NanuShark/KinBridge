using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CoreKin.UI.Tokens;

/// <summary>One continuous outline per sheet. The host supplies the actual header bounds.</summary>
public sealed class GlassStack : FrameworkElement
{
    public Func<IEnumerable<FrameworkElement>>? Headers { get; set; }
    public int Selected { get; set; }
    public double Radius { get; set; } = 14;
    public double Shoulder { get; set; } = 32;
    private readonly TranslateTransform _lift = new();
    private static readonly Pen Edge = Rim(232, 64, 170);
    private static readonly Pen BackEdge = Rim(112, 36, 65);

    public GlassStack()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => LayoutUpdated -= CaptureHeaders;
        SetResourceReference(FillProperty, "Kin.SurfaceElevatedBrush");
    }

    private static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        "Fill", typeof(Brush), typeof(GlassStack), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static Pen Rim(byte start, byte middle, byte end)
    {
        var brush = new LinearGradientBrush { EndPoint = new Point(1, 1) };
        foreach (var (stop, alpha) in new[] { (0d, start), (.32, middle), (.74, middle), (1d, end) })
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 238, 248, 255), stop));
        var pen = new Pen(brush, 1);
        pen.Freeze();
        return pen;
    }

    public void Shuffle(int direction)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var duration = TimeSpan.FromMilliseconds(250);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _lift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(direction * 7, 0, duration) { EasingFunction = ease });
        _lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-5, 0, duration) { EasingFunction = ease });
    }

    private Rect[] _headers = [];

    // Tabs are siblings of the drawing layer. They may still be unarranged when
    // WPF renders this element, especially after changing the active tab.
    public void Refresh()
    {
        LayoutUpdated -= CaptureHeaders;
        if (Visibility != Visibility.Visible) return;
        LayoutUpdated += CaptureHeaders;
        InvalidateVisual();
    }

    private void CaptureHeaders(object? sender, EventArgs args)
    {
        LayoutUpdated -= CaptureHeaders;
        if (Headers == null || Visibility != Visibility.Visible) return;
        var tabs = Headers().ToArray();
        if (Selected < 0 || Selected >= tabs.Length || tabs.Any(t => !t.IsArrangeValid || t.ActualWidth < 1)) return;
        _headers = tabs.Select(t => new Rect(t.TranslatePoint(new Point(), this), t.RenderSize)).ToArray();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Headers == null || ActualHeight < Shoulder + 12 || ActualWidth < 60) return;
        var tabs = _headers;
        if (Selected < 0 || Selected >= tabs.Length) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        // Bound the depth so the body never shrinks as tabs are added.
        var frontShape = Sheet(tabs[Selected], 0);
        if (frontShape == null) { dc.Pop(); return; }
        var visibleBack = new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(RenderSize)), frontShape);
        dc.PushClip(visibleBack);
        int depth = Math.Min(3, tabs.Length - 1);
        for (int i = tabs.Length - 1; i >= 0; --i)
            if (i != Selected && Sheet(tabs[i], Math.Max(1, depth--)) is { } back)
                dc.DrawGeometry(BackTint, BackEdge, back);
        dc.Pop();
        dc.PushTransform(_lift);
        dc.DrawGeometry((Brush?)GetValue(FillProperty), null, frontShape);
        dc.DrawGeometry(Sheen, Edge, frontShape);
        dc.Pop();
        dc.Pop();
    }

    private static Brush FreezeBrush(Brush b) { if (b.CanFreeze) b.Freeze(); return b; }
    private static readonly Brush BackTint = FreezeBrush(new SolidColorBrush(Color.FromArgb(22, 133, 175, 211)));
    private static readonly Brush Sheen = FreezeBrush(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(56, 255, 255, 255), 0),
            new(Color.FromArgb(10, 223, 240, 255), .26),
            new(Color.FromArgb(3, 215, 235, 255), .72),
            new(Color.FromArgb(30, 235, 249, 255), 1)
        }, new Point(0, 0), new Point(.9, 1)));

    private Geometry? Sheet(Rect tab, int depth)
    {
        bool front = depth == 0;
        double offset = front ? 0 : 4 + depth;
        double l = 1 + offset, r = ActualWidth - 8 + offset;
        double y = Shoulder - offset, b = ActualHeight - 1 - offset;
        double k = Math.Min(Radius, (b - y) / 2);
        double x = tab.X;
        double a = Math.Clamp(x, l, r), z = Math.Clamp(x + tab.Width, l, r);
        double top = front ? 7 : 1;
        double bend = Math.Min(10, Radius);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            void Line(double px, double py) => path.LineTo(new Point(px, py), true, false);
            void Curve(double cx, double cy, double px, double py) =>
                path.QuadraticBezierTo(new Point(cx, cy), new Point(px, py), true, true);
            path.BeginFigure(new Point(l, b - k), true, true);
            Line(l, y + k);
            Curve(l, y, l + k, y);
            if (z - a > 36 && r - l > 2 * k + 12)
            {
                double left = Math.Max(l + k, a - 8), right = Math.Min(r - k, z + 7);
                if (right <= left) return null;
                double d = Math.Min(bend, (right - left) / 4);
                Line(left, y);
                Curve(left + d, y, left + d, y - d);
                Line(left + d, top + d);
                Curve(left + d, top, left + 2 * d, top);
                Line(right - 2 * d, top);
                Curve(right - d, top, right - d, top + d);
                Line(right - d, y - d);
                Curve(right - d, y, right, y);
            }
            Line(r - k, y);
            Curve(r, y, r, y + k);
            Line(r, b - k);
            Curve(r, b, r - k, b);
            Line(l + k, b);
            Curve(l, b, l, b - k);
        }
        shape.Freeze();
        return shape;
    }
}
