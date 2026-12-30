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
    private readonly Func<bool> _usePanelTilt;
    private readonly bool _layeredMode;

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
        _anchor = anchorRect;
        _edge = edge;
        CardBorder.BeginAnimation(OpacityProperty, null);
        CardBorder.Opacity = 1;
        CardBorder.RenderTransform = Transform.Identity;
        PanelPerspective.Reset(this, CardBorder);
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
            CardBorder.CornerRadius = new CornerRadius(r);
        }
        Lip.Visibility = label ? Visibility.Collapsed : Visibility.Visible;
        CardContent.Content = content;
        bool tilt = _layeredMode && _usePanelTilt();
        if (AllowsTransparency && !label && content is not HoverCards.CenterDeckCard && tilt)
            PanelPerspective.Project(this, CardBorder, anchorRect, enabled: true, onResized: () =>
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
        if (!label && !tilt)
        {
            PanelMotion motion = content is HoverCards.CenterDeckCard ? PanelMotion.CommandCenter : PanelMotion.Popover;
            PanelPerspective.AnimateEntrance(CardBorder, edge, motion, _lastOriginX);
        }
    }

    private void PositionCard(NativeMethods.RECT anchorRect, DockEdge edge)
    {
        var monitors = DwmGlassHelper.GetMonitors();
        MonitorBounds target = DwmGlassHelper.GetPrimaryMonitor();
        int anchorCx = (anchorRect.Left + anchorRect.Right) / 2;
        int anchorCy = (anchorRect.Top + anchorRect.Bottom) / 2;
        foreach (var m in monitors)
        {
            if (anchorCx >= m.MonitorRect.Left && anchorCx < m.MonitorRect.Right &&
                anchorCy >= m.MonitorRect.Top && anchorCy < m.MonitorRect.Bottom)
            {
                target = m;
                break;
            }
        }

        // Convert desired size to physical pixels for accurate positioning
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double widthPx = (ActualWidth > 0 ? ActualWidth : 300) * dpi.DpiScaleX;
        double heightPx = (ActualHeight > 0 ? ActualHeight : 200) * dpi.DpiScaleY;

        double targetX = anchorCx - widthPx / 2.0;
        double targetY = edge == DockEdge.Bottom
            ? anchorRect.Top - heightPx - 8 * dpi.DpiScaleY
            : anchorRect.Bottom + 8 * dpi.DpiScaleY;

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

    public void HideCardAnimated()
    {
        if (!IsVisible)
        {
            HideCard();
            return;
        }
        int token = ++_hideToken;
        PanelPerspective.AnimateDismiss(CardBorder, _edge, () =>
        {
            if (token != _hideToken) return;
            HideCard();
        }, _lastOriginX);
    }

    public void HideCard()
    {
        _hideToken++;
        CardBorder.BeginAnimation(OpacityProperty, null);
        CardBorder.Opacity = 1;
        CardBorder.RenderTransform = Transform.Identity;
        if (IsVisible)
        {
            Hide();
        }
        PanelPerspective.Reset(this, CardBorder);
        CardContent.Content = null;
    }

    private void OnDeckMouseEnter(object sender, MouseEventArgs e) => PointerEntered?.Invoke();
    private void OnDeckMouseLeave(object sender, MouseEventArgs e) => PointerLeft?.Invoke();
}
