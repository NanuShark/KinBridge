using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CoreKin.UI.Tokens;
using KinBar.Core.Interop;

namespace KinBar.App.Windows;

/// <summary>Optical layers drawn behind the controls on a transparent layered window.</summary>
public sealed class GlassFrame : Border
{
    private Window? _host;
    private LinearGradientBrush? _rim;
    private Pen[]? _rimPens;
    private Color? _featuredAccent;
    private LinearGradientBrush? _featuredWash;
    private Pen[]? _featuredPens;
    private Point _cursor;
    private static readonly LinearGradientBrush FilmBrush = MakeFilmBrush();
    private static LinearGradientBrush MakeFilmBrush()
    {
        var film = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        film.GradientStops.Add(new GradientStop(Color.FromArgb(10, 224, 248, 255), 0));
        film.GradientStops.Add(new GradientStop(Color.FromArgb(2, 192, 232, 255), .45));
        film.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 16, 48), .70));
        film.GradientStops.Add(new GradientStop(Color.FromArgb(7, 128, 218, 255), 1));
        film.Freeze();
        return film;
    }
    private static readonly LinearGradientBrush TopSpecularBrush = MakeTopSpecularBrush();
    private static LinearGradientBrush MakeTopSpecularBrush()
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.0));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0x78, 255, 255, 255), 0.25));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0x24, 255, 255, 255), 0.72));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
        b.Freeze();
        return b;
    }
    private Pen? _bottomBouncePen;
    private Color? _bottomBounceAccent;
    private static readonly DependencyProperty ShineProperty = DependencyProperty.Register(
        "Shine", typeof(double), typeof(GlassFrame), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty RippleProgressProperty = DependencyProperty.Register(
        "RippleProgress", typeof(double), typeof(GlassFrame), new FrameworkPropertyMetadata(-1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty PrismSweepProperty = DependencyProperty.Register(
        "PrismSweep", typeof(double), typeof(GlassFrame), new FrameworkPropertyMetadata(-1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty LivingProperty = DependencyProperty.Register(
        "Living", typeof(bool), typeof(GlassFrame), new FrameworkPropertyMetadata(false,
            FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((GlassFrame)d).UpdateShape()));

    private Color? _rippleTint;
    private Color? _prismTint;
    private bool _prismVortex;
    private bool _prismPullLeft;
    private KinBar.Core.Models.DockEdge _prismEdge;
    private double _edgeBias;

    public double EdgeBias
    {
        get => _edgeBias;
        set
        {
            double clamped = Math.Clamp(value, -1.0, 1.0);
            if (Math.Abs(_edgeBias - clamped) > 0.01)
            {
                _edgeBias = clamped;
                InvalidateVisual();
            }
        }
    }

    /// <summary>
    /// Sweeps a crisp specular comet ripple across the top & bottom glass rim (440ms, 0% idle CPU).
    /// </summary>
    public void PlayRimRipple(Color? tint = null)
    {
        if (!SystemParameters.ClientAreaAnimation || ActualWidth < 20 || TryFindResource("Kin.PowerSaver") is true)
        {
            return;
        }

        _rippleTint = tint;
        var anim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(440))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        anim.Completed += (_, _) =>
        {
            SetValue(RippleProgressProperty, -1d);
            _rippleTint = null;
        };
        BeginAnimation(RippleProgressProperty, anim);
    }

    /// <summary>
    /// Sweeps a diagonal spectral prism refraction band across the glass surface (460ms, 0% idle CPU).
    /// </summary>
    public void PlayPrismSweep(Color? tint = null)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || TryFindResource("Kin.PowerSaver") is true)
        {
            return;
        }

        _prismVortex = false;
        _prismTint = tint;
        var anim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(460))
        {
            EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 3.5 },
            FillBehavior = FillBehavior.Stop
        };
        anim.Completed += (_, _) =>
        {
            SetValue(PrismSweepProperty, -1d);
            _prismTint = null;
        };
        BeginAnimation(PrismSweepProperty, anim);
    }

    public void PlayPrismVortex(bool pullLeft, KinBar.Core.Models.DockEdge edge, Color? tint = null)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || TryFindResource("Kin.PowerSaver") is true)
        {
            return;
        }

        _prismVortex = true;
        _prismPullLeft = pullLeft;
        _prismEdge = edge;
        _prismTint = tint;
        var anim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        anim.Completed += (_, _) =>
        {
            SetValue(PrismSweepProperty, -1d);
            _prismTint = null;
            _prismVortex = false;
        };
        BeginAnimation(PrismSweepProperty, anim);
    }

    internal void Reveal(StackPanel rail)
    {
        if (Child is not Grid grid || ActualWidth < 48 || ActualHeight <= 0 || Clip != null) return;
        var logo = new System.Windows.Controls.Image
        {
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/KinBar.App;component/Assets/KinBar.png")),
            Width = 28, Height = 28, IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        grid.Children.Add(logo);
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        var mask = new RectangleGeometry(bounds, 24, 24);
        Clip = mask;
        var expand = new RectAnimation(new Rect((ActualWidth - 48) / 2, 0, 48, ActualHeight),
            bounds, TimeSpan.FromMilliseconds(440))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        expand.Completed += (_, _) =>
        {
            Clip = null;
            grid.Children.Remove(logo);
            rail.BeginAnimation(OpacityProperty, null);
        };
        mask.BeginAnimation(RectangleGeometry.RectProperty, expand);
        logo.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300)));
        rail.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420))
            { AccelerationRatio = 1 });
    }

    public GlassFrame()
    {
        RenderTransformOrigin = new Point(.5, .5);
        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(_scale);
        transformGroup.Children.Add(_lift);
        RenderTransform = transformGroup;
        PreviewMouseLeftButtonDown += (_, _) => { _pressed = true; ResizePill(); };
        AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) =>
        {
            _pressed = false;
            ResizePill();
        }), true);
        LostMouseCapture += (_, _) => { _pressed = false; ResizePill(); };
        MouseLeave += (_, _) => { _pressed = false; ResizePill(); };
        SetResourceReference(LivingProperty, "Kin.LivingGlass");
        Loaded += (_, _) =>
        {
            _host = Window.GetWindow(this);
            if (_host == null) return;
            _host.LocationChanged += Moved;
            _host.SizeChanged += Resized;
            _host.IsVisibleChanged += HostVisibilityChanged;
            _host.PreviewMouseMove += Track;
            _host.MouseLeave += Leave;
            InvalidateVisual();
            UpdateShape();
        };
        Unloaded += (_, _) =>
        {
            if (_host == null) return;
            _host.LocationChanged -= Moved;
            _host.SizeChanged -= Resized;
            _host.IsVisibleChanged -= HostVisibilityChanged;
            _host.PreviewMouseMove -= Track;
            _host.MouseLeave -= Leave;
            _host = null;
        };
    }

    public bool PressScaleEnabled { get; set; } = true;

    private readonly ScaleTransform _scale = new(1.0, 1.0);
    private readonly TranslateTransform _lift = new(0, 0);
    private bool _pressed, _selected;
    private void ResizePill()
    {
        if (!PressScaleEnabled) return;
        var duration = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 105 : 0);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        // Ultra-subtle tactile press cue without shifting small controls off the pointer.
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(_pressed ? 0.995 : 1.0, duration) { EasingFunction = ease });
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(_pressed ? 0.992 : 1.0, duration) { EasingFunction = ease });
    }

    private KinBar.Core.Models.DockEdge _selectedEdge = KinBar.Core.Models.DockEdge.Bottom;

    public static GlassFrame? Select(FrameworkElement? anchor, bool active, KinBar.Core.Models.DockEdge edge = KinBar.Core.Models.DockEdge.Bottom)
    {
        if (anchor == null) return null;
        for (DependencyObject? parent = anchor; parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is GlassFrame frame)
            {
                bool changed = frame._selected != active;
                frame._selected = active;
                frame._selectedEdge = edge;
                frame.ResizePill();
                frame.InvalidateVisual();
                return frame;
            }
        return null;
    }

    private bool _featured;
    public bool Featured
    {
        get => _featured;
        set
        {
            if (_featured == value) return;
            _featured = value;
            InvalidateVisual();
        }
    }

    private bool Living => (bool)GetValue(LivingProperty);
    private void Moved(object? sender, EventArgs e) { _rim = null; _rimPens = null; InvalidateVisual(); }
    private void HostVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) UpdateShape();
    }

    private void Resized(object sender, SizeChangedEventArgs e) => UpdateShape();

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurBehind
    {
        public uint Flags;
        public int Enabled;
        public IntPtr Region;
        public int TransitionOnMaximized;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref BlurBehind blur);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    internal void UpdateTint(IntPtr hwnd, uint tint)
    {
        var host = _host ?? Window.GetWindow(this);
        if (host is null || host.AllowsTransparency) return;
        DwmGlassHelper.UpdateAcrylicTint(hwnd, tint);
        UpdateShape();
    }

    private bool _regionPending;
    private void UpdateShape()
    {
        _rim = null;
        _rimPens = null;
        if (_regionPending || _host is not (CapsuleWindow or LinkedDockWindow or HoverDeckWindow) || _host.AllowsTransparency) return;
        // WindowChrome may replace the region while finishing the current resize.
        _regionPending = true;
        Dispatcher.InvokeAsync(ApplyNativeRegion, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ApplyNativeRegion()
    {
        _regionPending = false;
        // Match the native acrylic to the WPF border, including at fractional DPI.
        if (_host is not (CapsuleWindow or LinkedDockWindow or HoverDeckWindow) || _host.AllowsTransparency || _host.ActualWidth < 1 || _host.ActualHeight < 1) return;
        var hwnd = new WindowInteropHelper(_host).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(_host);
        if (!NativeMethods.GetWindowRect(hwnd, out var bounds) || bounds.Width <= 0 || bounds.Height <= 0) return;
        int width = bounds.Width, height = bounds.Height;
        int diameter = (int)Math.Min(Math.Min(width, height), Math.Round(2 * CornerRadius.TopLeft * dpi.DpiScaleX));
        var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, diameter, diameter);
        if (region == IntPtr.Zero) return;
        // DWM copies the region. Keep the HWND clip as well for compositors
        // that ignore the blur mask. SetWindowRgn takes ownership on success.
        const uint enable = 1, blurRegion = 2;
        var blur = new BlurBehind { Flags = enable | blurRegion, Enabled = 1, Region = region };
        _ = DwmEnableBlurBehindWindow(hwnd, ref blur);
        if (SetWindowRgn(hwnd, region, true) == 0) DeleteObject(region);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateShape();
    }

    private bool TryGetScreenPoint(double normX, out Point screenPt)
    {
        screenPt = default;
        var host = _host ?? Window.GetWindow(this);
        if (host is null) return false;
        if (host.Content is not System.Windows.Controls.Viewport3D)
        {
            try
            {
                screenPt = PointToScreen(new Point(normX * ActualWidth, ActualHeight / 2));
                return true;
            }
            catch (InvalidOperationException)
            {
                // Fall back to host window bounds below.
            }
        }

        var hwnd = new WindowInteropHelper(host).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var wr) || wr.Width <= 0)
            return false;
        screenPt = new Point(wr.Left + normX * wr.Width, (wr.Top + wr.Bottom) * 0.5);
        return true;
    }

    private void Track(object sender, MouseEventArgs e)
    {
        if (!Living || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || TryFindResource("Kin.PowerSaver") is true) return;
        if (_host is not null && _host.Content is System.Windows.Controls.Viewport3D)
        {
            double hw = _host.ActualWidth;
            double hh = _host.ActualHeight;
            if (double.IsNaN(hw) || double.IsNaN(hh) || hw <= 0 || hh <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
            var hp = e.GetPosition(_host);
            if (double.IsNaN(hp.X) || double.IsNaN(hp.Y)) return;
            double cx = Math.Clamp(hp.X / hw, 0, 1) * ActualWidth;
            double cy = Math.Clamp(hp.Y / hh, 0, 1) * ActualHeight;
            _cursor = new Point(cx, cy);
        }
        else
        {
            var pt = e.GetPosition(this);
            if (double.IsNaN(pt.X) || double.IsNaN(pt.Y)) return;
            _cursor = pt;
        }
        if (TryFindResource("Kin.ReactiveLight") is not true) return;
        if (GetAnimationBaseValue(ShineProperty) is 0d) Fade(1);
        InvalidateVisual();
    }

    private void Leave(object sender, MouseEventArgs e)
    {
        Fade(0);
    }
    private void Fade(double target)
    {
        double from = (double)GetValue(ShineProperty);
        SetValue(ShineProperty, target);
        BeginAnimation(ShineProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(target == 0 ? 220 : 100))
            { FillBehavior = FillBehavior.Stop });
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == CornerRadiusProperty) UpdateShape();
        if (e.Property == BackgroundProperty) { _rim = null; _rimPens = null; }
    }

    private LinearGradientBrush Reflection(Color accent)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        bool sample = TryFindResource("Kin.WallpaperEdges") is true && PresentationSource.FromVisual(this) != null;
        var screen = sample ? DwmGlassHelper.GetMonitors() : [];
        for (int i = 0; i <= 8; i++)
        {
            double t = i / 8d;
            Color c = accent;
            if (sample && TryGetScreenPoint(t, out var pt))
            {
                foreach (var display in screen)
                {
                    var r = display.MonitorRect;
                    if (pt.X < r.Left || pt.X >= r.Right || pt.Y < r.Top || pt.Y >= r.Bottom) continue;
                    c = WallpaperAccentSampler.SampleAt((pt.X - r.Left) / r.Width, (pt.Y - r.Top) / r.Height, accent);
                    break;
                }
            }
            c = WallpaperAccentSampler.MixColors(c, Colors.White, i is 1 or 7 ? .54 : .18);
            brush.GradientStops.Add(new GradientStop(c, t));
        }
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 4 || ActualHeight < 4) return;
        bool layered = _host is not null && _host.AllowsTransparency;
        bool layeredBar = layered && _host is (CapsuleWindow or LinkedDockWindow);
        bool layeredPanel = layered && _host is (HoverDeckWindow or AppDrawerWindow or SettingsFlyoutWindow or AiDashboard);
        var box = new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1);
        double radius = Math.Min(Math.Max(0, CornerRadius.TopLeft), Math.Min(box.Width, box.Height) / 2);
        if (Background is SolidColorBrush sb && sb.Color.A > 0)
        {
            byte minAlpha = layeredPanel ? (byte)0xDE : (layeredBar && !Living ? (byte)0x96 : (byte)0);
            if (minAlpha > sb.Color.A)
            {
                double a1 = sb.Color.A / 255.0;
                double target = minAlpha / 255.0;
                byte veilAlpha = (byte)Math.Clamp(Math.Round(((target - a1) / (1.0 - a1)) * 255.0), 1, 255);
                var veil = new SolidColorBrush(Color.FromArgb(veilAlpha, sb.Color.R, sb.Color.G, sb.Color.B));
                veil.Freeze();
                dc.DrawRoundedRectangle(veil, null, box, radius, radius);
            }
        }
        if (!Living && !Featured) return;
        if (Equals(Background, Brushes.Transparent) && BorderThickness == new Thickness(0)) return;
        var accent = TryFindResource("Kin.AccentColor") is Color c ? c : Colors.LightSkyBlue;
        bool clearBar = (_host is CapsuleWindow or LinkedDockWindow) && TryFindResource("Kin.ClearGlass") is true;
        if (Featured && !clearBar)
        {
            if (_featuredAccent != accent || _featuredWash is null || _featuredPens is null)
            {
                _featuredAccent = accent;
                var wash = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                wash.GradientStops.Add(new GradientStop(Color.FromArgb(0x16, accent.R, accent.G, accent.B), 0.0));
                wash.GradientStops.Add(new GradientStop(Color.FromArgb(0x03, accent.R, accent.G, accent.B), 0.5));
                wash.GradientStops.Add(new GradientStop(Color.FromArgb(0x0A, accent.R, accent.G, accent.B), 1.0));
                wash.Freeze();
                _featuredWash = wash;

                var brightened = WallpaperAccentSampler.MixColors(accent, Colors.White, 0.35);
                var rimGrad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                rimGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0xCC, brightened.R, brightened.G, brightened.B), 0.0));
                rimGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0x42, accent.R, accent.G, accent.B), 0.5));
                rimGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0x96, accent.R, accent.G, accent.B), 1.0));
                rimGrad.Freeze();

                _featuredPens =
                [
                    MakeFrozenPen(Color.FromArgb(20, accent.R, accent.G, accent.B), 8.0),
                    MakeFrozenPen(Color.FromArgb(46, accent.R, accent.G, accent.B), 3.2),
                    MakeFrozenPen(rimGrad, 1.5)
                ];
            }
            dc.DrawRoundedRectangle(_featuredWash, null, box, radius, radius);
            dc.PushClip(new RectangleGeometry(box, radius, radius));
            foreach (var pen in _featuredPens)
            {
                dc.DrawRoundedRectangle(null, pen, box, radius, radius);
            }
            dc.Pop();
        }
        if (_rim is null || _rimPens is null)
        {
            _rim = Reflection(accent);
            _rimPens =
            [
                MakeFrozenPen(_rim, 7.0),
                MakeFrozenPen(_rim, 3.0),
                MakeFrozenPen(_rim, 1.1)
            ];
        }
        if (_bottomBounceAccent != accent || _bottomBouncePen is null)
        {
            _bottomBounceAccent = accent;
            var bounce = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            bounce.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.0));
            bounce.GradientStops.Add(new GradientStop(Color.FromArgb(0x26, accent.R, accent.G, accent.B), 0.5));
            bounce.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0));
            bounce.Freeze();
            _bottomBouncePen = MakeFrozenPen(bounce, 1.0);
        }
        // Ultra-sheer diagonal crystal sheen letting always-live DWM Acrylic blur shine right through.
        dc.DrawRoundedRectangle(FilmBrush, null, box, radius, radius);
        dc.PushClip(new RectangleGeometry(box, radius, radius));
        for (int i = clearBar ? 2 : 0; i < _rimPens.Length; i++)
        {
            dc.PushOpacity(clearBar ? .24 : i == 0 ? .04 : i == 1 ? .09 : .42);
            dc.DrawRoundedRectangle(null, _rimPens[i], box, radius, radius);
            dc.Pop();
        }
        // Clean continuous top specular catch-light & soft bottom bounce line.
        double inset = Math.Min(radius, box.Width * 0.2);
        if (!clearBar && box.Width > inset * 2 + 8)
        {
            var topSpec = TryFindResource("Kin.RimLightBrush") as Brush ?? TopSpecularBrush;
            dc.DrawRectangle(topSpec, null, new Rect(box.Left + inset, box.Top + 0.8, box.Width - inset * 2, 1.2));
            dc.DrawLine(_bottomBouncePen, new Point(box.Left + inset, box.Bottom - 0.8), new Point(box.Right - inset, box.Bottom - 0.8));
        }
        if (Math.Abs(_edgeBias) > 0.08)
        {
            var biasBrush = new LinearGradientBrush
            {
                StartPoint = new Point(_edgeBias < 0 ? 1 : 0, 0.5),
                EndPoint = new Point(_edgeBias < 0 ? 0 : 1, 0.5)
            };
            biasBrush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(42, Math.Abs(_edgeBias) * 42), accent.R, accent.G, accent.B), 0.0));
            biasBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.45));
            biasBrush.Freeze();
            dc.DrawRoundedRectangle(biasBrush, null, box, radius, radius);
        }
        double ripple = (double)GetValue(RippleProgressProperty);
        if (ripple >= 0 && ripple <= 1)
        {
            Color rc = _rippleTint ?? accent;
            double fade = Math.Sin(ripple * Math.PI);
            double rx = box.Left + box.Width * ripple;
            var comet = new RadialGradientBrush(Colors.White, Color.FromArgb(0, rc.R, rc.G, rc.B))
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(rx, box.Top + 1),
                GradientOrigin = new Point(rx, box.Top + 1),
                RadiusX = Math.Max(68, box.Width * 0.22),
                RadiusY = 18
            };
            comet.Freeze();
            var cometPen = MakeFrozenPen(comet, 2.6);
            dc.PushOpacity(fade * 0.95);
            dc.DrawRoundedRectangle(null, cometPen, box, radius, radius);
            dc.Pop();
            dc.PushOpacity(fade * 0.35);
            dc.DrawEllipse(comet, null, new Point(rx, box.Top + 1), Math.Max(56, box.Width * 0.16), 8);
            dc.DrawEllipse(comet, null, new Point(rx, box.Bottom - 1), Math.Max(46, box.Width * 0.13), 6);
            dc.Pop();
        }
        if (_selected && PressScaleEnabled)
        {
            var activeWash = new SolidColorBrush(Color.FromArgb(0x18, accent.R, accent.G, accent.B));
            activeWash.Freeze();
            dc.DrawRoundedRectangle(activeWash, null,
                new Rect(box.Left + 2, box.Top + 2, Math.Max(0, box.Width - 4), Math.Max(0, box.Height - 4)),
                Math.Max(0, radius - 2), Math.Max(0, radius - 2));
            var haloPen = MakeFrozenPen(Color.FromArgb(0x9A, accent.R, accent.G, accent.B), 1.3);
            dc.DrawRoundedRectangle(null, haloPen, box, radius, radius);
        }
        double sweep = (double)GetValue(PrismSweepProperty);
        if (sweep >= 0 && sweep <= 1)
        {
            Color sc = _prismTint ?? accent;
            double fade = Math.Sin(sweep * Math.PI);
            if (_prismVortex)
            {
                double direction = _prismPullLeft ? -1.0 : 1.0;
                double targetX = _prismPullLeft ? box.Left : box.Right;
                double targetY = _prismEdge == KinBar.Core.Models.DockEdge.Bottom ? box.Bottom : box.Top;
                double arc = Math.Sin(sweep * Math.PI * 1.35) * box.Width * 0.16 * (1.0 - sweep);
                double cx = box.Left + box.Width * 0.5
                    + (targetX - (box.Left + box.Width * 0.5)) * sweep
                    + arc * direction;
                double cy = box.Top + box.Height * 0.5
                    + (targetY - (box.Top + box.Height * 0.5)) * sweep;
                double radiusX = Math.Max(10.0, box.Width * (0.25 - sweep * 0.18));
                double radiusY = Math.Max(5.0, box.Height * (0.72 - sweep * 0.52));
                var swirl = new RadialGradientBrush(
                    Color.FromArgb((byte)(fade * 90), 0xFF, 0xFF, 0xFF),
                    Color.FromArgb(0, sc.R, sc.G, sc.B))
                {
                    MappingMode = BrushMappingMode.Absolute,
                    Center = new Point(cx, cy),
                    GradientOrigin = new Point(cx - direction * radiusX * 0.35, cy),
                    RadiusX = radiusX,
                    RadiusY = radiusY
                };
                swirl.GradientStops.Insert(1, new GradientStop(Color.FromArgb((byte)(fade * 54), 0xC4, 0xA8, 0xFF), 0.34));
                swirl.Freeze();
                dc.PushOpacity(fade);
                dc.DrawEllipse(swirl, null, new Point(cx, cy), radiusX, radiusY);
                dc.PushTransform(new RotateTransform(direction * (24.0 + sweep * 70.0), cx, cy));
                var curlPen = MakeFrozenPen(Color.FromArgb((byte)(fade * 100), 0xD8, 0xF5, 0xFF), Math.Max(1.0, 1.5 - sweep));
                dc.DrawEllipse(null, curlPen, new Point(cx - direction * radiusX * 0.28, cy), radiusX * 0.72, radiusY * 0.52);
                dc.Pop();
                dc.Pop();
            }
            else
            {
                double band = 0.22;
                double center = -band + sweep * (1.0 + band * 2.0);
                var prism = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
                prism.GradientStops.Add(new GradientStop(Color.FromArgb(0, sc.R, sc.G, sc.B), Math.Clamp(center - band, 0, 1)));
                prism.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(fade * 34), sc.R, sc.G, sc.B), Math.Clamp(center - band * 0.45, 0, 1)));
                prism.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(fade * 28), 0xC4, 0xA8, 0xFF), Math.Clamp(center - band * 0.15, 0, 1)));
                prism.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(fade * 58), 0xFF, 0xFF, 0xFF), Math.Clamp(center, 0, 1)));
                prism.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(fade * 24), 0x80, 0xE6, 0xFF), Math.Clamp(center + band * 0.35, 0, 1)));
                prism.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), Math.Clamp(center + band, 0, 1)));
                prism.Freeze();
                dc.DrawRoundedRectangle(prism, null, box, radius, radius);
            }
            var flarePen = MakeFrozenPen(Color.FromArgb((byte)(fade * 95), 0xE8, 0xFA, 0xFF), 1.4);
            dc.DrawRoundedRectangle(null, flarePen, box, radius, radius);
        }
        double shine = (double)GetValue(ShineProperty);
        if (shine > 0 && TryFindResource("Kin.ReactiveLight") is true && SystemParameters.ClientAreaAnimation)
        {
            var light = new RadialGradientBrush(Colors.White, Color.FromArgb(0, accent.R, accent.G, accent.B))
            {
                MappingMode = BrushMappingMode.Absolute, Center = _cursor, GradientOrigin = _cursor,
                RadiusX = 110, RadiusY = 60
            };
            light.Freeze();
            var lightPen = MakeFrozenPen(light, 2.5);
            dc.PushOpacity(shine * .13);
            dc.DrawRectangle(light, null, box);
            dc.Pop();
            dc.PushOpacity(shine * .58);
            dc.DrawRoundedRectangle(null, lightPen, box, radius, radius);
            dc.Pop();
        }
        dc.Pop();
    }

    private static Pen MakeFrozenPen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return MakeFrozenPen(brush, thickness);
    }

    private static Pen MakeFrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
