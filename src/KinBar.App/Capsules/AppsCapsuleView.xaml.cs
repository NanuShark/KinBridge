using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Capsules;

public partial class AppsCapsuleView : UserControl
{
    private readonly WindowTrackerService _tracker;
    private readonly Action<RunningAppItem, FrameworkElement> _hoverEnter;
    private readonly Action _hoverLeave;

    private readonly Action<RunningAppItem> _togglePin;
    private readonly Action<string, string> _movePin;
    private readonly Action _hidePreview;
    private Point _press;
    private string? _dragging;
    private bool _menuOpen;

    private const long MaxLaunchPulseMs = 15000;
    private readonly KinBarConfig _config;
    private readonly Dictionary<string, long> _launches = new();
    private readonly System.Windows.Threading.DispatcherTimer _launchCleanup = new() { Interval = TimeSpan.FromSeconds(1) };

    public AppsCapsuleView(
        KinBarConfig config,
        WindowTrackerService tracker,
        Action<RunningAppItem> togglePin,
        Action<string, string> movePin,
        Action hidePreview,
        Action<RunningAppItem, FrameworkElement> hoverEnter,
        Action hoverLeave)
    {
        InitializeComponent();
        _config = config;
        _tracker = tracker;
        _togglePin = togglePin;
        _movePin = movePin;
        _hidePreview = hidePreview;
        _hoverEnter = hoverEnter;
        _hoverLeave = hoverLeave;

        ShowApps(_tracker.CurrentItems);
        _launchCleanup.Tick += (_, _) =>
        {
            long now = Environment.TickCount64;
            var expired = _launches.Where(kv => now - kv.Value >= MaxLaunchPulseMs).Select(kv => kv.Key).ToList();
            foreach (var key in expired) _launches.Remove(key);
            if (expired.Count > 0) ShowApps(_tracker.CurrentItems);
            if (_launches.Count == 0) _launchCleanup.Stop();
        };
        _tracker.AppsChanged += OnAppsChanged;
        Unloaded += (_, _) =>
        {
            _launchCleanup.Stop();
            _tracker.AppsChanged -= OnAppsChanged;
        };
    }

    private void ShowApps(IReadOnlyList<RunningAppItem> items) =>
        AppsItemsControl.ItemsSource = !_config.IsWidgetEnabled("center") ? items :
            items.Where(i => i.IsRunning || !i.IsPinned || !Services.CenterState.IsStickyNotes(i.LaunchTarget)).ToList();

    private void OnAppsChanged(object? sender, IReadOnlyList<RunningAppItem> items) =>
        Dispatcher.InvokeAsync(() =>
        {
            foreach (var item in items)
                if (item.IsRunning) _launches.Remove(item.Key);
            ShowApps(items);
        });

    private void ButtonLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RunningAppItem item } button) AnimateLaunch(button, item);
    }

    // Two-stage launch: Spin/Pulse cue (650ms) → gentle breathing Pulse while loading → stops when window opens (15s cap).
    private void AnimateLaunch(Button button, RunningAppItem item)
    {
        if (!_launches.TryGetValue(item.Key, out var start) || item.IsRunning ||
            !SystemParameters.ClientAreaAnimation || _config.LaunchMotion == "Off") return;
        long elapsed = Environment.TickCount64 - start;
        if (elapsed >= MaxLaunchPulseMs) { _launches.Remove(item.Key); return; }
        if (button.Template.FindName("AppGlyph", button) is not Grid glyph) return;
        if (!_launchCleanup.IsEnabled) _launchCleanup.Start();

        if (elapsed >= 650)
        {
            StartLoadingPulse(glyph);
            return;
        }

        var motion = new TransformGroup();
        var rotation = new RotateTransform();
        var scale = new ScaleTransform(1, 1);
        var lift = new TranslateTransform();
        motion.Children.Add(rotation);
        motion.Children.Add(scale);
        motion.Children.Add(lift);
        glyph.RenderTransform = motion;
        DoubleAnimation Tween(double from, double to, bool bounce) => new(from, to,
            TimeSpan.FromMilliseconds(bounce ? 325 : 650))
        {
            AutoReverse = bounce, FillBehavior = FillBehavior.Stop,
            BeginTime = TimeSpan.FromMilliseconds(-elapsed),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var cueScale = Tween(1, 1.14, true);
        string key = item.Key;
        cueScale.Completed += (_, _) =>
        {
            if (_launches.ContainsKey(key) && !item.IsRunning && glyph.IsLoaded)
            {
                StartLoadingPulse(glyph);
            }
        };
        if (_config.LaunchMotion == "Spin")
            rotation.BeginAnimation(RotateTransform.AngleProperty, Tween(0, 360, false));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, cueScale);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Tween(1, 1.14, true));
        lift.BeginAnimation(TranslateTransform.YProperty, Tween(0, -3.5, true));
    }

    private static void StartLoadingPulse(Grid glyph)
    {
        if (glyph.RenderTransform is not ScaleTransform st)
        {
            st = new ScaleTransform(1, 1);
            glyph.RenderTransform = st;
        }
        var breath = new DoubleAnimation(1.0, 1.12, TimeSpan.FromMilliseconds(520))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        var alpha = new DoubleAnimation(1.0, 0.62, TimeSpan.FromMilliseconds(520))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, breath);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, breath);
        glyph.BeginAnimation(OpacityProperty, alpha);
    }

    private void OnAppDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { Tag: RunningAppItem item } button) return;
        _press = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Left) return;
        _hidePreview();
        if (e.ChangedButton == MouseButton.Middle)
        {
            if (_config.LaunchMotion != "Off" && SystemParameters.ClientAreaAnimation)
            {
                _launches[item.Key] = Environment.TickCount64;
                AnimateLaunch(button, item);
            }
            WindowTrackerService.LaunchApp(item.LaunchTarget, item.Arguments);
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Right) return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = button };
        void Add(string title, Action action, bool enabled = true)
        {
            var entry = new MenuItem { Header = title.Replace("_", "__"), IsEnabled = enabled };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
        foreach (var window in item.Windows)
            Add(window.Title, () => _tracker.ActivateOrToggleApp(window));
        if (item.IsRunning) menu.Items.Add(new Separator());
        bool canLaunch = !string.IsNullOrWhiteSpace(item.LaunchTarget);
        Add(item.IsRunning ? "New window" : "Launch",
            () => WindowTrackerService.LaunchApp(item.LaunchTarget, item.Arguments), canLaunch);
        Add(item.IsPinned ? "Unpin from KinBar" : "Pin to KinBar", () => _togglePin(item), canLaunch);
        if (item.IsRunning) Add("Close window", () => _tracker.CloseWindow(item.Hwnd));
        if (item.IsRunning && item.Windows.Count > 1)
            Add("Close all windows", () =>
            {
                foreach (var w in item.Windows.ToList())
                    _tracker.CloseWindow(w.Hwnd);
            });
        _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        menu.IsOpen = true;
    }

    private void OnAppMove(object sender, MouseEventArgs e)
    {
        if (sender is not Button { IsMouseCaptured: true, Tag: RunningAppItem { IsPinned: true } item } button ||
            e.LeftButton != MouseButtonState.Pressed || _dragging != null ||
            Math.Abs(e.GetPosition(this).X - _press.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        button.ReleaseMouseCapture();
        _hidePreview();
        _dragging = item.LaunchTarget;
        try { DragDrop.DoDragDrop(button, new DataObject("KinBar.Pin", _dragging), DragDropEffects.Move); }
        finally { _dragging = null; }
    }

    private void OnDragOverPin(object sender, DragEventArgs e)
    {
        e.Effects = _dragging == null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnDropPin(object sender, DragEventArgs e)
    {
        if (_dragging != null && sender is Button { Tag: RunningAppItem { IsPinned: true } target })
            _movePin(_dragging, target.LaunchTarget);
        e.Handled = true;
    }

    private void OnAppButtonClick(object sender, RoutedEventArgs e)
    {
        _hoverLeave();
        if (sender is Button { Tag: RunningAppItem item } button)
        {
            if (item.IsPinned && !item.IsRunning && _config.LaunchMotion != "Off" && SystemParameters.ClientAreaAnimation)
            {
                _launches[item.Key] = Environment.TickCount64;
                AnimateLaunch(button, item);
            }
            _tracker.ActivateOrToggleApp(item);
        }
    }

    private static void Lift(object sender, bool raised)
    {
        if (!SystemParameters.ClientAreaAnimation || sender is not Button button ||
            button.Template.FindName("AppGlyph", button) is not Grid glyph ||
            glyph.Parent is not StackPanel stack) return;
        stack.RenderTransformOrigin = new Point(0.5, 0.75);
        if (stack.RenderTransform is not TransformGroup group || group.Children.Count < 2 ||
            group.Children[0] is not ScaleTransform scale || group.Children[1] is not TranslateTransform move)
        {
            scale = new ScaleTransform(1.0, 1.0);
            move = new TranslateTransform();
            group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(move);
            stack.RenderTransform = group;
        }
        var duration = TimeSpan.FromMilliseconds(raised ? 190 : 165);
        IEasingFunction ease = raised
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(raised ? -4.5 : 0, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(raised ? 1.12 : 1.0, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(raised ? 1.12 : 1.0, duration) { EasingFunction = ease });
    }

    private void OnAppMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RunningAppItem item } fe)
        {
            if (!_menuOpen && _dragging == null)
            {
                Lift(sender, true);
                _hoverEnter(item, fe);
            }
        }
    }

    private void OnAppMouseLeave(object sender, MouseEventArgs e)
    {
        Lift(sender, false);
        _hoverLeave();
    }
}
