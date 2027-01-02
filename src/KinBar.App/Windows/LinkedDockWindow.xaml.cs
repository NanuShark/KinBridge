using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using KinBar.Core.Interop;

namespace KinBar.App.Windows;

/// <summary>
/// Single seamless Windows 11 Acrylic bar hosting all currently-linked widgets with ZERO gaps.
/// Individual widgets are separated by crisp 1px vertical hairline dividers and expose hover-only drag grips.
/// </summary>
public partial class LinkedDockWindow : Window
{
    public IntPtr Hwnd { get; private set; }

    public event Action<string, FrameworkElement, NativeMethods.POINT>? SlotDragStarted;
    public event Action<string, NativeMethods.POINT>? SlotDragMoved;
    public event Action<string, NativeMethods.POINT>? SlotDragEnded;
    public event Action? RelinkAllRequested;
    public event Action? OpenSettingsRequested;
    public event Action? SystemThemeOrWallpaperChanged;
    public event Action? DisplayTopologyChanged;
    public event Action? ExplorerRestarted;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly Dictionary<string, FrameworkElement> _slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<StackPanel> _slotPanels = [];
    private bool _corinPulseRunning;
    private string? _draggingId;
    private FrameworkElement? _draggingGrip;
    private HwndSource? _hwndSource;

    public LinkedDockWindow()
    {
        InitializeComponent();
        MouseMove += (_, _) =>
        {
            if (_draggingId is not null && NativeMethods.GetCursorPos(out var pt))
            {
                SlotDragMoved?.Invoke(_draggingId, pt);
            }
        };
        MouseLeftButtonUp += (_, _) =>
        {
            if (_draggingId is not null)
            {
                FinishSlotDrag(_draggingId);
            }
        };
        LostMouseCapture += (_, _) =>
        {
            if (_draggingId is not null)
            {
                FinishSlotDrag(_draggingId);
            }
        };
        Closing += (_, _) =>
        {
            StopCorinEdgePulse();
            _hwndSource?.RemoveHook(WndProc);
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(Hwnd);
        if (_hwndSource is not null)
        {
            if (_hwndSource.CompositionTarget is not null)
            {
                _hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
            _hwndSource.AddHook(WndProc);
        }

        DwmGlassHelper.ConfigureToolWindow(Hwnd, noActivate: true);
        ShellBorder.SetResourceReference(Border.BackgroundProperty, "Kin.SurfaceBrush");
    }

    public bool PinCenter { get; set; }
    public bool LayoutLocked { get; set; }

    public void SetLinkedWidgets(IReadOnlyList<(string Id, UIElement Content)> widgets, bool folio = false)
    {
        foreach (StackPanel panel in _slotPanels)
        {
            panel.Children.Clear();
        }
        _slotPanels.Clear();
        WidgetRailPanel.Children.Clear();
        _slots.Clear();
        FolioRail.Children.Clear();
        FolioHost.Visibility = folio ? Visibility.Visible : Visibility.Collapsed;
        ShellBorder.Visibility = folio ? Visibility.Collapsed : Visibility.Visible;
        if (folio)
        {
            BuildFolioRail(widgets);
            return;
        }

        for (int i = 0; i < widgets.Count; i++)
        {
            if (i > 0)
            {
                var divider = new Border
                {
                    Width = 1,
                    Height = 24,
                    Margin = new Thickness(4, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    SnapsToDevicePixels = true
                };
                divider.SetResourceReference(Border.BackgroundProperty, "Kin.DividerBrush");
                WidgetRailPanel.Children.Add(divider);
            }

            (string id, UIElement content) = widgets[i];
            FrameworkElement slot = BuildWidgetSlot(id, content);
            _slots[id] = slot;
            WidgetRailPanel.Children.Add(slot);
        }

        UpdateLayout();
    }

    public bool HasSlot(string id) => _slots.ContainsKey(id);

    public NativeMethods.RECT GetSlotScreenBounds(string id)
    {
        if (_slots.TryGetValue(id, out FrameworkElement? slot) && PresentationSource.FromVisual(slot) is not null)
        {
            try
            {
                Point tl = slot.PointToScreen(new Point(0, 0));
                Point br = slot.PointToScreen(new Point(slot.ActualWidth, slot.ActualHeight));
                return new NativeMethods.RECT
                {
                    Left = (int)Math.Round(tl.X),
                    Top = (int)Math.Round(tl.Y),
                    Right = (int)Math.Round(br.X),
                    Bottom = (int)Math.Round(br.Y)
                };
            }
            catch
            {
            }
        }

        return GetPhysicalBounds();
    }

    public IReadOnlyList<(string Id, NativeMethods.RECT Bounds)> GetAllSlotBounds() =>
        _slots.Keys.Select(id => (id, GetSlotScreenBounds(id))).ToList();

    public void MovePhysical(int xPx, int yPx)
    {
        if (Hwnd == IntPtr.Zero)
        {
            return;
        }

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

    public void PlaySnapConfirmShimmer(Color? tint = null)
    {
        var anim = new DoubleAnimation
        {
            From = 0.95,
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(360),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        SnapShimmerOverlay.BeginAnimation(OpacityProperty, anim);
        ShellBorder.PlayRimRipple(tint);
    }

    public void PlayRimRipple(Color? tint = null) => ShellBorder.PlayRimRipple(tint);

    public void SetCorinEdgePulse(bool active)
    {
        if (active == _corinPulseRunning)
        {
            return;
        }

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

    private FrameworkElement BuildWidgetSlot(string id, UIElement content)
    {
        var container = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            Margin = new Thickness(2, 0, 2, 0)
        };

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        // Subtle hover-only drag handle (stays invisible at rest — clean zero-clutter aesthetic!)
        var dots = new UniformGrid { Columns = 2, Rows = 3, Width = 6, Height = 12 };
        for (int i = 0; i < 6; i++)
        {
            var dot = new Ellipse { Width = 2, Height = 2 };
            dot.SetResourceReference(Shape.FillProperty, "Kin.TextSecondaryBrush");
            dots.Children.Add(dot);
        }

        var grip = new Border
        {
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll,
            Padding = new Thickness(2, 12, 4, 12),
            Opacity = 0.0,
            VerticalAlignment = VerticalAlignment.Center,
            Child = dots
        };

        container.MouseEnter += (_, _) => AnimateOpacity(grip, 0.62, 140);
        container.MouseLeave += (_, _) =>
        {
            if (_draggingId != id)
            {
                AnimateOpacity(grip, 0.0, 180);
            }
        };

        grip.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            _draggingId = id;
            _draggingGrip = grip;
            // Capture on the host window itself so rebuilding WidgetRailPanel mid-detach never drops capture.
            CaptureMouse();
            if (NativeMethods.GetCursorPos(out var pt))
            {
                SlotDragStarted?.Invoke(id, container, pt);
            }
        };

        if (!LayoutLocked && !(PinCenter && id == "center")) panel.Children.Add(grip);
        panel.Children.Add(content);
        _slotPanels.Add(panel);
        container.Children.Add(panel);
        return container;
    }

    private void FinishSlotDrag(string id)
    {
        if (_draggingId != id)
        {
            return;
        }

        var grip = _draggingGrip;
        _draggingId = null;
        _draggingGrip = null;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        if (grip is not null)
        {
            AnimateOpacity(grip, 0.0, 160);
        }

        if (NativeMethods.GetCursorPos(out var pt))
        {
            SlotDragEnded?.Invoke(id, pt);
        }
    }

    private static void AnimateOpacity(UIElement el, double to, int ms)
    {
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        uint uMsg = (uint)msg;
        if (_taskbarCreated != 0 && uMsg == _taskbarCreated)
        {
            if (!KinBar.Core.Services.TrayHostService.IsRecentSelfBroadcast)
                Dispatcher.InvokeAsync(() => ExplorerRestarted?.Invoke());
        }
        else if (uMsg is NativeMethods.WM_SETTINGCHANGE or NativeMethods.WM_DWMCOLORIZATIONCOLORCHANGED)
        {
            SystemThemeOrWallpaperChanged?.Invoke();
        }
        else if (uMsg is NativeMethods.WM_DISPLAYCHANGE or 0x02E0 or 0x0218) // display, DPI, power
        {
            Dispatcher.InvokeAsync(() => DisplayTopologyChanged?.Invoke());
        }

        return IntPtr.Zero;
    }

    private void OnRelinkAllClick(object sender, RoutedEventArgs e) => RelinkAllRequested?.Invoke();
    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
}
