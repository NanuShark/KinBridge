using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using KinBar.Core.Interop;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

/// <summary>
/// Optional documented SHAppBarMessage registration service.
/// Strictly inactive while SafePreviewMode is ON (the default).
/// Always removes its AppBar registration on disable or shutdown.
/// </summary>
public sealed class AppBarService : IDisposable
{
    private const uint CallbackMessage = NativeMethods.WM_APP + 0x42;

    private Window? _anchorWindow;
    private IntPtr _anchorHwnd;
    private HwndSource? _anchorSource;
    private DockEdge _lastEdge;
    private int _lastReserveHeightPx;
    private string? _lastDisplay;
    private bool _isRegistered;
    private bool _disposed;

    public bool IsRegistered => _isRegistered;
    public NativeMethods.RECT ReservedRect { get; private set; }

    public void Configure(bool safePreviewMode, DockEdge edge, int reserveHeightPx, string? display = null)
    {
        if (_disposed)
        {
            return;
        }

        if (safePreviewMode || reserveHeightPx <= 0)
        {
            Unregister();
            return;
        }

        // Unregister prior reservation so WorkRect does not double-subtract our own AppBar.
        if (_isRegistered)
            Unregister();

        _lastEdge = edge;
        _lastReserveHeightPx = reserveHeightPx;
        _lastDisplay = display;

        // Explorer can retain its work-area reservation while its window is hidden.
        // Only request the additional space KinBar needs.
        var monitor = DwmGlassHelper.SelectDisplay(DwmGlassHelper.GetMonitors(), display);
        int occupied = edge == DockEdge.Top
            ? monitor.WorkRect.Top - monitor.MonitorRect.Top
            : monitor.MonitorRect.Bottom - monitor.WorkRect.Bottom;
        reserveHeightPx -= Math.Max(0, occupied);
        if (reserveHeightPx <= 0)
        {
            Unregister();
            return;
        }
        EnsureAnchorWindow();
        RegisterOrUpdate(edge, reserveHeightPx, monitor);
    }

    private void EnsureAnchorWindow()
    {
        if (_anchorWindow is not null && _anchorHwnd != IntPtr.Zero)
        {
            return;
        }

        _anchorWindow = new Window
        {
            Width = 1,
            Height = 1,
            Left = -32000,
            Top = -32000,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            AllowsTransparency = true,
            Opacity = 0
        };
        _anchorWindow.Show();
        _anchorHwnd = new WindowInteropHelper(_anchorWindow).Handle;
        DwmGlassHelper.ConfigureToolWindow(_anchorHwnd, noActivate: true);
        _anchorSource = HwndSource.FromHwnd(_anchorHwnd);
        _anchorSource?.AddHook(AnchorWndProc);
    }

    private IntPtr AnchorWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)CallbackMessage && wParam.ToInt64() == 1 /* ABN_POSCHANGED */ && _isRegistered && !_disposed)
        {
            handled = true;
            var monitor = DwmGlassHelper.SelectDisplay(DwmGlassHelper.GetMonitors(), _lastDisplay);
            RegisterOrUpdate(_lastEdge, _lastReserveHeightPx, monitor);
        }
        return IntPtr.Zero;
    }

    private void RegisterOrUpdate(DockEdge edge, int reserveHeightPx, MonitorBounds primary)
    {
        if (_anchorHwnd == IntPtr.Zero)
        {
            return;
        }

        var abd = new NativeMethods.APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.APPBARDATA>(),
            hWnd = _anchorHwnd,
            uCallbackMessage = CallbackMessage
        };

        if (!_isRegistered)
        {
            if (NativeMethods.SHAppBarMessage(NativeMethods.ABM_NEW, ref abd) == 0)
            {
                _anchorWindow?.Close();
                _anchorWindow = null;
                _anchorHwnd = 0;
                return;
            }
            _isRegistered = true;
        }

        abd.uEdge = edge == DockEdge.Top ? NativeMethods.ABE_TOP : NativeMethods.ABE_BOTTOM;
        abd.rc = new NativeMethods.RECT
        {
            Left = primary.MonitorRect.Left,
            Right = primary.MonitorRect.Right,
            Top = edge == DockEdge.Top ? primary.MonitorRect.Top : primary.MonitorRect.Bottom - reserveHeightPx,
            Bottom = edge == DockEdge.Top ? primary.MonitorRect.Top + reserveHeightPx : primary.MonitorRect.Bottom
        };

        NativeMethods.SHAppBarMessage(NativeMethods.ABM_QUERYPOS, ref abd);

        if (edge == DockEdge.Top)
        {
            abd.rc.Bottom = abd.rc.Top + reserveHeightPx;
        }
        else
        {
            abd.rc.Top = abd.rc.Bottom - reserveHeightPx;
        }

        NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETPOS, ref abd);
        ReservedRect = abd.rc;
    }

    public void Unregister()
    {
        if (!_isRegistered || _anchorHwnd == IntPtr.Zero)
        {
            return;
        }

        var abd = new NativeMethods.APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.APPBARDATA>(),
            hWnd = _anchorHwnd
        };

        try
        {
            NativeMethods.SHAppBarMessage(NativeMethods.ABM_REMOVE, ref abd);
        }
        catch
        {
            // Ignore shutdown edge cases.
        }

        _isRegistered = false;
        ReservedRect = default;

        if (_anchorWindow is not null)
        {
            _anchorWindow.Close();
            _anchorWindow = null;
            _anchorHwnd = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Unregister();
    }
}
