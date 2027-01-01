using System.Windows;
using System.Windows.Threading;
using KinBar.App.Windows;
using KinBar.Core.Interop;
using KinBar.Core.Models;

namespace KinBar.App.Coordination;

/// <summary>
/// Universal anti-flicker hover popover coordinator (180ms open delay, 260ms close grace).
/// Shares one frosted Acrylic HoverDeckWindow across all KinBar widgets.
/// </summary>
public sealed class HoverFlyoutController : IDisposable
{
    // Real DWM Acrylic deck (default) and non-layered live preview deck.
    private readonly HoverDeckWindow _acrylic;
    private readonly HoverDeckWindow _preview;
    private HoverDeckWindow _deckWindow;
    private readonly DispatcherTimer _openTimer;
    private readonly DispatcherTimer _closeTimer;
    private readonly DispatcherTimer _outsideDismissTimer;
    private readonly Func<DockEdge> _getEdge;
    private readonly Func<bool> _usePanelTilt;
    private readonly Func<bool> _hoverPreviewsEnabled;
    private readonly Action<string>? _log;
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private bool _prevLeftDown;
    private bool _prevRightDown;
    private NativeMethods.POINT _dwellPt;
    private int _dwellTicks;

    private string? _pendingKey;
    private Func<UIElement>? _pendingFactory;
    private FrameworkElement? _pendingAnchor;
    private string? _activeKey;
    private string? _dismissingKey;
    private GlassFrame? _selected;
    private void SelectAnchor(FrameworkElement? anchor)
    {
        var edge = _getEdge();
        GlassFrame.Select(_selected, false, edge);
        _selected = GlassFrame.Select(anchor, true, edge);
    }
    private bool _isPinnedOpen;
    private bool _isPointerInDeck;
    private bool _disposed;

    internal bool IsPinnedOpen => _isPinnedOpen;
    internal string? ActiveKey => _activeKey;
    internal HoverDeckWindow ActiveDeck => _deckWindow;

    public HoverFlyoutController(
        Dispatcher dispatcher,
        Func<DockEdge> getEdge,
        Func<bool>? usePanelTilt = null,
        Func<bool>? hoverPreviewsEnabled = null,
        Action<string>? log = null)
    {
        _getEdge = getEdge;
        _usePanelTilt = usePanelTilt ?? (() => false);
        _hoverPreviewsEnabled = hoverPreviewsEnabled ?? (() => true);
        _log = log;
        _acrylic = new HoverDeckWindow(nativePreview: false, usePanelTilt: _usePanelTilt, layered: true);
        _preview = new HoverDeckWindow(nativePreview: true, usePanelTilt: _usePanelTilt, layered: false);

        // 260ms intentional dwell with stillness gate (65ms rapid scrub when a hover card is already visible).
        _openTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(65)
        };
        _openTimer.Tick += (_, _) =>
        {
            if (NativeMethods.GetCursorPos(out var pt))
            {
                if (Math.Abs(pt.X - _dwellPt.X) > 12 || Math.Abs(pt.Y - _dwellPt.Y) > 12)
                {
                    _dwellPt = pt;
                    _dwellTicks = 0;
                    return;
                }
            }
            _dwellTicks++;
            int needed = _deckWindow is not null && _deckWindow.IsVisible && !_isPinnedOpen ? 1 : 4;
            if (_dwellTicks >= needed)
            {
                _openTimer.Stop();
                ShowPending();
            }
        };

        _closeTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(260)
        };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (!_isPointerInDeck && !_isPinnedOpen)
            {
                HideAnimated();
            }
        };

        // Active ONLY while a pinned popover is visible (0% idle CPU, zero global hooks).
        _outsideDismissTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        _outsideDismissTimer.Tick += (_, _) => CheckOutsideDismiss();

        _deckWindow = _acrylic;
        AttachPointerEvents(_acrylic);
        AttachPointerEvents(_preview);
    }

    private void AttachPointerEvents(HoverDeckWindow deck)
    {
        deck.PointerEntered += () =>
        {
            if (!ReferenceEquals(deck, _deckWindow) || !deck.IsVisible) return;
            _isPointerInDeck = true;
            _closeTimer.Stop();
            if (deck.IsDismissing && deck.CancelDismissAndReverse())
            {
                _activeKey = _dismissingKey;
                _dismissingKey = null;
            }
        };
        deck.PointerLeft += () =>
        {
            if (!ReferenceEquals(deck, _deckWindow)) return;
            _isPointerInDeck = false;
            ScheduleClose();
        };
    }

    public void RequestHoverOpen(string key, FrameworkElement anchor, Func<UIElement> contentFactory)
    {
        if (_disposed || !_hoverPreviewsEnabled()) return;

        // Never hijack or unpin an open clicked panel on hover.
        if (_isPinnedOpen && _deckWindow.IsVisible) return;

        _closeTimer.Stop();

        if (_deckWindow.IsDismissing && string.Equals(_dismissingKey, key, StringComparison.OrdinalIgnoreCase))
        {
            _openTimer.Stop();
            if (_deckWindow.CancelDismissAndReverse())
            {
                _activeKey = key;
                _dismissingKey = null;
                return;
            }
        }

        if (string.Equals(_activeKey, key, StringComparison.OrdinalIgnoreCase) && _deckWindow.IsVisible && !_deckWindow.IsDismissing)
        {
            return;
        }

        _isPinnedOpen = false;
        _pendingKey = key;
        _pendingAnchor = anchor;
        _pendingFactory = contentFactory;
        _dwellTicks = 0;
        NativeMethods.GetCursorPos(out _dwellPt);
        _openTimer.Stop();
        _openTimer.Start();
    }

    public void RequestHoverClose()
    {
        if (_disposed) return;
        _openTimer.Stop();
        ScheduleClose();
    }

    public void KeepOpen()
    {
        _closeTimer.Stop();
        _isPinnedOpen = true;
        SelectAnchor(_pendingAnchor);
        StartOutsideWatcher();
    }

    public void TogglePinned(string key, FrameworkElement anchor, Func<UIElement> contentFactory)
    {
        if (_disposed) return;

        if (string.Equals(_activeKey, key, StringComparison.OrdinalIgnoreCase) && _deckWindow.IsVisible && _isPinnedOpen && !_deckWindow.IsDismissing)
        {
            HideAnimated();
            return;
        }

        if (_deckWindow.IsDismissing && string.Equals(_dismissingKey, key, StringComparison.OrdinalIgnoreCase) && _deckWindow.CancelDismissAndReverse())
        {
            _openTimer.Stop();
            _closeTimer.Stop();
            _activeKey = key;
            _dismissingKey = null;
            _isPinnedOpen = true;
            SelectAnchor(anchor);
            StartOutsideWatcher();
            return;
        }

        _openTimer.Stop();
        _closeTimer.Stop();
        _pendingKey = key;
        _pendingAnchor = anchor;
        _pendingFactory = contentFactory;
        _isPinnedOpen = true;
        ShowPending();
        StartOutsideWatcher();
    }

    private void StartOutsideWatcher()
    {
        // Prime AsyncKeyState LSB so prior clicks before pinning never falsely dismiss.
        _ = GetAsyncKeyState(0x01);
        _ = GetAsyncKeyState(0x02);
        _ = GetAsyncKeyState(0x1B);
        _prevLeftDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
        _prevRightDown = (GetAsyncKeyState(0x02) & 0x8000) != 0;
        _outsideDismissTimer.Start();
    }

    private void StopOutsideWatcher() => _outsideDismissTimer.Stop();

    private void CheckOutsideDismiss()
    {
        if (!_isPinnedOpen || !_deckWindow.IsVisible)
        {
            StopOutsideWatcher();
            return;
        }

        if ((GetAsyncKeyState(0x1B) & 0x8001) != 0) // VK_ESCAPE
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                NativeMethods.GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid == _ownPid)
                {
                    HideAnimated();
                    return;
                }
            }
        }

        short ls = GetAsyncKeyState(0x01);
        short rs = GetAsyncKeyState(0x02);
        bool leftDown = (ls & 0x8000) != 0;
        bool rightDown = (rs & 0x8000) != 0;
        bool freshClick = ((ls & 0x0001) != 0) || ((rs & 0x0001) != 0)
            || (leftDown && !_prevLeftDown) || (rightDown && !_prevRightDown);
        _prevLeftDown = leftDown;
        _prevRightDown = rightDown;

        if (!freshClick) return;
        if (!NativeMethods.GetCursorPos(out var pt)) return;

        IntPtr hit = WindowFromPoint(pt);
        if (hit == IntPtr.Zero)
        {
            HideAnimated();
            return;
        }

        NativeMethods.GetWindowThreadProcessId(hit, out uint hitPid);
        if (hitPid != _ownPid)
        {
            HideAnimated();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativeMethods.POINT pt);

    public void DismissAnimated() => HideAnimated();

    private void HideAnimated()
    {
        _openTimer.Stop();
        _closeTimer.Stop();
        StopOutsideWatcher();
        _pendingKey = null;
        _pendingAnchor = null;
        _pendingFactory = null;
        SelectAnchor(null);
        _dismissingKey = _activeKey;
        _activeKey = null;
        _isPinnedOpen = false;
        _isPointerInDeck = false;
        _deckWindow.HideCardAnimated();
    }

    public void HideNow()
    {
        _openTimer.Stop();
        _closeTimer.Stop();
        StopOutsideWatcher();
        _pendingKey = null;
        _pendingAnchor = null;
        _pendingFactory = null;
        SelectAnchor(null);
        _dismissingKey = null;
        _activeKey = null;
        _isPinnedOpen = false;
        _isPointerInDeck = false;
        _deckWindow.HideCard();
    }

    private void ShowPending()
    {
        if (_pendingAnchor is null || _pendingFactory is null || string.IsNullOrEmpty(_pendingKey))
        {
            return;
        }

        if (PresentationSource.FromVisual(_pendingAnchor) is null)
        {
            return;
        }

        try
        {
            NativeMethods.RECT rect;
            try
            {
                Point tl = _pendingAnchor.PointToScreen(new Point(0, 0));
                Point br = _pendingAnchor.PointToScreen(new Point(_pendingAnchor.ActualWidth, _pendingAnchor.ActualHeight));
                rect = new NativeMethods.RECT
                {
                    Left = (int)Math.Round(tl.X),
                    Top = (int)Math.Round(tl.Y),
                    Right = (int)Math.Round(br.X),
                    Bottom = (int)Math.Round(br.Y)
                };
            }
            catch (InvalidOperationException)
            {
                var owner = Window.GetWindow(_pendingAnchor);
                IntPtr ownerHwnd = owner is not null ? new System.Windows.Interop.WindowInteropHelper(owner).Handle : IntPtr.Zero;
                if (ownerHwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(ownerHwnd, out rect))
                    return;
            }

            SelectAnchor(_isPinnedOpen ? _pendingAnchor : null);
            _activeKey = _pendingKey;
            UIElement content = _pendingFactory();
            var next = content is HoverCards.AppPreviewCard { HasPreview: true }
                ? _preview
                : _acrylic;
            if (next != _deckWindow)
            {
                _isPointerInDeck = false;
                _dismissingKey = null;
                _deckWindow.HideCard();
                _deckWindow = next;
            }
            _deckWindow.ShowCard(content, rect, _getEdge());
            // Only an explicit opening can take keyboard focus. Hover previews stay passive.
            if (_isPinnedOpen && _deckWindow.Activate())
            {
                if (content is HoverCards.CenterDeckCard center) center.FocusShortcut();
                else if (content is HoverCards.ClockDetailCard clock) clock.FocusCalendar();
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Hover popover error ({_pendingKey}): {ex.Message}");
            HideNow();
        }
    }

    private void ScheduleClose()
    {
        if (!_isPinnedOpen)
        {
            _closeTimer.Stop();
            _closeTimer.Start();
        }
    }

    public void UpdateAcrylicTint(uint tint)
    {
        _acrylic.UpdateAcrylicTint(tint);
        _preview.UpdateAcrylicTint(tint);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _openTimer.Stop();
        _closeTimer.Stop();
        StopOutsideWatcher();
        _acrylic.Close();
        _preview.Close();
    }
}
