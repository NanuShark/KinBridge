using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KinDeck.App.Models;
using KinDeck.App.Services;
using WinForms = System.Windows.Forms;

namespace KinDeck.App.Windows;

public partial class FenceWindow : Window
{
    private const double RolledUpHeight = 38;
    private const double SideTabWidth = 36;
    private const double MinExpandedWidth = 200;
    private const double MinExpandedHeight = 120;

    private sealed class FenceTileVm : INotifyPropertyChanged
    {
        private BitmapSource? _icon;

        public string Id { get; }
        public string Label { get; }
        public string TargetPath { get; }
        public string? Arguments { get; }
        public string Monogram { get; }
        public Visibility RemoveVisibility { get; }
        public bool IsPortalItem { get; }

        public BitmapSource? Icon
        {
            get => _icon;
            set
            {
                if (ReferenceEquals(_icon, value)) return;
                _icon = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconVisibility)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MonogramVisibility)));
            }
        }

        public Visibility IconVisibility => _icon is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility MonogramVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;

        public FenceTileVm(
            string id,
            string label,
            string targetPath,
            string? arguments,
            BitmapSource? icon,
            string monogram,
            Visibility removeVisibility,
            bool isPortalItem)
        {
            Id = id;
            Label = label;
            TargetPath = targetPath;
            Arguments = arguments;
            _icon = icon;
            Monogram = monogram;
            RemoveVisibility = removeVisibility;
            IsPortalItem = isPortalItem;
        }
    }

    private sealed record FenceTabVm(string Id, string Title, bool IsActive, bool IsPortal);

    public FenceConfig Config { get; }
    public IntPtr Hwnd => _hwnd;

    private readonly Func<bool> _snapToGrid;
    private readonly Func<int> _gridSize;
    private readonly Action _save;
    private readonly Action _createFence;
    private readonly Action _createPortalFence;
    private readonly Func<bool> _singleClickToOpen;
    private readonly Action _toggleSingleClickToOpen;
    private readonly Func<bool> _hoverExpandRolledUp;
    private readonly Action _toggleHoverExpandRolledUp;
    private readonly Func<FenceWindow, IEnumerable<IntPtr>> _getSiblingHwnds;
    private readonly Action<FenceWindow> _deleteFence;
    private readonly Action? _openRulesWindow;
    private readonly Func<FenceWindow, IReadOnlyList<FenceWindow>>? _getMergeCandidates;
    private readonly Action<FenceWindow, FenceWindow>? _mergeFenceInto;
    private readonly Action<FenceWindow, FenceTabConfig>? _detachTab;
    private readonly Action? _onItemLaunched;
    private readonly Action? _onPeekEscape;
    private readonly DispatcherTimer _portalDebounce;
    private readonly DispatcherTimer _hoverExpandTimer;
    private readonly DispatcherTimer _hoverCollapseTimer;
    private FileSystemWatcher? _portalWatcher;
    private CancellationTokenSource? _iconLoadCts;
    private IntPtr _hwnd;
    private uint _currentTint = 0x08101B2Bu;
    private bool _allowClose;
    private bool _isHoverExpanded;
    private bool _isContextMenuOpen;
    private bool _isDraggingOrResizing;
    private bool _isPeeking;
    private FenceTabConfig? _renamingTab;
    private Point _resizeStartCursor;
    private Rect _resizeStartRect;
    private string _activeResizeTag = string.Empty;
    private DesktopLayerHelper.SnapState _lastSnapState;
    private Point? _titleMouseDownPos;
    private FenceTileVm? _pressedTile;
    private string? _lastLaunchedPath;
    private long _lastLaunchTick;

    public FenceWindow(
        FenceConfig config,
        Func<bool> snapToGrid,
        Func<int> gridSize,
        Action save,
        Action createFence,
        Action createPortalFence,
        Func<bool> singleClickToOpen,
        Action toggleSingleClickToOpen,
        Func<bool> hoverExpandRolledUp,
        Action toggleHoverExpandRolledUp,
        Func<FenceWindow, IEnumerable<IntPtr>> getSiblingHwnds,
        Action<FenceWindow> deleteFence,
        Action? openRulesWindow = null,
        Func<FenceWindow, IReadOnlyList<FenceWindow>>? getMergeCandidates = null,
        Action<FenceWindow, FenceWindow>? mergeFenceInto = null,
        Action<FenceWindow, FenceTabConfig>? detachTab = null,
        Action? onItemLaunched = null,
        Action? onPeekEscape = null)
    {
        InitializeComponent();
        Config = config;
        _snapToGrid = snapToGrid;
        _gridSize = gridSize;
        _save = save;
        _createFence = createFence;
        _createPortalFence = createPortalFence;
        _singleClickToOpen = singleClickToOpen;
        _toggleSingleClickToOpen = toggleSingleClickToOpen;
        _hoverExpandRolledUp = hoverExpandRolledUp;
        _toggleHoverExpandRolledUp = toggleHoverExpandRolledUp;
        _getSiblingHwnds = getSiblingHwnds;
        _deleteFence = deleteFence;
        _openRulesWindow = openRulesWindow;
        _getMergeCandidates = getMergeCandidates;
        _mergeFenceInto = mergeFenceInto;
        _detachTab = detachTab;
        _onItemLaunched = onItemLaunched;
        _onPeekEscape = onPeekEscape;

        _hoverExpandTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(130)
        };
        _hoverExpandTimer.Tick += (_, _) =>
        {
            _hoverExpandTimer.Stop();
            if (!Config.IsRolledUp || !_hoverExpandRolledUp() || _isHoverExpanded || !IsMouseOver) return;
            _isHoverExpanded = true;
            ApplyRollUpState();
        };

        _hoverCollapseTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(320)
        };
        _hoverCollapseTimer.Tick += (_, _) =>
        {
            _hoverCollapseTimer.Stop();
            if (!Config.IsRolledUp || !_isHoverExpanded) return;
            if (IsMouseOver || _isContextMenuOpen || _isDraggingOrResizing || TitleEditBox.Visibility == Visibility.Visible) return;
            _isHoverExpanded = false;
            ApplyRollUpState();
        };

        _portalDebounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        _portalDebounce.Tick += (_, _) =>
        {
            _portalDebounce.Stop();
            RefreshItems();
        };

        double w = config.DockedSide != FenceDockSide.None && config.IsRolledUp
            ? SideTabWidth
            : Math.Max(MinExpandedWidth, config.Width);
        double h = config.DockedSide == FenceDockSide.None && config.IsRolledUp
            ? RolledUpHeight
            : Math.Max(MinExpandedHeight, config.Height);
        var (clampedLeft, clampedTop) = DesktopLayerHelper.ClampToVisibleDesktop(config.Left, config.Top, w, h);
        Left = clampedLeft;
        Top = clampedTop;
        Width = w;
        Height = h;
        if (Math.Abs(clampedLeft - config.Left) > 0.5 || Math.Abs(clampedTop - config.Top) > 0.5)
        {
            config.Left = clampedLeft;
            config.Top = clampedTop;
            _save();
        }

        ApplyAccentBrush();
        TitleText.Text = config.Title;
        SideTitleText.Text = config.Title;
        TitleText.ToolTip = $"{config.Title} — Click to rename";
        Title = config.Title;

        AttachPortalWatcher();
        ApplyRollUpState();
        RefreshItems();
        IsVisibleChanged += OnWindowIsVisibleChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget is not null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        bool glass = DesktopLayerHelper.ApplyGlassChrome(_hwnd, _currentTint);
        FenceFrame.SetResourceReference(
            Border.BackgroundProperty,
            glass ? "Kin.SurfaceElevatedBrush" : "Kin.SurfaceFallbackBrush");
        DesktopLayerHelper.AttachToDesktopLayer(_hwnd);
        DesktopLayerHelper.RegisterSnapHandler(_hwnd, () => _getSiblingHwnds(this), OnSnapStateChanged);
    }

    private void OnSnapStateChanged(DesktopLayerHelper.SnapState state)
    {
        _lastSnapState = state;
        DesktopLayerHelper.SnapEdges active = state.IsDragging
            ? (state.ScreenEdges | state.SiblingEdges)
            : state.ScreenEdges;
        double activeOpacity = state.IsDragging ? 0.92 : 0.35;

        EdgeGlowLeft.Opacity = (active & DesktopLayerHelper.SnapEdges.Left) != 0 ? activeOpacity : 0.0;
        EdgeGlowRight.Opacity = (active & DesktopLayerHelper.SnapEdges.Right) != 0 ? activeOpacity : 0.0;
        EdgeGlowTop.Opacity = (active & DesktopLayerHelper.SnapEdges.Top) != 0 ? activeOpacity : 0.0;
        EdgeGlowBottom.Opacity = (active & DesktopLayerHelper.SnapEdges.Bottom) != 0 ? activeOpacity : 0.0;
    }

    private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && _hwnd != IntPtr.Zero)
            DesktopLayerHelper.RefreshDesktopAttachment(_hwnd);
    }

    public void EnsureOnScreenAndRepin()
    {
        var (clampedLeft, clampedTop) = DesktopLayerHelper.ClampToVisibleDesktop(Left, Top, Width, Height);
        if (Math.Abs(clampedLeft - Left) > 0.5 || Math.Abs(clampedTop - Top) > 0.5)
        {
            Left = clampedLeft;
            Top = clampedTop;
            Config.Left = clampedLeft;
            Config.Top = clampedTop;
            _save();
        }
        if (_hwnd != IntPtr.Zero)
            DesktopLayerHelper.RefreshDesktopAttachment(_hwnd);
    }

    public void UpdateGlassTint(uint tintAbgr)
    {
        _currentTint = tintAbgr;
        if (_hwnd != IntPtr.Zero)
            DesktopLayerHelper.UpdateGlassTint(_hwnd, tintAbgr);
    }

    public void SetPeekMode(bool peeking)
    {
        _isPeeking = peeking;
        FenceFrame.SetResourceReference(
            Border.BorderBrushProperty,
            peeking ? "Kin.AccentBrush" : "Kin.DirectionalRimBrush");
        if (_hwnd != IntPtr.Zero)
            DesktopLayerHelper.SetPeekMode(_hwnd, peeking);
        ApplyRollUpState();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isPeeking && e.Key == Key.Escape)
        {
            e.Handled = true;
            _onPeekEscape?.Invoke();
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        _hoverExpandTimer.Stop();
        _hoverCollapseTimer.Stop();
        CancelIconLoad();
        DisposeWatcher();
        DesktopLayerHelper.DetachFromDesktopLayer(_hwnd);
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        CancelIconLoad();
        DisposeWatcher();
        DesktopLayerHelper.DetachFromDesktopLayer(_hwnd);
        base.OnClosing(e);
    }

    public void ApplyRollUpState()
    {
        LockBadge.Visibility = Config.IsLocked ? Visibility.Visible : Visibility.Collapsed;
        bool isPortal = !string.IsNullOrWhiteSpace(ActivePortalFolderPath);
        PortalBadge.Visibility = isPortal ? Visibility.Visible : Visibility.Collapsed;
        AddItemBtn.ToolTip = isPortal ? "Open portal folder" : "Add file or app";

        bool isExpanded = !Config.IsRolledUp || _isHoverExpanded || _isPeeking;
        bool isSideDocked = Config.DockedSide is FenceDockSide.Left or FenceDockSide.Right;
        TabStripBorder.Visibility = isExpanded && Config.Tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        RefreshTabs();

        if (!DesktopLayerHelper.TryGetMonitorWorkAreaDips(_hwnd, out var wa))
            wa = SystemParameters.WorkArea;

        FenceFrame.CornerRadius = Config.DockedSide switch
        {
            FenceDockSide.Left => new CornerRadius(0, 8, 8, 0),
            FenceDockSide.Right => new CornerRadius(8, 0, 0, 8),
            _ => new CornerRadius(8)
        };

        if (!_lastSnapState.IsDragging)
        {
            EdgeGlowLeft.Opacity = Config.DockedSide == FenceDockSide.Left ? 0.38 : 0.0;
            EdgeGlowRight.Opacity = Config.DockedSide == FenceDockSide.Right ? 0.38 : 0.0;
            EdgeGlowTop.Opacity = 0.0;
            EdgeGlowBottom.Opacity = 0.0;
        }

        if (isSideDocked && !isExpanded)
        {
            AccentBar.Visibility = Visibility.Collapsed;
            HeaderBorder.Visibility = Visibility.Collapsed;
            BodyHost.Visibility = Visibility.Collapsed;
            SideTabHost.Visibility = Visibility.Visible;

            SideTitleText.Text = Config.Title;
            SideCountText.Text = CountText.Text;
            SideAccentBar.HorizontalAlignment = Config.DockedSide == FenceDockSide.Left
                ? HorizontalAlignment.Right
                : HorizontalAlignment.Left;
            SideExpandGlyph.Text = Config.DockedSide == FenceDockSide.Left ? "\u203A" : "\u2039";

            Width = SideTabWidth;
            Height = Math.Max(140, Config.Height);
            Left = Config.DockedSide == FenceDockSide.Left ? wa.Left : (wa.Right - SideTabWidth);
            SetResizeThumbsVisible(false);
            return;
        }

        SideTabHost.Visibility = Visibility.Collapsed;
        AccentBar.Visibility = Visibility.Visible;
        HeaderBorder.Visibility = Visibility.Visible;

        if (isSideDocked)
        {
            BodyHost.Visibility = Visibility.Visible;
            double targetW = Math.Max(MinExpandedWidth, Config.Width);
            Width = targetW;
            Height = Math.Max(MinExpandedHeight, Config.Height);
            Left = Config.DockedSide == FenceDockSide.Left ? wa.Left : (wa.Right - targetW);
            RollUpGlyph.Text = Config.DockedSide == FenceDockSide.Left ? "\u2039" : "\u203A";
            SetResizeThumbsVisible(!Config.IsLocked, hideLeft: Config.DockedSide == FenceDockSide.Left, hideRight: Config.DockedSide == FenceDockSide.Right);
        }
        else if (!isExpanded)
        {
            BodyHost.Visibility = Visibility.Collapsed;
            Width = Math.Max(MinExpandedWidth, Config.Width);
            Height = RolledUpHeight;
            RollUpGlyph.Text = "\u2304";
            SetResizeThumbsVisible(false);
        }
        else
        {
            BodyHost.Visibility = Visibility.Visible;
            Width = Math.Max(MinExpandedWidth, Config.Width);
            Height = Math.Max(MinExpandedHeight, Config.Height);
            RollUpGlyph.Text = "\u2303";
            SetResizeThumbsVisible(!Config.IsLocked);
        }
    }

    private void SetResizeThumbsVisible(bool visible, bool hideLeft = false, bool hideRight = false)
    {
        Visibility vAll = visible ? Visibility.Visible : Visibility.Collapsed;
        Visibility vL = visible && !hideLeft ? Visibility.Visible : Visibility.Collapsed;
        Visibility vR = visible && !hideRight ? Visibility.Visible : Visibility.Collapsed;

        ResizeLeft.Visibility = vL;
        ResizeTopLeft.Visibility = vL;
        ResizeBottomLeft.Visibility = vL;

        ResizeRight.Visibility = vR;
        ResizeTopRight.Visibility = vR;
        ResizeBottomRight.Visibility = vR;

        ResizeTop.Visibility = vAll;
        ResizeBottom.Visibility = vAll;
    }

    private void OnWindowMouseEnter(object sender, MouseEventArgs e)
    {
        _hoverCollapseTimer.Stop();
        if (Config.IsRolledUp && _hoverExpandRolledUp() && !_isHoverExpanded)
            _hoverExpandTimer.Start();
    }

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        _hoverExpandTimer.Stop();
        if (Config.IsRolledUp && _isHoverExpanded && !_isContextMenuOpen && !_isDraggingOrResizing && TitleEditBox.Visibility != Visibility.Visible)
            _hoverCollapseTimer.Start();
    }

    private void OnBodyContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _isContextMenuOpen = true;
        _hoverCollapseTimer.Stop();
    }

    private void OnBodyContextMenuClosing(object sender, ContextMenuEventArgs e)
    {
        _isContextMenuOpen = false;
        if (Config.IsRolledUp && _isHoverExpanded && !IsMouseOver)
            _hoverCollapseTimer.Start();
    }

    private void ApplyAccentBrush()
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(Config.AccentHex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            AccentBar.Background = brush;
            SideAccentBar.Background = brush;
        }
        catch { }
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TitleEditBox.Visibility == Visibility.Visible &&
            !IsInside(e.OriginalSource as DependencyObject, TitleEditBox))
        {
            CommitRename();
        }
    }

    private static bool IsInside<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T) return true;
            node = GetParent(node);
        }
        return false;
    }

    private static bool IsInside(DependencyObject? node, DependencyObject target)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, target)) return true;
            node = GetParent(node);
        }
        return false;
    }

    private static DependencyObject? GetParent(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);

    private void OnTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TitleEditBox.Visibility == Visibility.Visible) return;
        _titleMouseDownPos = e.GetPosition(this);
        TitleHitTarget.CaptureMouse();
        e.Handled = true;
    }

    private void OnTitleMouseMove(object sender, MouseEventArgs e)
    {
        if (_titleMouseDownPos is not Point start || e.LeftButton != MouseButtonState.Pressed) return;
        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(current.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance)
        {
            _titleMouseDownPos = null;
            TitleHitTarget.ReleaseMouseCapture();
            if (!Config.IsLocked)
                StartFenceDrag();
        }
    }

    private void OnTitleMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_titleMouseDownPos is null) return;
        _titleMouseDownPos = null;
        TitleHitTarget.ReleaseMouseCapture();
        e.Handled = true;
        BeginRename();
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TitleEditBox.Visibility == Visibility.Visible) return;
        if (IsInside<Button>(e.OriginalSource as DependencyObject)) return;
        if (IsInside(e.OriginalSource as DependencyObject, TitleHitTarget)) return;
        if (Config.IsLocked || e.LeftButton != MouseButtonState.Pressed) return;

        StartFenceDrag();
    }

    private void OnSideTabMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInside<Button>(e.OriginalSource as DependencyObject)) return;
        if (Config.IsLocked || e.LeftButton != MouseButtonState.Pressed) return;
        StartFenceDrag();
    }

    private void StartFenceDrag()
    {
        if (Config.IsLocked) return;
        _isDraggingOrResizing = true;
        _hoverExpandTimer.Stop();
        _hoverCollapseTimer.Stop();
        try
        {
            _lastSnapState = default;
            DragMove();

            if ((_lastSnapState.ScreenEdges & DesktopLayerHelper.SnapEdges.Left) != 0)
                Config.DockedSide = FenceDockSide.Left;
            else if ((_lastSnapState.ScreenEdges & DesktopLayerHelper.SnapEdges.Right) != 0)
                Config.DockedSide = FenceDockSide.Right;
            else
                Config.DockedSide = FenceDockSide.None;

            DesktopLayerHelper.SnapEdges allEdges = _lastSnapState.ScreenEdges | _lastSnapState.SiblingEdges;
            bool snappedX = (allEdges & (DesktopLayerHelper.SnapEdges.Left | DesktopLayerHelper.SnapEdges.Right)) != 0;
            bool snappedY = (allEdges & (DesktopLayerHelper.SnapEdges.Top | DesktopLayerHelper.SnapEdges.Bottom)) != 0;

            if (Config.DockedSide == FenceDockSide.None && _snapToGrid())
            {
                int g = Math.Max(4, _gridSize());
                if (!snappedX) Left = Math.Round(Left / g) * g;
                if (!snappedY) Top = Math.Round(Top / g) * g;
            }

            if (Config.DockedSide == FenceDockSide.None)
            {
                var (clampedLeft, clampedTop) = DesktopLayerHelper.ClampToVisibleDesktop(Left, Top, Width, Height);
                Left = clampedLeft;
                Top = clampedTop;
            }

            ApplyRollUpState();
            Config.Left = Left;
            Config.Top = Top;
            _save();
            DesktopLayerHelper.SendToDesktopBottom(_hwnd);
        }
        catch { }
        finally
        {
            _isDraggingOrResizing = false;
        }
    }

    private void OnBodyMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideTile(e.OriginalSource as DependencyObject)) return;
        OpenFenceMenu();
        e.Handled = true;
    }

    private static bool IsInsideTile(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is Border { Name: "TileRoot" }) return true;
            node = GetParent(node);
        }
        return false;
    }

    private void OnHeaderMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        OpenFenceMenu();
        e.Handled = true;
    }

    private void OnMenuBtnClick(object sender, RoutedEventArgs e) => OpenFenceMenu(MenuBtn);

    private void OpenFenceMenu(UIElement? anchor = null)
    {
        var menu = new ContextMenu();
        if (anchor is not null)
        {
            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.Bottom;
        }
        else
        {
            menu.PlacementTarget = HeaderBar;
            menu.Placement = PlacementMode.MousePoint;
        }

        AddMenuItem(menu, "New Fence", _createFence);
        AddMenuItem(menu, "New Folder Portal…", _createPortalFence);
        if (_openRulesWindow is not null)
            AddMenuItem(menu, "Auto-Sort Rules…", _openRulesWindow);

        var tabsSub = new MenuItem { Header = "Tabs" };
        var addBlankTab = new MenuItem { Header = "Add Blank Tab" };
        addBlankTab.Click += (_, _) => AddNewTab();
        tabsSub.Items.Add(addBlankTab);

        var addPortalTab = new MenuItem { Header = "Add Folder Portal Tab…" };
        addPortalTab.Click += (_, _) =>
        {
            using var dlg = new WinForms.FolderBrowserDialog { Description = "Choose folder for new portal tab" };
            if (dlg.ShowDialog() == WinForms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
                AddNewTab(dlg.SelectedPath);
        };
        tabsSub.Items.Add(addPortalTab);

        if (_getMergeCandidates is not null && _mergeFenceInto is not null)
        {
            var others = _getMergeCandidates(this);
            if (others.Count > 0)
            {
                var mergeSub = new MenuItem { Header = "Merge Fence Into This" };
                foreach (var other in others)
                {
                    var capture = other;
                    var item = new MenuItem { Header = capture.Config.Title };
                    item.Click += (_, _) => _mergeFenceInto(capture, this);
                    mergeSub.Items.Add(item);
                }
                tabsSub.Items.Add(new Separator());
                tabsSub.Items.Add(mergeSub);
            }
        }

        if (Config.Tabs.Count > 1 && ActiveTab is { } activeTab)
        {
            tabsSub.Items.Add(new Separator());
            var detachItem = new MenuItem { Header = $"Detach \"{activeTab.Title}\"" };
            detachItem.Click += (_, _) => DetachTab(activeTab);
            tabsSub.Items.Add(detachItem);

            var closeItem = new MenuItem { Header = $"Close \"{activeTab.Title}\"" };
            closeItem.Click += (_, _) => CloseTab(activeTab);
            tabsSub.Items.Add(closeItem);
        }
        menu.Items.Add(tabsSub);

        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Rename Fence", BeginRename);
        AddMenuItem(menu, Config.IsRolledUp ? "Expand Fence" : "Roll Up Fence", ToggleRollUp);
        AddMenuItem(menu, Config.IsLocked ? "Unlock Fence" : "Lock Fence", () =>
        {
            Config.IsLocked = !Config.IsLocked;
            ApplyRollUpState();
            _save();
        });
        var singleClickItem = new MenuItem
        {
            Header = "Single-Click to Open",
            IsCheckable = true,
            IsChecked = _singleClickToOpen()
        };
        singleClickItem.Click += (_, _) => _toggleSingleClickToOpen();
        menu.Items.Add(singleClickItem);

        var hoverExpandItem = new MenuItem
        {
            Header = "Auto-Expand on Hover",
            IsCheckable = true,
            IsChecked = _hoverExpandRolledUp()
        };
        hoverExpandItem.Click += (_, _) => _toggleHoverExpandRolledUp();
        menu.Items.Add(hoverExpandItem);

        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Dock to Left Edge", () => DockToSide(FenceDockSide.Left));
        AddMenuItem(menu, "Dock to Right Edge", () => DockToSide(FenceDockSide.Right));
        if (Config.DockedSide != FenceDockSide.None)
            AddMenuItem(menu, "Undock from Side", () => DockToSide(FenceDockSide.None));

        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Link Folder Portal…", ChoosePortalFolder);
        if (!string.IsNullOrWhiteSpace(ActivePortalFolderPath))
        {
            AddMenuItem(menu, "Unlink Folder Portal", () =>
            {
                ActivePortalFolderPath = null;
                AttachPortalWatcher();
                ApplyRollUpState();
                RefreshItems();
                _save();
            });
        }
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Delete Fence", ConfirmDeleteFence);

        _isContextMenuOpen = true;
        _hoverCollapseTimer.Stop();
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            if (Config.IsRolledUp && _isHoverExpanded && !IsMouseOver)
                _hoverCollapseTimer.Start();
        };
        menu.IsOpen = true;
    }

    private void DockToSide(FenceDockSide side)
    {
        if (Config.DockedSide == FenceDockSide.None && side != FenceDockSide.None)
        {
            Config.Width = Math.Max(MinExpandedWidth, Width);
            if (!Config.IsRolledUp)
                Config.Height = Math.Max(MinExpandedHeight, Height);
        }
        Config.DockedSide = side;
        _isHoverExpanded = false;
        ApplyRollUpState();
        if (side == FenceDockSide.None)
        {
            var (clampedLeft, clampedTop) = DesktopLayerHelper.ClampToVisibleDesktop(Left, Top, Width, Height);
            Left = clampedLeft;
            Top = clampedTop;
        }
        Config.Left = Left;
        Config.Top = Top;
        _save();
        DesktopLayerHelper.SendToDesktopBottom(_hwnd);
    }

    private void ConfirmDeleteFence()
    {
        bool isPortal = !string.IsNullOrWhiteSpace(ActivePortalFolderPath)
            || Config.Tabs.Any(t => !string.IsNullOrWhiteSpace(t.PortalFolderPath));
        string message = isPortal
            ? $"Delete the portal fence \"{Config.Title}\"?\n\nThis only unlinks and removes the fence. No files or folders on disk will be deleted."
            : $"Delete the fence \"{Config.Title}\"?\n\nThis only removes the fence and its shortcuts. No files or folders on disk will be deleted.";

        if (MessageBox.Show(this, message, "Delete Fence", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _deleteFence(this);
        }
    }

    private static void AddMenuItem(ContextMenu menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void BeginRename()
    {
        TitleEditBox.Text = _renamingTab is not null ? _renamingTab.Title : Config.Title;
        TitleHitTarget.Visibility = Visibility.Collapsed;
        TitleEditBox.Visibility = Visibility.Visible;
        TitleEditBox.Focus();
        Keyboard.Focus(TitleEditBox);
        TitleEditBox.SelectAll();
    }

    private void CommitRename()
    {
        if (TitleEditBox.Visibility != Visibility.Visible) return;
        string trimmed = (TitleEditBox.Text ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(trimmed))
        {
            if (_renamingTab is not null)
            {
                _renamingTab.Title = trimmed;
                RefreshTabs();
                _save();
            }
            else
            {
                Config.Title = trimmed;
                TitleText.Text = trimmed;
                SideTitleText.Text = trimmed;
                TitleText.ToolTip = $"{trimmed} — Click to rename";
                Title = trimmed;
                _save();
            }
        }
        _renamingTab = null;
        TitleEditBox.Visibility = Visibility.Collapsed;
        TitleHitTarget.Visibility = Visibility.Visible;
    }

    private void OnTitleEditKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitRename();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _renamingTab = null;
            TitleEditBox.Visibility = Visibility.Collapsed;
            TitleHitTarget.Visibility = Visibility.Visible;
        }
    }

    private void OnTitleEditLostFocus(object sender, RoutedEventArgs e) => CommitRename();

    private void OnRollUpClick(object sender, RoutedEventArgs e) => ToggleRollUp();

    private void ToggleRollUp()
    {
        _hoverExpandTimer.Stop();
        _hoverCollapseTimer.Stop();

        if (Config.IsRolledUp && _isHoverExpanded)
        {
            // Clicking roll-up button while hover-expanded pins it permanently open.
            Config.IsRolledUp = false;
            _isHoverExpanded = false;
        }
        else if (!Config.IsRolledUp)
        {
            Config.Width = Math.Max(MinExpandedWidth, Width);
            Config.Height = Math.Max(MinExpandedHeight, Height);
            Config.IsRolledUp = true;
            _isHoverExpanded = false;
        }
        else
        {
            Config.IsRolledUp = false;
            _isHoverExpanded = false;
        }
        ApplyRollUpState();
        _save();
    }

    private void OnAddItemClick(object sender, RoutedEventArgs e)
    {
        string? portalPath = ActivePortalFolderPath;
        if (!string.IsNullOrWhiteSpace(portalPath))
        {
            DesktopLayerHelper.LaunchTarget(portalPath!);
            return;
        }

        using var dlg = new WinForms.OpenFileDialog
        {
            Title = $"Add item to {Config.Title}",
            Filter = "All files (*.*)|*.*|Programs & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk"
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName))
        {
            AddPath(dlg.FileName);
            RefreshItems();
            _save();
        }
    }

    private void ChoosePortalFolder()
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Choose a folder to mirror inside this fence"
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
        {
            ActivePortalFolderPath = dlg.SelectedPath;
            AttachPortalWatcher();
            ApplyRollUpState();
            RefreshItems();
            _save();
        }
    }

    private void OnBodyDragOver(object sender, DragEventArgs e)
    {
        if (!Config.IsLocked && string.IsNullOrWhiteSpace(ActivePortalFolderPath) && e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = DragDropEffects.Link;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnBodyDrop(object sender, DragEventArgs e)
    {
        if (Config.IsLocked || !string.IsNullOrWhiteSpace(ActivePortalFolderPath)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        bool changed = false;
        foreach (string path in paths)
        {
            if (AddPath(path)) changed = true;
        }
        if (changed)
        {
            RefreshItems();
            _save();
        }
    }

    private bool AddPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var items = ActiveItems;
        if (items.Any(i => string.Equals(i.TargetPath, path, StringComparison.OrdinalIgnoreCase)))
            return false;

        string label = Directory.Exists(path) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(label)) label = Path.GetFileName(path);

        items.Add(new FenceItemEntry
        {
            Label = label,
            TargetPath = path
        });
        return true;
    }

    private static FenceTileVm? ResolveTileVm(object sender) =>
        (sender as FrameworkElement)?.Tag as FenceTileVm
        ?? (sender as FrameworkElement)?.DataContext as FenceTileVm;

    private static bool TryGetTileVmFromMenu(object sender, out FenceTileVm? vm)
    {
        vm = null;
        if (sender is MenuItem { Parent: ContextMenu menu })
        {
            vm = (menu.PlacementTarget as FrameworkElement)?.Tag as FenceTileVm
                ?? (menu.PlacementTarget as FrameworkElement)?.DataContext as FenceTileVm
                ?? menu.Tag as FenceTileVm
                ?? menu.DataContext as FenceTileVm;
        }
        return vm is not null;
    }

    private void LaunchTileWithDebounce(FenceTileVm vm)
    {
        long now = Environment.TickCount64;
        if (string.Equals(_lastLaunchedPath, vm.TargetPath, StringComparison.OrdinalIgnoreCase) &&
            now - _lastLaunchTick < 450)
        {
            return;
        }
        _lastLaunchedPath = vm.TargetPath;
        _lastLaunchTick = now;
        DesktopLayerHelper.LaunchTarget(vm.TargetPath, vm.Arguments);
        if (_isPeeking) _onItemLaunched?.Invoke();
    }

    private void OnTileMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var vm = ResolveTileVm(sender);
        if (vm is null) return;

        if (_singleClickToOpen())
        {
            _pressedTile = vm;
            e.Handled = true;
        }
        else if (e.ClickCount == 2)
        {
            LaunchTileWithDebounce(vm);
            e.Handled = true;
        }
    }

    private void OnTileMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_singleClickToOpen() || _pressedTile is null) return;
        var vm = ResolveTileVm(sender);
        var pressed = _pressedTile;
        _pressedTile = null;
        if (vm is not null && ReferenceEquals(vm, pressed))
        {
            LaunchTileWithDebounce(vm);
            e.Handled = true;
        }
    }

    private void OnTileMouseLeave(object sender, MouseEventArgs e) => _pressedTile = null;

    private void OnTileOpenClick(object sender, RoutedEventArgs e)
    {
        if (TryGetTileVmFromMenu(sender, out var vm) && vm is not null)
            DesktopLayerHelper.LaunchTarget(vm.TargetPath, vm.Arguments);
    }

    private void OnTileRunAdminClick(object sender, RoutedEventArgs e)
    {
        if (TryGetTileVmFromMenu(sender, out var vm) && vm is not null)
            DesktopLayerHelper.LaunchTarget(vm.TargetPath, vm.Arguments, asAdmin: true);
    }

    private void OnTileRevealClick(object sender, RoutedEventArgs e)
    {
        if (TryGetTileVmFromMenu(sender, out var vm) && vm is not null)
            DesktopLayerHelper.RevealInExplorer(vm.TargetPath);
    }

    private void OnTileRemoveClick(object sender, RoutedEventArgs e)
    {
        if (TryGetTileVmFromMenu(sender, out var vm) && vm is not null && !vm.IsPortalItem)
        {
            ActiveItems.RemoveAll(i => i.Id == vm.Id);
            RefreshItems();
            _save();
        }
    }

    private void OnEdgeResizeStarted(object sender, DragStartedEventArgs e)
    {
        if (Config.IsLocked) return;
        _activeResizeTag = (sender as FrameworkElement)?.Tag as string ?? "BR";
        _resizeStartCursor = DesktopLayerHelper.GetCursorPositionDips(_hwnd);
        _resizeStartRect = new Rect(Left, Top, Width, Height);
        _isDraggingOrResizing = true;
        _hoverCollapseTimer.Stop();
    }

    private void OnEdgeResizeDelta(object sender, DragDeltaEventArgs e)
    {
        if (Config.IsLocked || string.IsNullOrEmpty(_activeResizeTag)) return;

        Point cursor = DesktopLayerHelper.GetCursorPositionDips(_hwnd);
        double dx = cursor.X - _resizeStartCursor.X;
        double dy = cursor.Y - _resizeStartCursor.Y;

        double left = _resizeStartRect.Left;
        double top = _resizeStartRect.Top;
        double right = _resizeStartRect.Right;
        double bottom = _resizeStartRect.Bottom;

        if (_activeResizeTag.Contains('L'))
            left = Math.Min(right - MinExpandedWidth, _resizeStartRect.Left + dx);
        if (_activeResizeTag.Contains('R'))
            right = Math.Max(left + MinExpandedWidth, _resizeStartRect.Right + dx);
        if (_activeResizeTag.Contains('T'))
            top = Math.Min(bottom - MinExpandedHeight, _resizeStartRect.Top + dy);
        if (_activeResizeTag.Contains('B'))
            bottom = Math.Max(top + MinExpandedHeight, _resizeStartRect.Bottom + dy);

        Left = left;
        Top = top;
        Width = Math.Max(MinExpandedWidth, right - left);
        Height = Math.Max(MinExpandedHeight, bottom - top);
    }

    private void OnEdgeResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        _activeResizeTag = string.Empty;
        _isDraggingOrResizing = false;
        if (Config.IsLocked) return;

        bool snappedW = false;
        bool snappedH = false;
        if (DesktopLayerHelper.TryGetMonitorWorkAreaDips(_hwnd, out var wa))
        {
            if (Math.Abs((Left + Width) - wa.Right) <= 16)
            {
                Width = Math.Max(MinExpandedWidth, wa.Right - Left);
                snappedW = true;
            }
            if (Math.Abs((Top + Height) - wa.Bottom) <= 16)
            {
                Height = Math.Max(MinExpandedHeight, wa.Bottom - Top);
                snappedH = true;
            }
            if (Config.DockedSide == FenceDockSide.Left)
                Left = wa.Left;
            else if (Config.DockedSide == FenceDockSide.Right)
                Left = wa.Right - Width;
        }

        if (_snapToGrid())
        {
            int g = Math.Max(4, _gridSize());
            if (!snappedW) Width = Math.Max(MinExpandedWidth, Math.Round(Width / g) * g);
            if (!snappedH) Height = Math.Max(MinExpandedHeight, Math.Round(Height / g) * g);
        }

        Config.Left = Left;
        Config.Top = Top;
        Config.Width = Width;
        Config.Height = Height;
        _save();
        DesktopLayerHelper.SendToDesktopBottom(_hwnd);
    }
}
