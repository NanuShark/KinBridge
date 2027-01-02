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

    private sealed record FenceTabVm(string Id, string Title, bool IsActive, bool IsPortal, Visibility PortalIconVisibility, bool Cards, string CountText)
    {
        public double UnderlineWidth => Cards ? 0 : 16;
    }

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
    private bool _isDraggingFence;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private DesktopLayerHelper.RECT _dragStartRectPx;
    private int _lastMovedX = int.MinValue;
    private int _lastMovedY = int.MinValue;
    private bool _dragMoved;
    private bool _isOccluded;
    private bool _portalRefreshDeferred;
    private bool _isPeeking;
    private FenceTabConfig? _renamingTab;
    private Point _resizeStartCursor;
    private Rect _resizeStartRect;
    private string _activeResizeTag = string.Empty;
    private List<(string Title, double Width, double Height)> _resizeSiblings = [];
    private bool _matchedSiblingWidth;
    private bool _matchedSiblingHeight;
    private DesktopLayerHelper.SnapState _lastSnapState;
    private Point? _titleMouseDownPos;
    private FenceTileVm? _pressedTile;
    private FenceTileVm? _dragCandidateTile;
    private Point _dragStartPoint;
    private const string FenceTileDragFormat = "CoreKin.KinDeck.FenceTile";
    private sealed record FenceTileDragData(
        FenceWindow SourceWindow,
        string ItemId,
        string Label,
        string TargetPath,
        string? Arguments,
        bool IsPortalItem);
    private string? _lastLaunchedPath;
    private long _lastLaunchTick;
    private long _lastDragOverTick;
    private IntPtr _lastMirrorSiblingHwnd;

    private static readonly string ManagedFencesRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CoreKin", "KinDeck", "Fences");

    private string GetManagedFenceFolder() => Path.Combine(ManagedFencesRoot, Config.Id);

    private static bool IsInManagedFencesRoot(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string root = Path.GetFullPath(ManagedFencesRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private bool IsCursorInsideWindowBounds()
    {
        if (_hwnd == IntPtr.Zero) return IsMouseOver;
        Point pt = DesktopLayerHelper.GetCursorPositionDips(_hwnd);
        return pt.X >= Left && pt.X <= Left + Width && pt.Y >= Top && pt.Y <= Top + Height;
    }

    private static string GetUniqueDirectoryPath(string destDir, string dirName)
    {
        string candidate = Path.Combine(destDir, dirName);
        if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        for (int i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(destDir, $"{dirName} ({i})");
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }
        return Path.Combine(destDir, $"{dirName}-{Guid.NewGuid():N}");
    }

    private static bool TryMoveFileSystemEntry(string sourcePath, string destDir, out string newPath) =>
        TryMoveFileSystemEntry(sourcePath, destDir, out newPath, out _);

    private static bool TryMoveFileSystemEntry(string sourcePath, string destDir, out string newPath, out bool accessDenied)
    {
        newPath = sourcePath;
        accessDenied = false;
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(destDir))
                return false;

            bool isFile = File.Exists(sourcePath);
            bool isDir = !isFile && Directory.Exists(sourcePath);
            if (!isFile && !isDir) return false;

            string fullSrc = Path.GetFullPath(sourcePath);
            string fullDestDir = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? srcDir = Path.GetDirectoryName(fullSrc)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(srcDir, fullDestDir, StringComparison.OrdinalIgnoreCase))
            {
                newPath = fullSrc;
                return true;
            }

            Directory.CreateDirectory(fullDestDir);
            int[] retryDelaysMs = [40, 80, 150];

            if (isFile)
            {
                string dest = GetUniqueDestinationPath(fullDestDir, Path.GetFileName(fullSrc));
                string? srcRoot = Path.GetPathRoot(fullSrc);
                string? dstRoot = Path.GetPathRoot(fullDestDir);
                bool sameVolume = string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase);

                if (sameVolume)
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            File.Move(fullSrc, dest);
                            newPath = dest;
                            DesktopShellHelper.NotifyFileMoved(fullSrc, dest, isDirectory: false);
                            return true;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            accessDenied = true;
                            return false;
                        }
                        catch (IOException) when (attempt < retryDelaysMs.Length)
                        {
                            Thread.Sleep(retryDelaysMs[attempt]);
                        }
                    }
                }
                else
                {
                    File.Copy(fullSrc, dest, overwrite: false);
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            File.Delete(fullSrc);
                            newPath = dest;
                            DesktopShellHelper.NotifyFileMoved(fullSrc, dest, isDirectory: false);
                            return true;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
                            accessDenied = true;
                            return false;
                        }
                        catch (IOException) when (attempt < retryDelaysMs.Length)
                        {
                            Thread.Sleep(retryDelaysMs[attempt]);
                        }
                        catch (IOException)
                        {
                            // Roll back copy so we never leave an orphan duplicate on both Desktop and Fence.
                            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
                            return false;
                        }
                    }
                }
            }
            else
            {
                string? srcRoot = Path.GetPathRoot(fullSrc);
                string? dstRoot = Path.GetPathRoot(fullDestDir);
                if (!string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase))
                    return false;
                string dest = GetUniqueDirectoryPath(fullDestDir, Path.GetFileName(fullSrc.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        Directory.Move(fullSrc, dest);
                        newPath = dest;
                        DesktopShellHelper.NotifyFileMoved(fullSrc, dest, isDirectory: true);
                        return true;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        accessDenied = true;
                        return false;
                    }
                    catch (IOException) when (attempt < retryDelaysMs.Length)
                    {
                        Thread.Sleep(retryDelaysMs[attempt]);
                    }
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            accessDenied = true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool RestoreManagedItemToDesktop(string targetPath, Func<string, bool>? isStillReferenced = null)
    {
        if (DesktopShellHelper.ExtractClsidFromShellPath(targetPath) is { } clsid)
        {
            if (isStillReferenced is not null && isStillReferenced(targetPath))
                return true;
            DesktopShellHelper.SetDesktopSystemIconHidden(clsid, hidden: false);
            return true;
        }
        if (!IsInManagedFencesRoot(targetPath)) return true;
        if (!File.Exists(targetPath) && !Directory.Exists(targetPath)) return true;
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop)) return false;
        return TryMoveFileSystemEntry(targetPath, desktop, out _);
    }

    private void CleanupEmptyManagedFolder()
    {
        try
        {
            string dir = GetManagedFenceFolder();
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir, recursive: false);
        }
        catch { }
    }

    private bool RestoreAllManagedItemsToDesktop()
    {
        bool allRestored = true;
        foreach (var item in Config.Items.ToList())
        {
            if (RestoreManagedItemToDesktop(item.TargetPath))
                Config.Items.Remove(item);
            else
                allRestored = false;
        }
        foreach (var tab in Config.Tabs.ToList())
        {
            foreach (var item in tab.Items.ToList())
            {
                if (RestoreManagedItemToDesktop(item.TargetPath))
                    tab.Items.Remove(item);
                else
                    allRestored = false;
            }
        }
        CleanupEmptyManagedFolder();
        return allRestored;
    }

    public event Action<IntPtr, DesktopLayerHelper.SnapEdges>? SiblingSnapHighlightChanged;

    public void SetMirrorSnapGlow(DesktopLayerHelper.SnapEdges edges)
    {
        if (_isDraggingOrResizing) return;
        double opacity = 0.92;
        if ((_lastSnapState.ScreenEdges & DesktopLayerHelper.SnapEdges.Left) == 0)
            EdgeGlowLeft.Opacity = (edges & DesktopLayerHelper.SnapEdges.Left) != 0 ? opacity : 0.0;
        if ((_lastSnapState.ScreenEdges & DesktopLayerHelper.SnapEdges.Right) == 0)
            EdgeGlowRight.Opacity = (edges & DesktopLayerHelper.SnapEdges.Right) != 0 ? opacity : 0.0;
        if ((_lastSnapState.ScreenEdges & DesktopLayerHelper.SnapEdges.Top) == 0)
            EdgeGlowTop.Opacity = (edges & DesktopLayerHelper.SnapEdges.Top) != 0 ? opacity : 0.0;
        if ((_lastSnapState.ScreenEdges & DesktopLayerHelper.SnapEdges.Bottom) == 0)
            EdgeGlowBottom.Opacity = (edges & DesktopLayerHelper.SnapEdges.Bottom) != 0 ? opacity : 0.0;
    }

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
            _hoverCollapseTimer?.Stop();
            _hoverCollapseTimer?.Start();
        };

        _hoverCollapseTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(320)
        };
        _hoverCollapseTimer.Tick += (_, _) =>
        {
            if (!Config.IsRolledUp || !_isHoverExpanded)
            {
                _hoverCollapseTimer.Stop();
                return;
            }
            bool cursorOnThisWindow = IsMouseOver || DesktopLayerHelper.IsCursorOverWindow(_hwnd);
            bool activeDragOver = (Environment.TickCount64 - _lastDragOverTick) < 400;
            if (cursorOnThisWindow || activeDragOver || _isContextMenuOpen || _isDraggingOrResizing ||
                TitleEditBox.Visibility == Visibility.Visible)
            {
                // Keep the lightweight watchdog running until the fence can roll back up cleanly.
                return;
            }
            _hoverCollapseTimer.Stop();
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
        ApplyTileLayout();
        TitleText.Text = config.Title;
        SideTitleText.Text = config.Title;
        TitleText.ToolTip = $"{config.Title} — Click to rename";
        Title = config.Title;

        AttachPortalWatcher();
        ApplyRollUpState();
        RefreshItems();
        MouseMove += OnWindowMouseMove;
        MouseLeftButtonUp += OnWindowMouseLeftButtonUp;
        LostMouseCapture += OnWindowLostMouseCapture;
        IsVisibleChanged += OnWindowIsVisibleChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget is not null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        DesktopLayerHelper.ConfigureDesktopToolWindow(_hwnd);
        _hasGlass = true;
        FenceFrame.SetResourceReference(
            Border.BackgroundProperty,
            FrameBrush);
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

        IntPtr targetSibling = state.IsDragging ? state.SnappedSiblingHwnd : IntPtr.Zero;
        if (_lastMirrorSiblingHwnd != IntPtr.Zero && _lastMirrorSiblingHwnd != targetSibling)
            SiblingSnapHighlightChanged?.Invoke(_lastMirrorSiblingHwnd, DesktopLayerHelper.SnapEdges.None);

        _lastMirrorSiblingHwnd = targetSibling;
        if (targetSibling != IntPtr.Zero)
            SiblingSnapHighlightChanged?.Invoke(targetSibling, state.SiblingMirrorEdges);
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

    public void SetOccluded(bool occluded)
    {
        if (_isOccluded == occluded) return;
        _isOccluded = occluded;
        if (occluded)
        {
            _hoverExpandTimer.Stop();
            _hoverCollapseTimer.Stop();
            _portalDebounce.Stop();
        }
        else if (_portalRefreshDeferred)
        {
            _portalRefreshDeferred = false;
            RefreshItems();
        }
    }

    public void UpdateGlassTint(uint tintAbgr)
    {
        _currentTint = tintAbgr;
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
        _portalDebounce.Stop();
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
        _hoverExpandTimer.Stop();
        _hoverCollapseTimer.Stop();
        _portalDebounce.Stop();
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
        AccentBar.Visibility = isPortal ? Visibility.Collapsed : Visibility.Visible;
        PortalBadge.ToolTip = ActivePortalFolderPath;
        UpdateAddButton();

        bool isExpanded = !Config.IsRolledUp || _isHoverExpanded || _isPeeking;
        bool isSideDocked = Config.DockedSide is FenceDockSide.Left or FenceDockSide.Right;
        AddItemBtn.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;
        FooterBorder.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;
        PortalPathBar.Visibility = isExpanded && isPortal ? Visibility.Visible : Visibility.Collapsed;
        TabStripBorder.Visibility = isExpanded && Config.Tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        RefreshTabs();

        if (!DesktopLayerHelper.TryGetMonitorWorkAreaDips(_hwnd, out var wa))
            wa = SystemParameters.WorkArea;

        UpdateAppearance();

        if (!_lastSnapState.IsDragging)
        {
            EdgeGlowLeft.Opacity = Config.DockedSide == FenceDockSide.Left ? 0.38 : 0.0;
            EdgeGlowRight.Opacity = Config.DockedSide == FenceDockSide.Right ? 0.38 : 0.0;
            EdgeGlowTop.Opacity = 0.0;
            EdgeGlowBottom.Opacity = 0.0;
        }

        if (isSideDocked && !isExpanded)
        {
            HeaderBorder.Visibility = Visibility.Collapsed;
            BodyHost.Visibility = Visibility.Collapsed;
            PortalPathBar.Visibility = Visibility.Collapsed;
            FooterBorder.Visibility = Visibility.Collapsed;
            RevealContent(SideTabHost);
            SideTabHost.Visibility = Visibility.Visible;

            SideTitleText.Text = Config.Title;
            SideCountText.Text = CountText.Text;
            SideExpandGlyph.Text = Config.DockedSide == FenceDockSide.Left ? "\uE76C" : "\uE76B";
            SideTabHost.ToolTip = Config.Title;

            Width = SideTabWidth;
            Height = Math.Max(140, Config.Height);
            Left = Config.DockedSide == FenceDockSide.Left ? wa.Left : (wa.Right - SideTabWidth);
            SetResizeThumbsVisible(false);
            return;
        }

        SideTabHost.Visibility = Visibility.Collapsed;
        if (isExpanded) RevealContent(BodyHost);
        else RevealContent(HeaderBorder);
        HeaderBorder.Visibility = Visibility.Visible;

        if (isSideDocked)
        {
            BodyHost.Visibility = Visibility.Visible;
            double targetW = Math.Max(MinExpandedWidth, Config.Width);
            Width = targetW;
            Height = Math.Max(MinExpandedHeight, Config.Height);
            Left = Config.DockedSide == FenceDockSide.Left ? wa.Left : (wa.Right - targetW);
            RollUpGlyph.Text = Config.IsRolledUp && _isHoverExpanded ? "\uE718" :
                Config.DockedSide == FenceDockSide.Left ? "\uE76B" : "\uE76C";
            RollUpBtn.ToolTip = Config.IsRolledUp && _isHoverExpanded
                ? "Pin fence open (currently auto-rolls up)"
                : "Collapse to side edge";
            SetResizeThumbsVisible(!Config.IsLocked, hideLeft: Config.DockedSide == FenceDockSide.Left, hideRight: Config.DockedSide == FenceDockSide.Right);
        }
        else if (!isExpanded)
        {
            BodyHost.Visibility = Visibility.Collapsed;
            Width = Math.Max(MinExpandedWidth, Config.Width);
            Height = RolledUpHeight;
            RollUpGlyph.Text = "\uE70D";
            RollUpBtn.ToolTip = "Expand fence";
            SetResizeThumbsVisible(false);
        }
        else
        {
            BodyHost.Visibility = Visibility.Visible;
            Width = Math.Max(MinExpandedWidth, Config.Width);
            Height = Math.Max(MinExpandedHeight, Config.Height);
            if (Config.IsRolledUp && _isHoverExpanded)
            {
                RollUpGlyph.Text = "\uE718";
                RollUpBtn.ToolTip = "Pin fence open (currently auto-rolls up)";
            }
            else
            {
                RollUpGlyph.Text = "\uE70E";
                RollUpBtn.ToolTip = "Roll up fence (enable auto-roll)";
            }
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
        if (Config.IsLocked || _hwnd == IntPtr.Zero) return;
        if (!DesktopLayerHelper.GetCursorPosPhysical(out _dragStartCursorX, out _dragStartCursorY)) return;
        if (!DesktopLayerHelper.GetWindowRectPhysical(_hwnd, out _dragStartRectPx)) return;

        _isDraggingFence = true;
        _isDraggingOrResizing = true;
        _dragMoved = false;
        _lastMovedX = _dragStartRectPx.Left;
        _lastMovedY = _dragStartRectPx.Top;
        _lastSnapState = default;
        _hoverExpandTimer.Stop();
        _hoverCollapseTimer.Stop();
        CaptureMouse();
    }

    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingFence || _hwnd == IntPtr.Zero) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed)
        {
            FinishFenceDrag();
            return;
        }
        if (!DesktopLayerHelper.GetCursorPosPhysical(out int curX, out int curY)) return;

        int dx = curX - _dragStartCursorX;
        int dy = curY - _dragStartCursorY;
        if (!_dragMoved && Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2) return;
        _dragMoved = true;

        var rawRect = new DesktopLayerHelper.RECT
        {
            Left = _dragStartRectPx.Left + dx,
            Top = _dragStartRectPx.Top + dy,
            Right = _dragStartRectPx.Right + dx,
            Bottom = _dragStartRectPx.Bottom + dy
        };

        bool bypassSnap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        var (snapped, snapState) = DesktopLayerHelper.ComputeSnappedBounds(
            _hwnd, rawRect, _getSiblingHwnds(this), bypassSnap);

        if (snapped.Left != _lastMovedX || snapped.Top != _lastMovedY)
        {
            _lastMovedX = snapped.Left;
            _lastMovedY = snapped.Top;
            DesktopLayerHelper.MoveWindowPhysical(_hwnd, snapped.Left, snapped.Top, _isPeeking);
        }

        if (snapState != _lastSnapState)
            OnSnapStateChanged(snapState);
    }

    private void OnWindowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingFence) FinishFenceDrag();
    }

    private void OnWindowLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDraggingFence) FinishFenceDrag();
    }

    private void FinishFenceDrag()
    {
        if (!_isDraggingFence) return;
        _isDraggingFence = false;

        try
        {
            if (IsMouseCaptured) ReleaseMouseCapture();

            var finalSnap = _lastSnapState;
            OnSnapStateChanged(new DesktopLayerHelper.SnapState(finalSnap.ScreenEdges, finalSnap.SiblingEdges, IsDragging: false));

            if (_dragMoved && _hwnd != IntPtr.Zero)
            {
                if (DesktopLayerHelper.GetWindowRectPhysical(_hwnd, out var finalPx))
                {
                    var dips = DesktopLayerHelper.TransformRectFromDevice(
                        _hwnd,
                        new Int32Rect(finalPx.Left, finalPx.Top, finalPx.Right - finalPx.Left, finalPx.Bottom - finalPx.Top));
                    Left = dips.Left;
                    Top = dips.Top;
                }

                if ((finalSnap.ScreenEdges & DesktopLayerHelper.SnapEdges.Left) != 0)
                    Config.DockedSide = FenceDockSide.Left;
                else if ((finalSnap.ScreenEdges & DesktopLayerHelper.SnapEdges.Right) != 0)
                    Config.DockedSide = FenceDockSide.Right;
                else
                    Config.DockedSide = FenceDockSide.None;

                DesktopLayerHelper.SnapEdges allEdges = finalSnap.ScreenEdges | finalSnap.SiblingEdges;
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
                if (!_isPeeking) DesktopLayerHelper.SendToDesktopBottom(_hwnd);
            }
        }
        catch { }
        finally
        {
            _isDraggingOrResizing = false;
            _dragMoved = false;
            if (Config.IsRolledUp && _isHoverExpanded)
            {
                _hoverCollapseTimer.Stop();
                _hoverCollapseTimer.Start();
            }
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

        AddAppearanceMenu(menu);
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

        if (!Config.IsLocked && _getMergeCandidates is not null)
        {
            var others = _getMergeCandidates(this);
            if (others.Count > 0)
            {
                var matchSub = new MenuItem { Header = "Match Size With" };
                foreach (var other in others)
                {
                    var capture = other;
                    double targetW = Math.Max(MinExpandedWidth, capture.Config.Width);
                    double targetH = Math.Max(MinExpandedHeight, capture.Config.Height);
                    var item = new MenuItem { Header = $"{capture.Config.Title} ({Math.Round(targetW):0} × {Math.Round(targetH):0})" };
                    item.Click += (_, _) =>
                    {
                        if (Config.IsRolledUp)
                        {
                            Config.IsRolledUp = false;
                            _isHoverExpanded = false;
                            ApplyRollUpState();
                        }
                        Width = targetW;
                        Height = targetH;
                        var (clampedLeft, clampedTop) = DesktopLayerHelper.ClampToVisibleDesktop(Left, Top, Width, Height);
                        Left = clampedLeft;
                        Top = clampedTop;
                        Config.Width = Width;
                        Config.Height = Height;
                        Config.Left = Left;
                        Config.Top = Top;
                        _save();
                        DesktopLayerHelper.SendToDesktopBottom(_hwnd);
                    };
                    matchSub.Items.Add(item);
                }
                menu.Items.Add(matchSub);
            }
        }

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
            if (!RestoreAllManagedItemsToDesktop())
            {
                RefreshItems();
                _save();
                MessageBox.Show(
                    this,
                    "One or more files could not be moved back to the Desktop because they are open or in use.\n\nClose them and try deleting this fence again so no files are lost.",
                    "KinDeck",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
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
        if (Config.IsRolledUp && _isHoverExpanded && !IsMouseOver && !_isContextMenuOpen && !_isDraggingOrResizing)
            _hoverCollapseTimer.Start();
    }

    public void ExpandTemporarily()
    {
        if (!Config.IsRolledUp) return;
        _hoverExpandTimer.Stop();
        _hoverCollapseTimer.Stop();
        _isHoverExpanded = true;
        ApplyRollUpState();
        _hoverCollapseTimer.Start();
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

    private void OnPortalPathClick(object sender, MouseButtonEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(ActivePortalFolderPath) && Directory.Exists(ActivePortalFolderPath))
            DesktopLayerHelper.LaunchTarget(ActivePortalFolderPath!);
    }

    private void OnAddItemClick(object sender, RoutedEventArgs e)
    {
        string? portalPath = ActivePortalFolderPath;
        if (!string.IsNullOrWhiteSpace(portalPath))
        {
            if (PortalNeedsRetry || !Directory.Exists(portalPath))
            {
                AttachPortalWatcher();
                RefreshItems();
                return;
            }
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

    private void OnFenceDragEnter(object sender, DragEventArgs e)
    {
        _lastDragOverTick = Environment.TickCount64;
        _hoverExpandTimer.Stop();
        if (Config.IsRolledUp && !_isHoverExpanded &&
            (e.Data.GetDataPresent(FenceTileDragFormat) ||
             e.Data.GetDataPresent(DataFormats.FileDrop) ||
             DesktopShellHelper.HasShellIdListData(e.Data)))
        {
            _isHoverExpanded = true;
            ApplyRollUpState();
        }
        if (Config.IsRolledUp && _isHoverExpanded && !_hoverCollapseTimer.IsEnabled)
            _hoverCollapseTimer.Start();
    }

    private void OnFenceDragLeave(object sender, DragEventArgs e)
    {
        if (Config.IsRolledUp && _isHoverExpanded && !DesktopLayerHelper.IsCursorOverWindow(_hwnd))
        {
            _lastDragOverTick = 0;
            _hoverCollapseTimer.Stop();
            _hoverCollapseTimer.Start();
        }
    }

    private void OnBodyDragOver(object sender, DragEventArgs e)
    {
        _lastDragOverTick = Environment.TickCount64;

        bool hasTile = e.Data.GetDataPresent(FenceTileDragFormat);
        bool hasFile = e.Data.GetDataPresent(DataFormats.FileDrop);
        bool hasShell = DesktopShellHelper.HasShellIdListData(e.Data);
        if (Config.IsRolledUp && !_isHoverExpanded && (hasTile || hasFile || hasShell))
        {
            _isHoverExpanded = true;
            ApplyRollUpState();
        }
        if (Config.IsRolledUp && _isHoverExpanded && !_hoverCollapseTimer.IsEnabled)
            _hoverCollapseTimer.Start();

        if (PortalNeedsRetry)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (e.Data.GetData(FenceTileDragFormat) is FenceTileDragData drag)
        {
            e.Effects = (!Config.IsLocked && !ReferenceEquals(drag.SourceWindow, this))
                ? DragDropEffects.Move
                : DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = (!Config.IsLocked && (hasFile || hasShell))
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnBodyDrop(object sender, DragEventArgs e)
    {
        _lastDragOverTick = 0;
        try
        {
            // An offline portal must never fall through to regular fence storage.
            var folder = ActivePortalFolderPath;
            if (!string.IsNullOrWhiteSpace(folder) && (PortalNeedsRetry || !Directory.Exists(folder)))
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                RefreshItems();
                return;
            }
            if (e.Data.GetData(FenceTileDragFormat) is FenceTileDragData drag)
            {
                if (Config.IsLocked || ReferenceEquals(drag.SourceWindow, this))
                {
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                    return;
                }

                string? destPortal = folder;
                if (!string.IsNullOrWhiteSpace(destPortal))
                {
                    bool movedOrCopied = false;
                    if (DesktopShellHelper.IsVirtualShellPath(drag.TargetPath))
                    {
                        movedOrCopied = DesktopShellHelper.TryCreateShellShortcut(drag.TargetPath, destPortal, drag.Label, out _);
                    }
                    else if (File.Exists(drag.TargetPath) || Directory.Exists(drag.TargetPath))
                    {
                        if (drag.IsPortalItem || IsInManagedFencesRoot(drag.TargetPath))
                        {
                            movedOrCopied = TryMoveFileSystemEntry(drag.TargetPath, destPortal, out _);
                        }
                        else if (File.Exists(drag.TargetPath))
                        {
                            string ext = Path.GetExtension(drag.TargetPath);
                            if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
                            {
                                string dest = GetUniqueDestinationPath(destPortal, Path.GetFileName(drag.TargetPath));
                                try
                                {
                                    File.Copy(drag.TargetPath, dest, overwrite: false);
                                    DesktopShellHelper.NotifyFileCreated(dest, isDirectory: false);
                                    movedOrCopied = true;
                                }
                                catch { }
                            }
                        }
                    }

                    e.Effects = movedOrCopied ? DragDropEffects.Move : DragDropEffects.None;
                    if (movedOrCopied)
                    {
                        RefreshItems();
                        if (drag.IsPortalItem) drag.SourceWindow.RefreshItems();
                    }
                    e.Handled = true;
                    return;
                }

                string effectivePath = drag.TargetPath;
                if (!DesktopShellHelper.IsVirtualShellPath(drag.TargetPath) &&
                    (drag.IsPortalItem || IsInManagedFencesRoot(drag.TargetPath)))
                {
                    if (TryMoveFileSystemEntry(drag.TargetPath, GetManagedFenceFolder(), out string movedPath))
                        effectivePath = movedPath;
                }

                AddShortcutItem(drag.Label, effectivePath, drag.Arguments);
                e.Effects = DragDropEffects.Move;
                _save();
                if (drag.IsPortalItem) drag.SourceWindow.RefreshItems();
                e.Handled = true;
                return;
            }

            if (Config.IsLocked) return;

            string[]? filePaths = e.Data.GetData(DataFormats.FileDrop) as string[];
            var virtualShellItems = DesktopShellHelper.ExtractShellIdListItems(e.Data)
                .Where(x => x.IsVirtualShellItem)
                .ToList();

            if ((filePaths is null || filePaths.Length == 0) && virtualShellItems.Count == 0)
                return;

            var sourceDirsToRefresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var publicDesktopBatch = new List<string>();
            bool movedAny = false;

            string? portalDir = folder;
            if (!string.IsNullOrWhiteSpace(portalDir))
            {
                foreach (var shellItem in virtualShellItems)
                {
                    if (DesktopShellHelper.TryCreateShellShortcut(shellItem.ParsingName, portalDir, shellItem.DisplayName, out _))
                    {
                        movedAny = true;
                        if (shellItem.DesktopClsid is { } clsid)
                            DesktopShellHelper.SetDesktopSystemIconHidden(clsid, hidden: true);
                    }
                }

                if (filePaths is not null)
                {
                    foreach (string path in filePaths)
                    {
                        if (TryMoveFileSystemEntry(path, portalDir, out _, out bool denied))
                        {
                            movedAny = true;
                            string? srcDir = Path.GetDirectoryName(Path.GetFullPath(path));
                            if (!string.IsNullOrEmpty(srcDir)) sourceDirsToRefresh.Add(srcDir);
                        }
                        else if (denied && IsPathInCommonDesktopFolder(path))
                        {
                            publicDesktopBatch.Add(path);
                        }
                    }
                }

                if (publicDesktopBatch.Count > 0)
                {
                    var batchCopy = publicDesktopBatch.ToList();
                    _ = Task.Run(() =>
                    {
                        DesktopShellHelper.TryElevatedMovePublicDesktopFiles(batchCopy, portalDir, out var movedMap);
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (_allowClose || movedMap.Count == 0) return;
                            var dirs = movedMap.Keys
                                .Select(k => Path.GetDirectoryName(Path.GetFullPath(k)))
                                .Where(d => !string.IsNullOrEmpty(d))
                                .Select(d => d!)
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .ToList();
                            RefreshItems();
                            DesktopShellHelper.SchedulePostDropDesktopRefresh(Dispatcher, dirs);
                        });
                    });
                }

                if (movedAny)
                {
                    RefreshItems();
                    DesktopShellHelper.SchedulePostDropDesktopRefresh(Dispatcher, sourceDirsToRefresh);
                }
                e.Effects = (movedAny || publicDesktopBatch.Count > 0) ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
                return;
            }

            bool changed = false;
            foreach (var shellItem in virtualShellItems)
            {
                string normalizedPath = DesktopShellHelper.NormalizeShellPath(shellItem.ParsingName);
                if (AddShortcutItem(shellItem.DisplayName, normalizedPath))
                {
                    changed = true;
                    movedAny = true;
                }
                if (shellItem.DesktopClsid is { } clsid)
                    DesktopShellHelper.SetDesktopSystemIconHidden(clsid, hidden: true);
            }

            if (filePaths is not null)
            {
                string managedDir = GetManagedFenceFolder();
                foreach (string path in filePaths)
                {
                    if (IsPathInUserDesktopFolder(path))
                    {
                        string effectivePath = path;
                        if (TryMoveFileSystemEntry(path, managedDir, out string movedPath, out _))
                        {
                            effectivePath = movedPath;
                            movedAny = true;
                            string? srcDir = Path.GetDirectoryName(Path.GetFullPath(path));
                            if (!string.IsNullOrEmpty(srcDir)) sourceDirsToRefresh.Add(srcDir);
                        }
                        if (AddPath(effectivePath)) changed = true;
                    }
                    else if (IsPathInCommonDesktopFolder(path))
                    {
                        if (TryMoveFileSystemEntry(path, managedDir, out string movedPath, out bool denied))
                        {
                            movedAny = true;
                            string? srcDir = Path.GetDirectoryName(Path.GetFullPath(path));
                            if (!string.IsNullOrEmpty(srcDir)) sourceDirsToRefresh.Add(srcDir);
                            if (AddPath(movedPath)) changed = true;
                        }
                        else if (denied)
                        {
                            publicDesktopBatch.Add(path);
                        }
                        else
                        {
                            if (AddPath(path)) changed = true;
                        }
                    }
                    else
                    {
                        if (AddPath(path)) changed = true;
                    }
                }

                if (publicDesktopBatch.Count > 0)
                {
                    var batchCopy = publicDesktopBatch.ToList();
                    _ = Task.Run(() =>
                    {
                        DesktopShellHelper.TryElevatedMovePublicDesktopFiles(batchCopy, managedDir, out var movedMap);
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (_allowClose) return;
                            bool asyncChanged = false;
                            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (string path in batchCopy)
                            {
                                string normalized = Path.GetFullPath(path);
                                if (movedMap.TryGetValue(normalized, out string? movedPath))
                                {
                                    string? srcDir = Path.GetDirectoryName(normalized);
                                    if (!string.IsNullOrEmpty(srcDir)) dirs.Add(srcDir);
                                    if (AddPath(movedPath)) asyncChanged = true;
                                }
                                else
                                {
                                    if (AddPath(path)) asyncChanged = true;
                                }
                            }
                            if (asyncChanged)
                            {
                                RefreshItems();
                                _save();
                            }
                            if (dirs.Count > 0)
                                DesktopShellHelper.SchedulePostDropDesktopRefresh(Dispatcher, dirs);
                        });
                    });
                }
            }

            if (changed)
            {
                RefreshItems();
                _save();
            }
            if (sourceDirsToRefresh.Count > 0)
                DesktopShellHelper.SchedulePostDropDesktopRefresh(Dispatcher, sourceDirsToRefresh);

            e.Effects = movedAny ? DragDropEffects.Move : (changed ? DragDropEffects.Link : DragDropEffects.None);
            e.Handled = true;
        }
        finally
        {
            if (Config.IsRolledUp && _isHoverExpanded && !IsCursorInsideWindowBounds())
            {
                _hoverCollapseTimer.Stop();
                _hoverCollapseTimer.Start();
            }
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

        _dragCandidateTile = vm;
        _dragStartPoint = e.GetPosition(this);

        if (_singleClickToOpen())
        {
            _pressedTile = vm;
            e.Handled = true;
        }
        else if (e.ClickCount == 2)
        {
            _dragCandidateTile = null;
            LaunchTileWithDebounce(vm);
            e.Handled = true;
        }
    }

    private static bool IsPathInUserDesktopFolder(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string? dir = Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(dir)) return false;
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string profileDesktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop")
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(dir, userDesktop, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(dir, profileDesktop, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPathInCommonDesktopFolder(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string? dir = Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(dir)) return false;
            string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(dir, commonDesktop, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPathInDesktopFolder(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string? dir = Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(dir)) return false;
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(dir, userDesktop, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(dir, commonDesktop, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void TryCopyShortcutToDesktop(string sourcePath)
    {
        try
        {
            if (!File.Exists(sourcePath)) return;
            string ext = Path.GetExtension(sourcePath);
            if (!string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
                return;
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop)) return;
            string dest = Path.Combine(desktop, Path.GetFileName(sourcePath));
            if (!File.Exists(dest))
                File.Copy(sourcePath, dest, overwrite: false);
        }
        catch { }
    }

    private void OnTileMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidateTile is not { } tile)
            return;

        Point current = e.GetPosition(this);
        double minX = Math.Max(6, SystemParameters.MinimumHorizontalDragDistance);
        double minY = Math.Max(6, SystemParameters.MinimumVerticalDragDistance);
        if (Math.Abs(current.X - _dragStartPoint.X) < minX && Math.Abs(current.Y - _dragStartPoint.Y) < minY)
            return;

        _pressedTile = null;
        _dragCandidateTile = null;
        _isDraggingOrResizing = true;
        _hoverCollapseTimer.Stop();

        DragDropEffects result = DragDropEffects.None;
        string? portalDesktopClsid = tile.IsPortalItem
            ? DesktopShellHelper.TryExtractDesktopClsid(tile.TargetPath)
            : null;
        try
        {
            var data = new DataObject();
            data.SetData(FenceTileDragFormat, new FenceTileDragData(
                this,
                tile.Id,
                tile.Label,
                tile.TargetPath,
                tile.Arguments,
                tile.IsPortalItem));

            // Only attach FileDrop for non-Desktop portal items (and never for system icon shortcuts
            // like Recycle Bin) so Explorer never shows "source and destination are the same" or drops a duplicate .lnk.
            if (tile.IsPortalItem &&
                portalDesktopClsid is null &&
                !IsPathInDesktopFolder(tile.TargetPath) &&
                (File.Exists(tile.TargetPath) || Directory.Exists(tile.TargetPath)))
            {
                data.SetData(DataFormats.FileDrop, new[] { tile.TargetPath });
            }

            var allowed = DragDropEffects.Move | DragDropEffects.Copy;
            result = DragDrop.DoDragDrop((DependencyObject)sender, data, allowed);
        }
        finally
        {
            _isDraggingOrResizing = false;
            if (Config.IsRolledUp && _isHoverExpanded && !IsCursorInsideWindowBounds())
                _hoverCollapseTimer.Start();
        }

        if (tile.IsPortalItem)
        {
            if (result == DragDropEffects.Move)
            {
                RefreshItems();
            }
            else if (result == DragDropEffects.None && portalDesktopClsid is not null && DesktopLayerHelper.IsCursorOverDesktop())
            {
                try
                {
                    if (File.Exists(tile.TargetPath))
                    {
                        File.Delete(tile.TargetPath);
                        DesktopShellHelper.NotifyFileDeleted(tile.TargetPath, isDirectory: false);
                    }
                }
                catch { }
                DesktopShellHelper.SetDesktopSystemIconHidden(portalDesktopClsid, hidden: false);
                RefreshItems();
            }
        }
        else if (result == DragDropEffects.Move)
        {
            ActiveItems.RemoveAll(i => i.Id == tile.Id);
            CleanupEmptyManagedFolder();
            RefreshItems();
            _save();
        }
        else if (result == DragDropEffects.None && DesktopLayerHelper.IsCursorOverDesktop())
        {
            if (IsInManagedFencesRoot(tile.TargetPath) || DesktopShellHelper.IsVirtualShellPath(tile.TargetPath))
            {
                if (!RestoreManagedItemToDesktop(tile.TargetPath))
                {
                    MessageBox.Show(
                        this,
                        $"Could not move \"{tile.Label}\" back to the Desktop because it may be open or in use.",
                        "KinDeck",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }
            }
            else if (!IsPathInDesktopFolder(tile.TargetPath))
            {
                TryCopyShortcutToDesktop(tile.TargetPath);
            }
            ActiveItems.RemoveAll(i => i.Id == tile.Id);
            CleanupEmptyManagedFolder();
            RefreshItems();
            _save();
        }
    }

    private void OnTileMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidateTile = null;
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

    private void OnTileMouseLeave(object sender, MouseEventArgs e)
    {
        _pressedTile = null;
        if (e.LeftButton != MouseButtonState.Pressed)
            _dragCandidateTile = null;
    }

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
            if (!RestoreManagedItemToDesktop(vm.TargetPath))
            {
                MessageBox.Show(
                    this,
                    $"Could not move \"{vm.Label}\" back to the Desktop because it may be open or in use.",
                    "KinDeck",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
            ActiveItems.RemoveAll(i => i.Id == vm.Id);
            CleanupEmptyManagedFolder();
            RefreshItems();
            _save();
        }
    }

    private void UpdateResizeHud(double width, double height, bool matchedW, bool matchedH, string? widthTitle, string? heightTitle)
    {
        ResizeDimensionsText.Text = $"{Math.Round(width):0} × {Math.Round(height):0}";

        if (matchedW && matchedH)
        {
            ResizeMatchText.Text = string.Equals(widthTitle, heightTitle, StringComparison.Ordinal)
                ? $"Matches \"{widthTitle}\""
                : $"W = {widthTitle} · H = {heightTitle}";
            ResizeMatchText.Visibility = Visibility.Visible;
            ResizeHudBadge.SetResourceReference(Border.BorderBrushProperty, "Kin.AccentBrush");
        }
        else if (matchedW)
        {
            ResizeMatchText.Text = $"Width = {widthTitle}";
            ResizeMatchText.Visibility = Visibility.Visible;
            ResizeHudBadge.SetResourceReference(Border.BorderBrushProperty, "Kin.AccentBrush");
        }
        else if (matchedH)
        {
            ResizeMatchText.Text = $"Height = {heightTitle}";
            ResizeMatchText.Visibility = Visibility.Visible;
            ResizeHudBadge.SetResourceReference(Border.BorderBrushProperty, "Kin.AccentBrush");
        }
        else
        {
            ResizeMatchText.Visibility = Visibility.Collapsed;
            ResizeHudBadge.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");
        }

        ResizeHudBadge.Visibility = Visibility.Visible;
        EdgeGlowLeft.Opacity = EdgeGlowRight.Opacity = matchedW ? 0.65 : 0;
        EdgeGlowTop.Opacity = EdgeGlowBottom.Opacity = matchedH ? 0.65 : 0;
    }

    private void OnEdgeResizeStarted(object sender, DragStartedEventArgs e)
    {
        if (Config.IsLocked) return;
        _activeResizeTag = (sender as FrameworkElement)?.Tag as string ?? "BR";
        _resizeStartCursor = DesktopLayerHelper.GetCursorPositionDips(_hwnd);
        _resizeStartRect = new Rect(Left, Top, Width, Height);
        _matchedSiblingWidth = false;
        _matchedSiblingHeight = false;
        _resizeSiblings = _getMergeCandidates is null
            ? []
            : _getMergeCandidates(this)
                .Where(w => w.IsVisible && !w.Config.IsRolledUp)
                .Select(w => (w.Config.Title, Math.Max(MinExpandedWidth, w.Width), Math.Max(MinExpandedHeight, w.Height)))
                .ToList();
        _isDraggingOrResizing = true;
        _hoverCollapseTimer.Stop();
        UpdateResizeHud(Width, Height, false, false, null, null);
    }

    private void OnEdgeResizeDelta(object sender, DragDeltaEventArgs e)
    {
        if (Config.IsLocked || string.IsNullOrEmpty(_activeResizeTag)) return;

        Point cursor = DesktopLayerHelper.GetCursorPositionDips(_hwnd);
        double dx = cursor.X - _resizeStartCursor.X;
        double dy = cursor.Y - _resizeStartCursor.Y;
        bool bypassSnap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        var result = DesktopLayerHelper.ComputeResizedBounds(
            _resizeStartRect,
            dx,
            dy,
            _activeResizeTag,
            MinExpandedWidth,
            MinExpandedHeight,
            _resizeSiblings,
            bypassSnap);

        Left = result.Left;
        Top = result.Top;
        Width = result.Width;
        Height = result.Height;
        _matchedSiblingWidth = result.MatchedWidth;
        _matchedSiblingHeight = result.MatchedHeight;
        UpdateResizeHud(result.Width, result.Height, result.MatchedWidth, result.MatchedHeight, result.WidthMatchTitle, result.HeightMatchTitle);
    }

    private void OnEdgeResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        _activeResizeTag = string.Empty;
        _isDraggingOrResizing = false;
        ResizeHudBadge.Visibility = Visibility.Collapsed;
        EdgeGlowLeft.Opacity = 0;
        EdgeGlowRight.Opacity = 0;
        EdgeGlowTop.Opacity = 0;
        EdgeGlowBottom.Opacity = 0;
        if (Config.IsLocked) return;

        bool snappedW = _matchedSiblingWidth;
        bool snappedH = _matchedSiblingHeight;
        _matchedSiblingWidth = false;
        _matchedSiblingHeight = false;
        _resizeSiblings = [];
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
        if (Config.IsRolledUp && _isHoverExpanded)
        {
            _hoverCollapseTimer.Stop();
            _hoverCollapseTimer.Start();
        }
    }
}
