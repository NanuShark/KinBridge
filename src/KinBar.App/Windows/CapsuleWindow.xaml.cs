using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KinBar.Core.Interop;

namespace KinBar.App.Windows;

/// <summary>
/// Standalone floating Acrylic mini-widget window used when a widget is unlinked from the main bar.
/// </summary>
public partial class CapsuleWindow : Window
{
    public string CapsuleId { get; }
    public IntPtr Hwnd { get; private set; }
    public bool IsDragging { get; private set; }

    public event Action<CapsuleWindow, NativeMethods.POINT>? DragStarted;
    public event Action<CapsuleWindow, NativeMethods.POINT>? DragMoved;
    public event Action<CapsuleWindow, NativeMethods.POINT>? DragEnded;
    public event Action<CapsuleWindow>? SnapBackRequested;
    public event Action? RelinkAllRequested;
    public event Action? OpenSettingsRequested;

    private bool _corinPulseRunning;
    private bool _locked;
    private bool _pinned;

    public CapsuleWindow(string capsuleId, string displayName, UIElement content)
    {
        InitializeComponent();
        CapsuleId = capsuleId;
        Title = $"KinBar · {displayName}";
        CapsuleContent.Content = content;
        Closing += (_, _) => StopCorinEdgePulse();
    }

    public void ReplaceContent(UIElement view) => CapsuleContent.Content = view;

    public void SetLocked(bool locked)
    {
        _locked = locked;
        DragGrip.IsHitTestVisible = !locked;
        DragGrip.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        IslandContent.Margin = (_pinned || _locked) ? new Thickness(10, 0, 10, 0) : new Thickness(9, 0, 14, 0);
    }

    public void SetFeatured(bool featured, bool pinned)
    {
        _pinned = pinned;
        ShellBorder.Featured = featured;
        IslandContent.Margin = (pinned || _locked) ? new Thickness(10, 0, 10, 0) : new Thickness(9, 0, 14, 0);
        if (featured)
        {
            ShellBorder.CornerRadius = new CornerRadius(18);
            ShellBorder.BorderBrush = Brushes.Transparent;
        }
        else
        {
            ShellBorder.SetResourceReference(Border.CornerRadiusProperty, "Kin.CapsuleCornerRadius");
            ShellBorder.SetResourceReference(Border.BorderBrushProperty, "Kin.DirectionalRimBrush");
        }
        if (CapsuleContent.Content is Capsules.CenterHubWidgetView center) center.SetFeatured(featured);
    }

    public void PlayRimRipple(Color? tint = null) => ShellBorder.PlayRimRipple(tint);

    public UIElement? DetachContent()
    {
        var c = CapsuleContent.Content as UIElement;
        CapsuleContent.Content = null;
        return c;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(Hwnd);
        if (source?.CompositionTarget is not null)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        bool acrylic = DwmGlassHelper.ApplyAcrylicCapsuleChrome(Hwnd, useRoundedCorners: true, noActivate: true);
        ShellBorder.SetResourceReference(
            Border.BackgroundProperty,
            acrylic ? "Kin.SurfaceBrush" : "Kin.SurfaceFallbackBrush");
    }

    public void MovePhysical(int xPx, int yPx)
    {
        if (Hwnd == IntPtr.Zero) return;
        NativeMethods.SetWindowPos(
            Hwnd,
            NativeMethods.HWND_TOPMOST,
            xPx,
            yPx,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    public NativeMethods.RECT GetPhysicalBounds()
    {
        if (Hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(Hwnd, out NativeMethods.RECT rect))
        {
            return rect;
        }

        return new NativeMethods.RECT
        {
            Left = (int)Math.Round(Left),
            Top = (int)Math.Round(Top),
            Right = (int)Math.Round(Left + ActualWidth),
            Bottom = (int)Math.Round(Top + ActualHeight)
        };
    }

    public IntPtr GetMonitorHandle() =>
        Hwnd != IntPtr.Zero
            ? NativeMethods.MonitorFromWindow(Hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST)
            : IntPtr.Zero;

    public void SetCorinEdgePulse(bool active)
    {
        if (active == _corinPulseRunning) return;
        if (active)
        {
            _corinPulseRunning = true;
            var pulse = new DoubleAnimation
            {
                From = 0.18,
                To = 0.92,
                Duration = TimeSpan.FromSeconds(1.8),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            CorinEdgeTop.BeginAnimation(OpacityProperty, pulse);
            CorinEdgeBottom.BeginAnimation(OpacityProperty, pulse);
        }
        else
        {
            StopCorinEdgePulse();
        }
    }

    private void StopCorinEdgePulse()
    {
        _corinPulseRunning = false;
        CorinEdgeTop.BeginAnimation(OpacityProperty, null);
        CorinEdgeBottom.BeginAnimation(OpacityProperty, null);
        CorinEdgeTop.Opacity = 0;
        CorinEdgeBottom.Opacity = 0;
    }

    private void OnWindowMouseEnter(object sender, MouseEventArgs e) =>
        DragGrip.BeginAnimation(OpacityProperty, new DoubleAnimation(0.75, (TimeSpan)FindResource("Kin.FadeInDuration")));

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        if (!IsDragging)
        {
            DragGrip.BeginAnimation(OpacityProperty, new DoubleAnimation(0, (TimeSpan)FindResource("Kin.FadeOutDuration")));
        }
    }

    private void OnDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        IsDragging = true;
        DragGrip.CaptureMouse();
        if (NativeMethods.GetCursorPos(out var pt))
        {
            DragStarted?.Invoke(this, pt);
        }
    }

    private void OnDragMouseMove(object sender, MouseEventArgs e)
    {
        if (IsDragging && NativeMethods.GetCursorPos(out var pt))
        {
            DragMoved?.Invoke(this, pt);
        }
    }

    private void OnDragMouseUp(object sender, MouseButtonEventArgs e) => FinishDrag();
    private void OnDragLostCapture(object sender, MouseEventArgs e) => FinishDrag();

    private void FinishDrag()
    {
        if (!IsDragging) return;
        IsDragging = false;
        if (DragGrip.IsMouseCaptured) DragGrip.ReleaseMouseCapture();
        if (NativeMethods.GetCursorPos(out var pt))
        {
            DragEnded?.Invoke(this, pt);
        }
    }

    private void OnToggleLinkClick(object sender, RoutedEventArgs e) => SnapBackRequested?.Invoke(this);
    private void OnRelinkAllClick(object sender, RoutedEventArgs e) => RelinkAllRequested?.Invoke();
    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
}
