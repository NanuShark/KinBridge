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
    Settings
}

internal static class PanelPerspective
{
    private static readonly Dictionary<Border, SizeChangedEventHandler> ActiveResizeHandlers = [];

    public static void Reset(Window host, Border face)
    {
        if (ActiveResizeHandlers.Remove(face, out var handler))
            face.SizeChanged -= handler;
        if (host.Content is not Viewport3D scene) return;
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

    /// <summary>
    /// iPadOS-style anchor-origin fluid expansion (critically damped exponential settle, zero cartoony bounce).
    /// </summary>
    public static void AnimateEntrance(FrameworkElement face, DockEdge edge, PanelMotion motion = PanelMotion.Popover, double anchorOriginX = 0.5)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            face.Opacity = 1;
            return;
        }

        double dir = edge == DockEdge.Bottom ? 1.0 : -1.0;
        double originX = motion == PanelMotion.Settings ? 0.92 : Math.Clamp(anchorOriginX, 0.1, 0.9);
        double startSx, startSy, startX, startY;
        int durationMs;

        switch (motion)
        {
            case PanelMotion.CommandCenter:
                startSx = 0.84; startSy = 0.80; startX = 0; startY = 12 * dir;
                durationMs = 240;
                break;

            case PanelMotion.Drawer:
                startSx = 0.88; startSy = 0.86; startX = 0; startY = 14 * dir;
                durationMs = 230;
                break;

            case PanelMotion.Settings:
                startSx = 0.88; startSy = 0.88; startX = 8; startY = 10 * dir;
                durationMs = 225;
                break;

            default:
                startSx = 0.82; startSy = 0.82; startX = 0; startY = 10 * dir;
                durationMs = 215;
                break;
        }

        face.RenderTransformOrigin = new Point(originX, edge == DockEdge.Bottom ? 1.0 : 0.0);
        var group = new TransformGroup();
        var scale = new ScaleTransform(startSx, startSy);
        var translate = new TranslateTransform(startX, startY);
        group.Children.Add(scale);
        group.Children.Add(translate);
        face.RenderTransform = group;

        var duration = TimeSpan.FromMilliseconds(durationMs);
        var fluidEase = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5.2 };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        face.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(115)) { EasingFunction = fadeEase, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(startSx, 1.0, duration) { EasingFunction = fluidEase });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(startSy, 1.0, duration) { EasingFunction = fluidEase });
        if (Math.Abs(startX) > 0.01)
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0, duration) { EasingFunction = fluidEase });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0, duration) { EasingFunction = fluidEase });

        if (face is GlassFrame glass)
        {
            glass.PlayPrismSweep();
        }
    }

    /// <summary>
    /// Smooth iPadOS collapse back toward the originating dock pill on dismiss.
    /// </summary>
    public static void AnimateDismiss(FrameworkElement face, DockEdge edge, Action onCompleted, double anchorOriginX = 0.5)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            onCompleted();
            return;
        }

        double dir = edge == DockEdge.Bottom ? 1.0 : -1.0;
        face.RenderTransformOrigin = new Point(Math.Clamp(anchorOriginX, 0.1, 0.9), edge == DockEdge.Bottom ? 1.0 : 0.0);
        var group = new TransformGroup();
        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0, 0);
        group.Children.Add(scale);
        group.Children.Add(translate);
        face.RenderTransform = group;

        var dur = TimeSpan.FromMilliseconds(135);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(face.Opacity, 0.0, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            face.Opacity = 1.0;
            onCompleted();
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 0.92, dur) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.92, dur) { EasingFunction = ease });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 7 * dir, dur) { EasingFunction = ease });
        face.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public static void Project(Window host, Border face, NativeMethods.RECT anchor, Size? fixedSize = null, bool enabled = true, Action? onResized = null)
    {
        if (!enabled) return;
        double offset = ComputeEdgeBias(anchor);
        if (Math.Abs(offset) < .08 || SystemParameters.HighContrast || RenderCapability.Tier == 0) return;
        face.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = fixedSize ?? face.DesiredSize;
        if (size.Width <= 0 || size.Height <= 0) return;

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
        }
    }
}
