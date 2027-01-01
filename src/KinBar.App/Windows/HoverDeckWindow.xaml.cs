using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Windows;

public partial class HoverDeckWindow : Window
{
    public event Action? PointerEntered;
    public event Action? PointerLeft;

    private IntPtr _hwnd;
    public IntPtr Hwnd => _hwnd;
    private uint _acrylicTint = 0x06101B2Bu;
    private bool _acrylicSupported = true;

    private NativeMethods.RECT _anchor;
    private DockEdge _edge;
    private double _lastOriginX = 0.5;
    private int _hideToken;
    private bool _isProjected;
    private bool _isDismissing;
    private PanelMotion _lastMotion = PanelMotion.Popover;
    private double _seedWidth = 68.0;
    private double _seedHeight = 18.0;
    private readonly Func<bool> _usePanelTilt;
    private readonly bool _layeredMode;

    internal bool IsDismissing => _isDismissing;
    private FrameworkElement AnimatedTarget => _isProjected && Content is Viewport3D scene ? scene : CardBorder;

    public HoverDeckWindow(bool nativePreview = false, Func<bool>? usePanelTilt = null, bool layered = false)
    {
        _usePanelTilt = usePanelTilt ?? (() => false);
        _layeredMode = layered;
        InitializeComponent();
        Resources["TransparentLabel"] = Brushes.Transparent;
        if (nativePreview)
        {
            CardBorder.CornerRadius = new CornerRadius(8);
        }
        else if (layered)
        {
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
            AllowsTransparency = true;
        }
        SizeChanged += (_, _) =>
        {
            if (IsVisible && _hwnd != IntPtr.Zero) PositionCard(_anchor, _edge);
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget is not null)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }
        if (AllowsTransparency)
        {
            DwmGlassHelper.ConfigureToolWindow(_hwnd, noActivate: true);
            CardBorder.SetResourceReference(Border.BackgroundProperty, "Kin.SurfaceElevatedBrush");
            return;
        }
        _acrylicSupported = DwmGlassHelper.ApplyAcrylicCapsuleChrome(_hwnd, useRoundedCorners: true, noActivate: true, acrylicTintAbgr: _acrylicTint);
        CardBorder.SetResourceReference(
            Border.BackgroundProperty,
            _acrylicSupported ? "Kin.SurfaceElevatedBrush" : "Kin.SurfaceFallbackBrush");
    }

    public void UpdateAcrylicTint(uint tint)
    {
        _acrylicTint = tint;
        if (!AllowsTransparency && _hwnd != IntPtr.Zero)
        {
            CardBorder.UpdateTint(_hwnd, tint);
        }
    }

    public void ShowCard(UIElement content, NativeMethods.RECT anchorRect, DockEdge edge)
    {
        _hideToken++;
        _isDismissing = false;
        _anchor = anchorRect;
        _edge = edge;
        PanelPerspective.Cancel(AnimatedTarget);
        PanelPerspective.Cancel(CardBorder);
        PanelPerspective.Reset(this, CardBorder);
        _isProjected = false;
        CardBorder.BeginAnimation(OpacityProperty, null);
        CardBorder.Opacity = 1;
        CardBorder.RenderTransform = Transform.Identity;
        CardBorder.Clip = null;
        CardContent.BeginAnimation(OpacityProperty, null);
        CardContent.Opacity = 1;
        CardContent.RenderTransform = Transform.Identity;
        bool label = content is HoverCards.AppPreviewCard && AllowsTransparency;
        bool compactTray = content is HoverCards.TrayOverflowCard;
        bool compactCard = content is HoverCards.HardwareMonitorCard
            or HoverCards.ResourceGlanceCard
            or HoverCards.ClockDetailCard
            or HoverCards.SystemPowerMenuCard
            or StackPanel;
        CardBorder.Padding = label ? new Thickness(6)
            : compactTray ? new Thickness(10)
            : compactCard ? new Thickness(13)
            : new Thickness(18);
        CardBorder.SetResourceReference(Border.BackgroundProperty, label ? "TransparentLabel" :
            _acrylicSupported ? "Kin.SurfaceElevatedBrush" : "Kin.SurfaceFallbackBrush");
        CardBorder.BorderThickness = label ? new Thickness(0) : new Thickness(1);
        if (AllowsTransparency && !label)
        {
            double r = TryFindResource("Kin.CapsuleCornerRadius") is CornerRadius cr ? Math.Min(cr.TopLeft, 16) : 14;
            CardBorder.CornerRadius = new CornerRadius(content is HoverCards.CenterDeckCard ? 25 : r);
        }
        Lip.Visibility = label ? Visibility.Collapsed : Visibility.Visible;
        CardContent.Content = content;
        bool tilt = _layeredMode && _usePanelTilt();
        bool wantProject = AllowsTransparency && !label && content is not HoverCards.CenterDeckCard && tilt;
        if (wantProject)
            _isProjected = PanelPerspective.Project(this, CardBorder, anchorRect, enabled: true, onResized: () =>
            {
                if (IsVisible && _hwnd != IntPtr.Zero) PositionCard(_anchor, _edge);
            });
        UpdateLayout();

        if (!IsVisible) Show();
        UpdateLayout();
        PositionCard(anchorRect, edge);
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && _hwnd != IntPtr.Zero) PositionCard(_anchor, _edge);
        }, System.Windows.Threading.DispatcherPriority.Loaded);

        PanelMotion motion = !AllowsTransparency
            ? PanelMotion.NativePreview
            : label
                ? PanelMotion.Label
                : content is HoverCards.CenterDeckCard
                    ? PanelMotion.CommandCenter
                    : PanelMotion.Popover;
        _lastMotion = motion;
        bool useClip = AllowsTransparency && !_isProjected && motion is not (PanelMotion.NativePreview or PanelMotion.Label);
        PanelPerspective.AnimateEntrance(
            AnimatedTarget,
            edge,
            motion,
            _lastOriginX,
            useClip,
            useClip ? CardContent : null,
            _seedWidth,
            _seedHeight);
        if (!label)
            CardBorder.PlayPrismSweep();
    }

    private void PositionCard(NativeMethods.RECT anchorRect, DockEdge edge)
    {
        MonitorBounds target = DwmGlassHelper.ForAnchor(anchorRect);
        int anchorCx = (anchorRect.Left + anchorRect.Right) / 2;

        // Query target monitor DPI rather than the window's prior monitor DPI.
        var (dpiScaleX, dpiScaleY) = PanelPerspective.GetMonitorDpi(target, this);
        _seedWidth = Math.Clamp((anchorRect.Right - anchorRect.Left) / dpiScaleX, 24.0, 180.0);
        _seedHeight = Math.Clamp((anchorRect.Bottom - anchorRect.Top) / dpiScaleY, 18.0, 96.0);
        bool commandCenter = CardContent.Content is HoverCards.CenterDeckCard;
        double widthPx = (ActualWidth > 0 ? ActualWidth : 300) * dpiScaleX;
        double heightPx = (ActualHeight > 0 ? ActualHeight : 200) * dpiScaleY;

        double targetX = anchorCx - widthPx / 2.0;
        double targetY = edge == DockEdge.Bottom
            ? anchorRect.Top - heightPx - (commandCenter ? 0 : 8 * dpiScaleY)
            : anchorRect.Bottom + (commandCenter ? 0 : 8 * dpiScaleY);

        (double cx, double cy) = LayoutPersistenceService.ClampToAvailableMonitors(
            targetX, targetY, widthPx, heightPx, [target]);
        _lastOriginX = widthPx > 1 ? Math.Clamp((anchorCx - cx) / widthPx, 0.1, 0.9) : 0.5;

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                (int)Math.Round(cx),
                (int)Math.Round(cy),
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
    }

    internal bool CancelDismissAndReverse()
    {
        if (!_isDismissing || !IsVisible) return false;
        _hideToken++;
        _isDismissing = false;
        return PanelPerspective.ReverseDismiss(AnimatedTarget);
    }

    public void HideCardAnimated()
    {
        if (!IsVisible)
        {
            HideCard();
            return;
        }
        if (_isDismissing) return;
        _isDismissing = true;
        int token = ++_hideToken;
        bool useClip = AllowsTransparency && !_isProjected && _lastMotion is not (PanelMotion.NativePreview or PanelMotion.Label);
        FrameworkElement? interior = useClip ? CardContent : null;
        if (_lastMotion is not (PanelMotion.NativePreview or PanelMotion.Label))
            CardBorder.PlayPrismVortex(_lastOriginX <= 0.5, _edge);
        PanelPerspective.AnimateDismiss(AnimatedTarget, _edge, () =>
        {
            if (token != _hideToken) return;
            _isDismissing = false;
            HideCard();
        }, _lastOriginX, _lastMotion, useClip, interior);
    }

    public void HideCard()
    {
        _hideToken++;
        _isDismissing = false;
        PanelPerspective.Cancel(AnimatedTarget);
        PanelPerspective.Cancel(CardBorder);
        CardBorder.BeginAnimation(OpacityProperty, null);
        CardBorder.Opacity = 1;
        CardBorder.RenderTransform = Transform.Identity;
        CardBorder.Clip = null;
        CardContent.BeginAnimation(OpacityProperty, null);
        CardContent.Opacity = 1;
        CardContent.RenderTransform = Transform.Identity;
        if (IsVisible)
        {
            Hide();
        }
        PanelPerspective.Reset(this, CardBorder);
        _isProjected = false;
        CardContent.Content = null;
    }

    private void OnDeckMouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke();
    private void OnDeckMouseLeave(object sender, MouseEventArgs e) => PointerLeft?.Invoke();
}
