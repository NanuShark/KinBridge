using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using KinBar.Core.Interop;
using KinBar.Core.Models;

namespace KinBar.App.Windows;

internal enum PanelMotion
{
    Popover,
    CommandCenter,
    Drawer,
    Settings,
    NativePreview,
    Label
}

internal sealed class CubicBezierEase : EasingFunctionBase
{
    public static readonly DependencyProperty X1Property = DependencyProperty.Register(nameof(X1), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(0.0));
    public static readonly DependencyProperty Y1Property = DependencyProperty.Register(nameof(Y1), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(0.0));
    public static readonly DependencyProperty X2Property = DependencyProperty.Register(nameof(X2), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(1.0));
    public static readonly DependencyProperty Y2Property = DependencyProperty.Register(nameof(Y2), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(1.0));

    public double X1 { get => (double)GetValue(X1Property); set => SetValue(X1Property, value); }
    public double Y1 { get => (double)GetValue(Y1Property); set => SetValue(Y1Property, value); }
    public double X2 { get => (double)GetValue(X2Property); set => SetValue(X2Property, value); }
    public double Y2 { get => (double)GetValue(Y2Property); set => SetValue(Y2Property, value); }

    public CubicBezierEase() { EasingMode = EasingMode.EaseIn; }

    public CubicBezierEase(double x1, double y1, double x2, double y2)
    {
        EasingMode = EasingMode.EaseIn;
        X1 = x1;
        Y1 = y1;
        X2 = x2;
        Y2 = y2;
    }

    private static double Sample(double a, double b, double t)
    {
        double u = 1.0 - t;
        return 3.0 * u * u * t * a + 3.0 * u * t * t * b + t * t * t;
    }

    private static double SampleSlope(double a, double b, double t)
    {
        double u = 1.0 - t;
        return 3.0 * u * u * a + 6.0 * u * t * (b - a) + 3.0 * t * t * (1.0 - b);
    }

    protected override double EaseInCore(double normalizedTime)
    {
        if (normalizedTime <= 0.0) return 0.0;
        if (normalizedTime >= 1.0) return 1.0;

        double x1 = X1, x2 = X2;
        double t = normalizedTime;
        for (int i = 0; i < 6; i++)
        {
            double err = Sample(x1, x2, t) - normalizedTime;
            if (Math.Abs(err) < 1e-6) return Sample(Y1, Y2, t);
            double slope = SampleSlope(x1, x2, t);
            if (Math.Abs(slope) < 1e-6) break;
            t = Math.Clamp(t - err / slope, 0.0, 1.0);
        }

        double lo = 0.0, hi = 1.0;
        t = normalizedTime;
        for (int i = 0; i < 12; i++)
        {
            double x = Sample(x1, x2, t);
            if (Math.Abs(x - normalizedTime) < 1e-6) break;
            if (x < normalizedTime) lo = t;
            else hi = t;
            t = 0.5 * (lo + hi);
        }
        return Sample(Y1, Y2, t);
    }

    protected override Freezable CreateInstanceCore() => new CubicBezierEase();
}

internal static class PanelPerspective
{
    internal const int SilkOpenMs = 180;
    internal const int SilkOpenFadeMs = 100;
    internal const int SilkCloseMs = 125;
    internal const int SilkInteriorOpenMs = 175;
    internal const int SilkInteriorOpenFadeMs = 115;
    internal const int SilkInteriorCloseMs = 70;
    internal const int SilkSwapMs = 135;
    internal const int VortexCloseMs = 180;

    internal static bool? ForceReduceMotionForTesting;

    private static readonly CubicBezierEase SilkOpenEase = CreateFrozenEase(0.15, 0.74, 0.22, 1.0);
    private static readonly CubicBezierEase SilkCloseEase = CreateFrozenEase(0.42, 0.0, 0.68, 1.0);
    private static readonly CubicEase EaseOutCubic = CreateFrozenCubic(EasingMode.EaseOut);

    private static CubicBezierEase CreateFrozenEase(double x1, double y1, double x2, double y2)
    {
        var ease = new CubicBezierEase(x1, y1, x2, y2);
        ease.Freeze();
        return ease;
    }

    private static CubicEase CreateFrozenCubic(EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    private sealed class MotionState
    {
        public int Generation;
        public bool IsDismissing;
        public readonly TranslateTransform Translate = new();
        public RectangleGeometry? ClipGeo;
        public DockEdge Edge;
        public double AnchorOriginX = 0.5;
        public PanelMotion Motion;
        public bool UseClip;
        public FrameworkElement? Interior;
        public TranslateTransform? InteriorTranslate;
        public readonly ScaleTransform VortexScale = new(1.0, 1.0);
        public readonly SkewTransform VortexSkew = new();
        public readonly RotateTransform VortexRotate = new();
        public readonly TranslateTransform VortexX = new();
        public TransformGroup? VortexGroup;
        public double TravelY;
        public double SeedWidth = 68.0;
        public double SeedHeight = 18.0;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, MotionState> MotionStates = new();
    private static readonly Dictionary<Border, SizeChangedEventHandler> ActiveResizeHandlers = [];

    internal static bool ShouldAnimate(FrameworkElement? face = null)
    {
        if (ForceReduceMotionForTesting is bool forced) return !forced;
        return SystemParameters.ClientAreaAnimation
            && !SystemParameters.HighContrast
            && RenderCapability.Tier > 0
            && face?.TryFindResource("Kin.PowerSaver") is not true;
    }

    internal static (double ScaleX, double ScaleY) GetMonitorDpi(MonitorBounds target, Visual fallback)
    {
        if (target.Handle != IntPtr.Zero && GetDpiForMonitor(target.Handle, 0, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
        {
            return (dx / 96.0, dy / 96.0);
        }
        DpiScale dpi = VisualTreeHelper.GetDpi(fallback);
        return (dpi.DpiScaleX, dpi.DpiScaleY);
    }

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, uint dpiType, out uint dpiX, out uint dpiY);

    public static void Reset(Window host, Border face)
    {
        Cancel(face);
        if (ActiveResizeHandlers.Remove(face, out var handler))
            face.SizeChanged -= handler;
        if (host.Content is not Viewport3D scene) return;
        Cancel(scene);
        ((Viewport2DVisual3D)scene.Children[1]).Visual = null;
        face.Width = face.Height = double.NaN;
        host.Content = face;
    }

    /// <summary>
    /// Computes horizontal screen position bias (-1 left edge .. 0 center .. +1 right edge)
    /// for crisp 2D directional specular lighting without blurring ClearType text.
    /// </summary>
    public static double ComputeEdgeBias(NativeMethods.RECT anchor)
    {
        var display = DwmGlassHelper.ForAnchor(anchor).MonitorRect;
        if (display.Width <= 0) return 0;
        double offset = (anchor.Left + anchor.Right - display.Left - display.Right) / (double)display.Width;
        return Math.Clamp(offset, -1.0, 1.0);
    }

    private static Rect ComputeSeedRect(
        double w,
        double h,
        DockEdge edge,
        double anchorOriginX,
        double seedWidth,
        double seedHeight)
    {
        double seedH = Math.Clamp(seedHeight, 1.0, Math.Min(h, 96.0));
        double seedY = edge == DockEdge.Bottom ? h - seedH : 0.0;
        double cx = Math.Clamp(anchorOriginX, 0.1, 0.9) * w;
        double halfW = Math.Clamp(seedWidth * 0.5, Math.Min(18.0, w * 0.5), w * 0.5);
        double left = Math.Clamp(cx - halfW, 0.0, Math.Max(0.0, w - halfW * 2.0));
        double right = Math.Min(w, left + halfW * 2.0);
        return new Rect(left, seedY, Math.Max(1.0, right - left), Math.Max(1.0, seedH));
    }

    private static double ComputeTravelY(PanelMotion motion, DockEdge edge)
    {
        double dir = edge == DockEdge.Bottom ? 1.0 : -1.0;
        return motion switch
        {
            PanelMotion.CommandCenter or PanelMotion.Popover => 16.0 * dir,
            PanelMotion.Drawer or PanelMotion.Settings => 8.0 * dir,
            PanelMotion.Label => 6.0 * dir,
            _ => 0.0
        };
    }

    private static (double Width, double Height) ResolveSize(FrameworkElement face)
    {
        double w = face.ActualWidth > 1 ? face.ActualWidth : face.DesiredSize.Width;
        double h = face.ActualHeight > 1 ? face.ActualHeight : face.DesiredSize.Height;
        return (w, h);
    }

    public static void Cancel(FrameworkElement face)
    {
        if (!MotionStates.TryGetValue(face, out var state)) return;
        state.Generation++;
        state.IsDismissing = false;
        face.BeginAnimation(UIElement.OpacityProperty, null);
        face.Opacity = 1.0;
        face.Clip = null;
        state.ClipGeo = null;
        state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
        state.Translate.Y = 0.0;
        state.VortexScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        state.VortexScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        state.VortexScale.ScaleX = state.VortexScale.ScaleY = 1.0;
        state.VortexSkew.BeginAnimation(SkewTransform.AngleXProperty, null);
        state.VortexSkew.BeginAnimation(SkewTransform.AngleYProperty, null);
        state.VortexSkew.AngleX = state.VortexSkew.AngleY = 0.0;
        state.VortexRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        state.VortexRotate.Angle = 0.0;
        state.VortexX.BeginAnimation(TranslateTransform.XProperty, null);
        state.VortexX.X = 0.0;
        state.VortexGroup = null;
        face.RenderTransformOrigin = new Point(.5, .5);
        if (state.Interior is { } interior)
        {
            interior.BeginAnimation(UIElement.OpacityProperty, null);
            interior.Opacity = 1.0;
            if (state.InteriorTranslate is { } intTrans)
            {
                intTrans.BeginAnimation(TranslateTransform.YProperty, null);
                intTrans.Y = 0.0;
            }
        }
    }

    /// <summary>
    /// Silk motion entrance: 180 ms clip-path + translate reveal with 100 ms opacity fade.
    /// Zero text scaling and zero prism sweep for razor-sharp ClearType legibility.
    /// </summary>
    public static void AnimateEntrance(
        FrameworkElement face,
        DockEdge edge,
        PanelMotion motion = PanelMotion.Popover,
        double anchorOriginX = 0.5,
        bool useClip = true,
        FrameworkElement? interior = null,
        double seedWidth = 68.0,
        double seedHeight = 18.0)
    {
        var state = MotionStates.GetValue(face, _ => new MotionState());
        int gen = ++state.Generation;
        state.IsDismissing = false;

        double dir = edge == DockEdge.Bottom ? 1.0 : -1.0;
        double travelY = ComputeTravelY(motion, edge);
        state.Edge = edge;
        state.AnchorOriginX = anchorOriginX;
        state.Motion = motion;
        state.UseClip = useClip;
        state.Interior = interior;
        state.TravelY = travelY;
        state.SeedWidth = seedWidth;
        state.SeedHeight = seedHeight;

        if (!ShouldAnimate(face))
        {
            face.BeginAnimation(UIElement.OpacityProperty, null);
            face.Opacity = 1.0;
            face.Clip = null;
            state.ClipGeo = null;
            state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            state.Translate.Y = 0.0;
            face.RenderTransform = state.Translate;
            if (interior is not null)
            {
                interior.BeginAnimation(UIElement.OpacityProperty, null);
                interior.Opacity = 1.0;
                if (state.InteriorTranslate is { } intTrans)
                {
                    intTrans.BeginAnimation(TranslateTransform.YProperty, null);
                    intTrans.Y = 0.0;
                }
            }
            return;
        }

        face.Opacity = 0.0;
        face.RenderTransform = state.Translate;

        var openDur = TimeSpan.FromMilliseconds(SilkOpenMs);
        var fadeDur = TimeSpan.FromMilliseconds(SilkOpenFadeMs);

        var fade = new DoubleAnimation(0.0, 1.0, fadeDur)
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.HoldEnd
        };
        fade.Completed += (_, _) =>
        {
            if (state.Generation != gen) return;
            face.Opacity = 1.0;
            face.BeginAnimation(UIElement.OpacityProperty, null);
        };
        face.BeginAnimation(UIElement.OpacityProperty, fade);

        if (Math.Abs(travelY) > 0.01)
        {
            state.Translate.Y = travelY;
            var move = new DoubleAnimation(travelY, 0.0, openDur)
            {
                EasingFunction = SilkOpenEase,
                FillBehavior = FillBehavior.HoldEnd
            };
            move.Completed += (_, _) =>
            {
                if (state.Generation != gen) return;
                state.Translate.Y = 0.0;
                state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            };
            state.Translate.BeginAnimation(TranslateTransform.YProperty, move);

        }
        else
        {
            state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            state.Translate.Y = 0.0;
        }

        if (useClip && motion is not (PanelMotion.NativePreview or PanelMotion.Label))
        {
            var (w, h) = ResolveSize(face);
            if (w >= 24 && h >= 24)
            {
                double r = face is Border b ? Math.Min(b.CornerRadius.TopLeft, Math.Min(w, h) / 2.0) : 16.0;
                var openRect = new Rect(0, 0, w, h);
                var seedRect = ComputeSeedRect(w, h, edge, anchorOriginX, state.SeedWidth, state.SeedHeight);
                var geo = new RectangleGeometry(seedRect, r, r);
                state.ClipGeo = geo;
                face.Clip = geo;
                var clipAnim = new RectAnimation(seedRect, openRect, openDur)
                {
                    EasingFunction = SilkOpenEase,
                    FillBehavior = FillBehavior.HoldEnd
                };
                clipAnim.Completed += (_, _) =>
                {
                    if (state.Generation != gen) return;
                    face.Clip = null;
                    state.ClipGeo = null;
                };
                geo.BeginAnimation(RectangleGeometry.RectProperty, clipAnim);
            }
            else
            {
                face.Clip = null;
                state.ClipGeo = null;
            }
        }
        else
        {
            face.Clip = null;
            state.ClipGeo = null;
        }

        if (interior is not null && motion is not PanelMotion.NativePreview)
        {
            state.InteriorTranslate ??= new TranslateTransform();
            state.InteriorTranslate.Y = 5.0 * dir;
            interior.Opacity = 0.0;
            interior.RenderTransform = state.InteriorTranslate;

            var intFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(SilkInteriorOpenFadeMs))
            {
                EasingFunction = EaseOutCubic,
                FillBehavior = FillBehavior.HoldEnd
            };
            intFade.Completed += (_, _) =>
            {
                if (state.Generation != gen) return;
                interior.Opacity = 1.0;
                interior.BeginAnimation(UIElement.OpacityProperty, null);
            };
            interior.BeginAnimation(UIElement.OpacityProperty, intFade);

            var intMove = new DoubleAnimation(5.0 * dir, 0.0, TimeSpan.FromMilliseconds(SilkInteriorOpenMs))
            {
                EasingFunction = EaseOutCubic,
                FillBehavior = FillBehavior.HoldEnd
            };
            intMove.Completed += (_, _) =>
            {
                if (state.Generation != gen) return;
                state.InteriorTranslate.Y = 0.0;
                state.InteriorTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            };
            state.InteriorTranslate.BeginAnimation(TranslateTransform.YProperty, intMove);
        }
    }

    /// <summary>
    /// Silk motion dismissal: 125 ms collapse back toward the originating dock pill with HoldEnd (no flash).
    /// </summary>
    public static void AnimateDismiss(
        FrameworkElement face,
        DockEdge edge,
        Action onCompleted,
        double anchorOriginX = 0.5,
        PanelMotion motion = PanelMotion.Popover,
        bool useClip = true,
        FrameworkElement? interior = null)
    {
        var state = MotionStates.GetValue(face, _ => new MotionState());
        int gen = ++state.Generation;

        if (!ShouldAnimate(face))
        {
            state.IsDismissing = false;
            Cancel(face);
            onCompleted();
            return;
        }

        state.IsDismissing = true;
        double dir = edge == DockEdge.Bottom ? 1.0 : -1.0;
        double travelY = ComputeTravelY(motion, edge);
        state.Edge = edge;
        state.AnchorOriginX = anchorOriginX;
        state.Motion = motion;
        state.UseClip = useClip;
        state.Interior = interior;
        state.TravelY = travelY;

        double curOpacity = face.Opacity;
        double curY = ReferenceEquals(face.RenderTransform, state.Translate) ? state.Translate.Y : 0.0;
        bool vortex = motion is not (PanelMotion.NativePreview or PanelMotion.Label);
        var dur = TimeSpan.FromMilliseconds(vortex ? VortexCloseMs : SilkCloseMs);
        if (vortex)
        {
            double width = ResolveSize(face).Width;
            bool pullLeft = anchorOriginX <= 0.5;
            double originX = pullLeft ? 0.0 : 1.0;
            double originY = edge == DockEdge.Bottom ? 1.0 : 0.0;
            face.RenderTransformOrigin = new Point(originX, originY);
            state.VortexGroup ??= new TransformGroup();
            state.VortexGroup.Children.Clear();
            state.VortexGroup.Children.Add(state.VortexScale);
            state.VortexGroup.Children.Add(state.VortexSkew);
            state.VortexGroup.Children.Add(state.VortexRotate);
            state.VortexGroup.Children.Add(state.VortexX);
            state.VortexGroup.Children.Add(state.Translate);
            face.RenderTransform = state.VortexGroup;

            double pullX = (pullLeft ? 1.0 : -1.0) * Math.Clamp(width * 0.38, 42.0, 180.0);
            state.VortexScale.ScaleX = 1.0;
            state.VortexScale.ScaleY = 1.0;
            state.VortexSkew.AngleX = 0.0;
            state.VortexRotate.Angle = 0.0;
            state.VortexX.X = 0.0;
            face.Clip = null;
            state.ClipGeo = null;

            state.VortexScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(1.0, 0.08, dur) { EasingFunction = SilkCloseEase, FillBehavior = FillBehavior.HoldEnd });
            state.VortexScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(1.0, 0.22, dur) { EasingFunction = SilkCloseEase, FillBehavior = FillBehavior.HoldEnd });
            state.VortexSkew.BeginAnimation(SkewTransform.AngleXProperty,
                new DoubleAnimation(0.0, pullLeft ? -18.0 : 18.0, dur) { EasingFunction = SilkCloseEase, FillBehavior = FillBehavior.HoldEnd });
            state.VortexRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0.0, pullLeft ? -12.0 : 12.0, dur) { EasingFunction = SilkCloseEase, FillBehavior = FillBehavior.HoldEnd });
            state.VortexX.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0.0, pullX, dur) { EasingFunction = SilkCloseEase, FillBehavior = FillBehavior.HoldEnd });
        }
        else
        {
            face.RenderTransform = state.Translate;
        }

        var fade = new DoubleAnimation(curOpacity, 0.0, vortex ? TimeSpan.FromMilliseconds(120) : dur)
        {
            EasingFunction = SilkCloseEase,
            FillBehavior = FillBehavior.HoldEnd,
            BeginTime = vortex ? TimeSpan.FromMilliseconds(75) : TimeSpan.Zero
        };
        fade.Completed += (_, _) =>
        {
            if (state.Generation != gen) return;
            state.IsDismissing = false;
            onCompleted();
        };
        face.BeginAnimation(UIElement.OpacityProperty, fade);

        if (Math.Abs(travelY) > 0.01 || Math.Abs(curY) > 0.01)
        {
            var move = new DoubleAnimation(curY, travelY, dur)
            {
                EasingFunction = SilkCloseEase,
                FillBehavior = FillBehavior.HoldEnd
            };
            state.Translate.BeginAnimation(TranslateTransform.YProperty, move);

        }

        if (useClip && !vortex && motion is not (PanelMotion.NativePreview or PanelMotion.Label))
        {
            var (w, h) = ResolveSize(face);
            if (w >= 24 && h >= 24)
            {
                double r = face is Border b ? Math.Min(b.CornerRadius.TopLeft, Math.Min(w, h) / 2.0) : 16.0;
                var openRect = new Rect(0, 0, w, h);
                var seedRect = ComputeSeedRect(w, h, edge, anchorOriginX, state.SeedWidth, state.SeedHeight);
                var startRect = state.ClipGeo?.Rect is { Width: > 0, Height: > 0 } existing ? existing : openRect;
                var geo = new RectangleGeometry(startRect, r, r);
                state.ClipGeo = geo;
                face.Clip = geo;
                var clipAnim = new RectAnimation(startRect, seedRect, dur)
                {
                    EasingFunction = SilkCloseEase,
                    FillBehavior = FillBehavior.HoldEnd
                };
                geo.BeginAnimation(RectangleGeometry.RectProperty, clipAnim);
            }
        }

        if (interior is not null && motion is not PanelMotion.NativePreview)
        {
            state.InteriorTranslate ??= new TranslateTransform();
            double curIntOp = interior.Opacity;
            double curIntY = ReferenceEquals(interior.RenderTransform, state.InteriorTranslate) ? state.InteriorTranslate.Y : 0.0;
            interior.RenderTransform = state.InteriorTranslate;
            var intDur = TimeSpan.FromMilliseconds(vortex ? 180 : SilkInteriorCloseMs);
            interior.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(curIntOp, 0.0, intDur)
            {
                EasingFunction = SilkCloseEase,
                BeginTime = vortex ? TimeSpan.FromMilliseconds(55) : TimeSpan.Zero,
                FillBehavior = FillBehavior.HoldEnd
            });
            state.InteriorTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(curIntY, 5.0 * dir, intDur)
            {
                EasingFunction = SilkCloseEase,
                FillBehavior = FillBehavior.HoldEnd
            });
        }
    }

    /// <summary>
    /// Smoothly reverses an in-progress dismissal back to the fully open state without snapping.
    /// </summary>
    public static bool ReverseDismiss(FrameworkElement face)
    {
        if (!MotionStates.TryGetValue(face, out var state) || !state.IsDismissing) return false;
        int gen = ++state.Generation;
        state.IsDismissing = false;

        if (!ShouldAnimate(face))
        {
            Cancel(face);
            return true;
        }

        double curOp = Math.Clamp(face.Opacity, 0.0, 1.0);
        double curY = state.Translate.Y;
        double remaining = Math.Clamp(1.0 - curOp, 0.25, 1.0);
        var openDur = TimeSpan.FromMilliseconds(Math.Clamp(SilkOpenMs * remaining, 65, SilkOpenMs));
        var fadeDur = TimeSpan.FromMilliseconds(Math.Clamp(SilkOpenFadeMs * remaining, 45, SilkOpenFadeMs));

        var fade = new DoubleAnimation(curOp, 1.0, fadeDur)
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.HoldEnd
        };
        fade.Completed += (_, _) =>
        {
            if (state.Generation != gen) return;
            face.Opacity = 1.0;
            face.BeginAnimation(UIElement.OpacityProperty, null);
        };
        face.BeginAnimation(UIElement.OpacityProperty, fade);

        var move = new DoubleAnimation(curY, 0.0, openDur)
        {
            EasingFunction = SilkOpenEase,
            FillBehavior = FillBehavior.HoldEnd
        };
        move.Completed += (_, _) =>
        {
            if (state.Generation != gen) return;
            state.Translate.Y = 0.0;
            state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
        };
        state.Translate.BeginAnimation(TranslateTransform.YProperty, move);

        if (state.VortexGroup is not null && ReferenceEquals(face.RenderTransform, state.VortexGroup))
        {
            face.RenderTransformOrigin = new Point(.5, .5);
            state.VortexScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(state.VortexScale.ScaleX, 1.0, openDur) { EasingFunction = SilkOpenEase, FillBehavior = FillBehavior.HoldEnd });
            state.VortexScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(state.VortexScale.ScaleY, 1.0, openDur) { EasingFunction = SilkOpenEase, FillBehavior = FillBehavior.HoldEnd });
            state.VortexSkew.BeginAnimation(SkewTransform.AngleXProperty,
                new DoubleAnimation(state.VortexSkew.AngleX, 0.0, openDur) { EasingFunction = SilkOpenEase, FillBehavior = FillBehavior.HoldEnd });
            state.VortexRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(state.VortexRotate.Angle, 0.0, openDur) { EasingFunction = SilkOpenEase, FillBehavior = FillBehavior.HoldEnd });
            var vortexX = new DoubleAnimation(state.VortexX.X, 0.0, openDur)
            {
                EasingFunction = SilkOpenEase,
                FillBehavior = FillBehavior.HoldEnd
            };
            vortexX.Completed += (_, _) =>
            {
                if (state.Generation != gen) return;
                state.VortexX.X = 0.0;
                state.VortexX.BeginAnimation(TranslateTransform.XProperty, null);
                face.RenderTransformOrigin = new Point(.5, .5);
                face.RenderTransform = state.Translate;
            };
            state.VortexX.BeginAnimation(TranslateTransform.XProperty, vortexX);
        }

        if (state.ClipGeo is { } geo)
        {
            var (w, h) = ResolveSize(face);
            if (w >= 24 && h >= 24)
            {
                var startRect = geo.Rect;
                var openRect = new Rect(0, 0, w, h);
                var clipAnim = new RectAnimation(startRect, openRect, openDur)
                {
                    EasingFunction = SilkOpenEase,
                    FillBehavior = FillBehavior.HoldEnd
                };
                clipAnim.Completed += (_, _) =>
                {
                    if (state.Generation != gen) return;
                    face.Clip = null;
                    state.ClipGeo = null;
                };
                geo.BeginAnimation(RectangleGeometry.RectProperty, clipAnim);
            }
            else
            {
                face.Clip = null;
                state.ClipGeo = null;
            }
        }

        if (state.Interior is { } interior && state.InteriorTranslate is { } intTrans)
        {
            var intFade = new DoubleAnimation(interior.Opacity, 1.0, fadeDur)
            {
                EasingFunction = EaseOutCubic,
                FillBehavior = FillBehavior.HoldEnd
            };
            intFade.Completed += (_, _) =>
            {
                if (state.Generation != gen) return;
                interior.Opacity = 1.0;
                interior.BeginAnimation(UIElement.OpacityProperty, null);
            };
            interior.BeginAnimation(UIElement.OpacityProperty, intFade);

            var intMove = new DoubleAnimation(intTrans.Y, 0.0, openDur)
            {
                EasingFunction = EaseOutCubic,
                FillBehavior = FillBehavior.HoldEnd
            };
            intMove.Completed += (_, _) =>
            {
                if (state.Generation != gen) return;
                intTrans.Y = 0.0;
                intTrans.BeginAnimation(TranslateTransform.YProperty, null);
            };
            intTrans.BeginAnimation(TranslateTransform.YProperty, intMove);
        }

        return true;
    }

    /// <summary>
    /// Subtle Silk tab-switch transition: 135 ms ease-out fade (0.18 -> 1.0) and 3px vertical settle.
    /// </summary>
    public static void AnimateContentSwap(FrameworkElement body)
    {
        if (!ShouldAnimate(body))
        {
            body.BeginAnimation(UIElement.OpacityProperty, null);
            body.Opacity = 1.0;
            if (body.RenderTransform is TranslateTransform existing)
            {
                existing.BeginAnimation(TranslateTransform.YProperty, null);
                existing.Y = 0.0;
            }
            return;
        }

        var state = MotionStates.GetValue(body, _ => new MotionState());
        int gen = ++state.Generation;
        body.RenderTransform = state.Translate;
        var dur = TimeSpan.FromMilliseconds(SilkSwapMs);

        var fade = new DoubleAnimation(0.18, 1.0, dur)
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.HoldEnd
        };
        fade.Completed += (_, _) =>
        {
            if (state.Generation != gen) return;
            body.Opacity = 1.0;
            body.BeginAnimation(UIElement.OpacityProperty, null);
        };
        var move = new DoubleAnimation(3.0, 0.0, dur)
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.HoldEnd
        };
        move.Completed += (_, _) =>
        {
            if (state.Generation != gen) return;
            state.Translate.Y = 0.0;
            state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
        };

        body.BeginAnimation(UIElement.OpacityProperty, fade);
        state.Translate.BeginAnimation(TranslateTransform.YProperty, move);
    }

    public static bool Project(Window host, Border face, NativeMethods.RECT anchor, Size? fixedSize = null, bool enabled = true, Action? onResized = null)
    {
        if (!enabled) return false;
        double offset = ComputeEdgeBias(anchor);
        if (Math.Abs(offset) < .08 || SystemParameters.HighContrast || RenderCapability.Tier == 0) return false;
        face.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = fixedSize ?? face.DesiredSize;
        if (size.Width <= 0 || size.Height <= 0) return false;

        // Refined ±10° inward optical tilt for side panels when enabled.
        double angle = Math.Clamp(offset * 13, -10, 10) * Math.PI / 180;
        double x = Math.Cos(angle), z = Math.Sin(angle), h = size.Height / size.Width;
        const double distance = 4.0;
        double near = distance - Math.Abs(z);
        var scene = new Viewport3D
        {
            Width = size.Width, Height = size.Height,
            Camera = new PerspectiveCamera(new Point3D(0, 0, distance), new Vector3D(0, 0, -1),
                new Vector3D(0, 1, 0), 360 * Math.Atan(1.04 / near) / Math.PI)
        };
        scene.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
        var material = new DiffuseMaterial(Brushes.White);
        Viewport2DVisual3D.SetIsVisualHostMaterial(material, true);
        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection { new(-x, h, -z), new(-x, -h, -z), new(x, -h, z), new(x, h, z) },
            TextureCoordinates = new PointCollection { new(0, 0), new(0, 1), new(1, 1), new(1, 0) },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 }
        };
        var panel = new Viewport2DVisual3D
        {
            Geometry = mesh,
            Material = material
        };
        scene.Children.Add(panel);
        host.Content = null;
        if (fixedSize.HasValue)
        {
            face.Width = fixedSize.Value.Width;
            face.Height = fixedSize.Value.Height;
        }
        else
        {
            face.Width = double.NaN;
            face.Height = double.NaN;
        }
        panel.Visual = face;
        host.Content = scene;

        if (!fixedSize.HasValue)
        {
            if (ActiveResizeHandlers.Remove(face, out var oldHandler))
                face.SizeChanged -= oldHandler;

            SizeChangedEventHandler onSizeChanged = (_, _) =>
            {
                double w = face.ActualWidth;
                double hPx = face.ActualHeight;
                if (w <= 1 || hPx <= 1) return;
                if (Math.Abs(w - scene.Width) <= 0.5 && Math.Abs(hPx - scene.Height) <= 0.5) return;
                scene.Width = w;
                scene.Height = hPx;
                double nh = hPx / w;
                mesh.Positions = new Point3DCollection { new(-x, nh, -z), new(-x, -nh, -z), new(x, -nh, z), new(x, nh, z) };
                if (onResized is not null)
                    host.Dispatcher.InvokeAsync(onResized, System.Windows.Threading.DispatcherPriority.Loaded);
            };
            ActiveResizeHandlers[face] = onSizeChanged;
            face.SizeChanged += onSizeChanged;
            host.Closed += (_, _) =>
            {
                if (ActiveResizeHandlers.Remove(face, out var h))
                    face.SizeChanged -= h;
            };
        }
        return true;
    }
}
