using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace KinDeck.App.Services;

/// <summary>
/// AV-friendly global Peek hotkey (Ctrl+Alt+Space) and empty-desktop double-click detector (Quick Hide)
/// using a message-only HwndSource, RegisterHotKey, and RegisterRawInputDevices (zero hooks, zero polling).
/// </summary>
public sealed class DesktopGestureService : IDisposable
{
    private static readonly IntPtr HWND_MESSAGE = new(-3);
    private const int HotkeyIdPeek = 1;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_SPACE = 0x20;

    private const int WM_HOTKEY = 0x0312;
    private const int WM_INPUT = 0x00FF;

    private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    private const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
    private const uint RIDEV_REMOVE = 0x00000001;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEMOUSE = 0;
    private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;

    private const uint LVM_GETSELECTEDCOUNT = 0x1032;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const int RawInputBufferSize = 256;
    private const int SM_CXDOUBLECLK = 36;
    private const int SM_CYDOUBLECLK = 37;

    private HwndSource? _source;
    private IntPtr _hwnd;
    private IntPtr _rawInputBuffer;
    private long _lastClickTick;
    private POINT _lastClickPt;
    private bool _hotkeyRegistered;
    private bool _rawInputRegistered;
    private bool _disposed;

    public bool QuickHideEnabled { get; set; } = true;

    public event Action? PeekRequested;
    public event Action? DesktopDoubleClicked;

    public void Start()
    {
        if (_disposed || _source is not null) return;

        var parameters = new HwndSourceParameters("KinDeckGestureSink")
        {
            ParentWindow = HWND_MESSAGE,
            Width = 0,
            Height = 0
        };

        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _rawInputBuffer = Marshal.AllocHGlobal(RawInputBufferSize);
        _source.AddHook(WndProc);

        try
        {
            _hotkeyRegistered = RegisterHotKey(_hwnd, HotkeyIdPeek, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_SPACE);
        }
        catch { }

        try
        {
            var devices = new RAWINPUTDEVICE[]
            {
                new()
                {
                    usUsagePage = HID_USAGE_PAGE_GENERIC,
                    usUsage = HID_USAGE_GENERIC_MOUSE,
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = _hwnd
                }
            };
            _rawInputRegistered = RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyIdPeek)
        {
            handled = true;
            PeekRequested?.Invoke();
            return IntPtr.Zero;
        }

        if (msg == WM_INPUT && QuickHideEnabled && lParam != IntPtr.Zero)
        {
            HandleRawInput(lParam);
        }

        return IntPtr.Zero;
    }

    private void HandleRawInput(IntPtr hRawInput)
    {
        try
        {
            if (_rawInputBuffer == IntPtr.Zero) return;
            uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            uint size = RawInputBufferSize;
            uint copied = GetRawInputData(hRawInput, RID_INPUT, _rawInputBuffer, ref size, headerSize);
            if (copied == unchecked((uint)-1) || copied == 0 || size < headerSize + (uint)Marshal.SizeOf<RAWINPUTMOUSE>())
                return;

            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(_rawInputBuffer);
            if (header.dwType != RIM_TYPEMOUSE)
                return;

            IntPtr mousePtr = IntPtr.Add(_rawInputBuffer, (int)headerSize);
            var mouse = Marshal.PtrToStructure<RAWINPUTMOUSE>(mousePtr);
            if ((mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_UP) == 0)
                return;

            if (!GetCursorPos(out var pt))
                return;

            IntPtr hit = WindowFromPoint(pt);
            if (!IsEmptyDesktopClick(hit))
            {
                _lastClickTick = 0;
                return;
            }

            long now = Environment.TickCount64;
            uint dblTime = Math.Max(150u, GetDoubleClickTime());
            int maxDx = Math.Max(6, GetSystemMetrics(SM_CXDOUBLECLK));
            int maxDy = Math.Max(6, GetSystemMetrics(SM_CYDOUBLECLK));

            if (_lastClickTick > 0 &&
                (now - _lastClickTick) <= dblTime &&
                Math.Abs(pt.X - _lastClickPt.X) <= maxDx &&
                Math.Abs(pt.Y - _lastClickPt.Y) <= maxDy)
            {
                _lastClickTick = 0;
                DesktopDoubleClicked?.Invoke();
            }
            else
            {
                _lastClickTick = now;
                _lastClickPt = pt;
            }
        }
        catch { }
    }

    private static bool IsEmptyDesktopClick(IntPtr hit)
    {
        if (hit == IntPtr.Zero) return false;
        string cls = GetWindowClass(hit);

        if (string.Equals(cls, "SysListView32", StringComparison.Ordinal))
        {
            IntPtr parent = GetParent(hit);
            if (parent == IntPtr.Zero || !string.Equals(GetWindowClass(parent), "SHELLDLL_DefView", StringComparison.Ordinal))
                return false;

            if (SendMessageTimeout(hit, LVM_GETSELECTEDCOUNT, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out IntPtr selectedCount) == IntPtr.Zero)
                return false;
            return selectedCount == IntPtr.Zero;
        }

        if (string.Equals(cls, "SHELLDLL_DefView", StringComparison.Ordinal) ||
            string.Equals(cls, "Progman", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(cls, "WorkerW", StringComparison.Ordinal))
        {
            return FindWindowEx(hit, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;
        }

        return false;
    }

    private static string GetWindowClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_hotkeyRegistered && _hwnd != IntPtr.Zero)
            {
                UnregisterHotKey(_hwnd, HotkeyIdPeek);
                _hotkeyRegistered = false;
            }

            if (_rawInputRegistered)
            {
                var devices = new RAWINPUTDEVICE[]
                {
                    new()
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_MOUSE,
                        dwFlags = RIDEV_REMOVE,
                        hwndTarget = IntPtr.Zero
                    }
                };
                RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
                _rawInputRegistered = false;
            }

            if (_source is not null)
            {
                _source.RemoveHook(WndProc);
                _source.Dispose();
                _source = null;
            }

            if (_rawInputBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_rawInputBuffer);
                _rawInputBuffer = IntPtr.Zero;
            }
        }
        catch { }

        _hwnd = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTMOUSE
    {
        public ushort usFlags;
        public ushort usAlignmentPadding;
        public ushort usButtonFlags;
        public ushort usButtonData;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
