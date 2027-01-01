using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using KinBar.Core.Interop;

namespace KinBar.Core.Services;

public enum TrayMouseAction
{
    LeftClick,
    DoubleClick,
    RightClick
}

public sealed record HostedTrayIcon(
    string Key,
    IntPtr OwnerHwnd,
    uint OwnerPid,
    uint IconId,
    uint CallbackMessage,
    uint Version,
    Guid GuidItem,
    string Tooltip,
    string? ExecutablePath,
    BitmapSource? Icon,
    bool IsHidden);

internal readonly record struct ParsedShellTrayData(
    uint Signature,
    uint Message,
    IntPtr OwnerHwnd,
    uint IconId,
    uint Flags,
    uint CallbackMessage,
    IntPtr HIcon,
    string Tooltip,
    uint State,
    uint StateMask,
    uint Version,
    Guid GuidItem);

/// <summary>
/// KinBar-owned Win32 system tray host. Registers a hidden topmost Shell_TrayWnd window
/// to intercept Shell_NotifyIcon WM_COPYDATA packets (NIM_ADD / NIM_MODIFY / NIM_DELETE / NIM_SETVERSION),
/// snapshots live icons/tooltips directly inside the handler, forwards every packet transparently
/// to Explorer's real Shell_TrayWnd, and dispatches authentic left/double/right-click callbacks
/// back to the owning app window.
/// </summary>
public sealed class TrayHostService : IDisposable
{
    private const uint ShellTraySignature = 0x34753423;
    private const int ShTrayDataId = 1;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetFocus = 0x00000003;
    private const uint NimSetVersion = 0x00000004;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifState = 0x00000008;
    private const uint NifGuid = 0x00000020;

    private const uint NisHidden = 0x00000001;

    private const int WmCopyData = 0x004A;
    private const int WmQuit = 0x0012;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const int NinSelect = 0x0400;

    private const uint WsPopup = 0x80000000;
    private const uint WsChild = 0x40000000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExTopmost = 0x00000008;
    private const uint WsExNoActivate = 0x08000000;
    private const uint MsgFltAllow = 1;
    private const int SmtoAbortIfHung = 0x0002;
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    private static long _lastSelfBroadcastTick;
    public static bool IsRecentSelfBroadcast =>
        Volatile.Read(ref _lastSelfBroadcastTick) != 0 &&
        Environment.TickCount64 - Volatile.Read(ref _lastSelfBroadcastTick) < 650;

    private readonly IconCacheService _iconCache;
    private readonly ConcurrentDictionary<string, HostedTrayIcon> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly WndProcDelegate _wndProc; // pinned delegate
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly uint _taskbarCreatedMsg;

    private Thread? _pumpThread;
    private uint _pumpThreadId;
    private IntPtr _hostHwnd;
    private IntPtr _notifyHwnd;
    private IntPtr _explorerTrayHwnd;
    private ushort _classAtom;
    private bool _classRegisteredByUs;
    private bool _disposed;

    internal bool IncludeSelfForTesting { get; set; }

    public IntPtr HostHwnd => _hostHwnd;
    public bool IsRunning => _hostHwnd != IntPtr.Zero && !_disposed;
    public event Action? IconsChanged;

    public TrayHostService(IconCacheService iconCache)
    {
        _iconCache = iconCache;
        _wndProc = HostWndProc;
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
    }

    public void Start(bool broadcastOnStart = true)
    {
        if (_disposed || _pumpThread is not null) return;

        _pumpThread = new Thread(RunMessagePump)
        {
            IsBackground = true,
            Name = "KinBar.TrayHost"
        };
        _pumpThread.SetApartmentState(ApartmentState.STA);
        _pumpThread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));

        if (broadcastOnStart && _hostHwnd != IntPtr.Zero)
        {
            _ = Task.Delay(380).ContinueWith(_ =>
            {
                if (!_disposed) BroadcastTaskbarCreated();
            });
        }
    }

    public void BroadcastTaskbarCreated()
    {
        if (_disposed || _hostHwnd == IntPtr.Zero || _taskbarCreatedMsg == 0) return;

        Volatile.Write(ref _lastSelfBroadcastTick, Environment.TickCount64);
        NativeMethods.SetWindowPos(
            _hostHwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

        SendNotifyMessage(HwndBroadcast, _taskbarCreatedMsg, IntPtr.Zero, IntPtr.Zero);
    }

    public IReadOnlyList<HostedTrayIcon> GetActiveIcons()
    {
        var staleKeys = new List<string>();
        var visible = new List<HostedTrayIcon>();

        foreach (var kv in _icons)
        {
            if (kv.Value.OwnerHwnd == IntPtr.Zero || !NativeMethods.IsWindow(kv.Value.OwnerHwnd))
            {
                staleKeys.Add(kv.Key);
                continue;
            }
            if (!kv.Value.IsHidden)
                visible.Add(kv.Value);
        }

        if (staleKeys.Count > 0)
        {
            foreach (string key in staleKeys)
                _icons.TryRemove(key, out _);
        }

        return visible;
    }

    public static bool SendIconClick(HostedTrayIcon icon, TrayMouseAction action, Point? cursorScreenPx = null)
    {
        if (icon.OwnerHwnd == IntPtr.Zero || !NativeMethods.IsWindow(icon.OwnerHwnd))
            return false;

        if (icon.CallbackMessage == 0)
            return false;

        NativeMethods.POINT pt;
        if (cursorScreenPx.HasValue)
        {
            pt = new NativeMethods.POINT
            {
                X = (int)Math.Round(cursorScreenPx.Value.X),
                Y = (int)Math.Round(cursorScreenPx.Value.Y)
            };
        }
        else if (!NativeMethods.GetCursorPos(out pt))
        {
            pt = default;
        }

        if (icon.OwnerPid != 0)
            AllowSetForegroundWindow(icon.OwnerPid);
        NativeMethods.SetForegroundWindow(icon.OwnerHwnd);

        bool v4 = icon.Version >= 4;
        bool posted = false;
        if (v4)
        {
            IntPtr wParam = MakeLParam(pt.X, pt.Y);
            switch (action)
            {
                case TrayMouseAction.LeftClick:
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmLButtonDown, (int)icon.IconId));
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmLButtonUp, (int)icon.IconId));
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(NinSelect, (int)icon.IconId));
                    if (posted) ScheduleLeftClickFallback(icon, wParam, v4: true);
                    break;
                case TrayMouseAction.DoubleClick:
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmLButtonDblClk, (int)icon.IconId));
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmLButtonUp, (int)icon.IconId));
                    break;
                case TrayMouseAction.RightClick:
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmRButtonDown, (int)icon.IconId));
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmRButtonUp, (int)icon.IconId));
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmContextMenu, (int)icon.IconId));
                    break;
            }
        }
        else
        {
            IntPtr wParam = unchecked((IntPtr)(int)icon.IconId);
            switch (action)
            {
                case TrayMouseAction.LeftClick:
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, new IntPtr(WmLButtonDown));
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, new IntPtr(WmLButtonUp));
                    if (posted) ScheduleLeftClickFallback(icon, wParam, v4: false);
                    break;
                case TrayMouseAction.DoubleClick:
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, new IntPtr(WmLButtonDblClk));
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, new IntPtr(WmLButtonUp));
                    break;
                case TrayMouseAction.RightClick:
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, new IntPtr(WmRButtonDown));
                    posted |= PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, new IntPtr(WmRButtonUp));
                    break;
            }
        }

        return posted;
    }

    private static void ScheduleLeftClickFallback(HostedTrayIcon icon, IntPtr wParam, bool v4)
    {
        if (icon.OwnerPid == 0) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(160).ConfigureAwait(false);
            if (IsForegroundProcess(icon.OwnerPid)) return;

            if (NativeMethods.IsWindow(icon.OwnerHwnd))
            {
                if (v4)
                {
                    PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmLButtonDblClk, (int)icon.IconId));
                    PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, MakeLParam(WmLButtonUp, (int)icon.IconId));
                }
                else
                {
                    PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, new IntPtr(WmLButtonDblClk));
                    PostMessage(icon.OwnerHwnd, icon.CallbackMessage, wParam, new IntPtr(WmLButtonUp));
                }
            }
        });
    }

    private static bool IsForegroundProcess(uint expectedPid)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        NativeMethods.GetWindowThreadProcessId(fg, out uint fgPid);
        return fgPid == expectedPid;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>
    /// Parses a SHELLTRAYDATA buffer containing a 32-bit wire-format NOTIFYICONDATA32 payload
    /// sent by shell32.dll via WM_COPYDATA (dwData = 1).
    /// </summary>
    internal static bool TryParseShellTrayData(ReadOnlySpan<byte> data, out ParsedShellTrayData parsed)
    {
        parsed = default;
        if (data.Length < 0x20) return false;

        uint signature = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0x00, 4));
        if (signature != ShellTraySignature) return false;

        uint dwMessage = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0x04, 4));
        ReadOnlySpan<byte> nid = data[0x08..];
        if (nid.Length < 0x18) return false;

        uint cbSize = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x00, 4));
        uint hWnd32 = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x04, 4));
        uint uId = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x08, 4));
        uint uFlags = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x0C, 4));
        uint uCallbackMessage = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x10, 4));
        uint hIcon32 = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x14, 4));

        string tip = string.Empty;
        if (nid.Length >= 0x18 + 2)
        {
            int tipMaxBytes = Math.Min(256, nid.Length - 0x18);
            if (cbSize > 0 && cbSize < 0x118)
                tipMaxBytes = Math.Min(tipMaxBytes, Math.Max(0, (int)cbSize - 0x18));

            ReadOnlySpan<byte> tipBytes = nid.Slice(0x18, tipMaxBytes);
            int evenLen = tipBytes.Length & ~1;
            if (evenLen >= 2)
            {
                string raw = Encoding.Unicode.GetString(tipBytes[..evenLen]);
                int nul = raw.IndexOf('\0');
                tip = (nul >= 0 ? raw[..nul] : raw).Trim();
            }
        }

        uint dwState = 0;
        uint dwStateMask = 0;
        if (nid.Length >= 0x120)
        {
            dwState = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x118, 4));
            dwStateMask = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x11C, 4));
        }

        uint version = 0;
        if (nid.Length >= 0x324)
        {
            version = BinaryPrimitives.ReadUInt32LittleEndian(nid.Slice(0x320, 4));
        }

        Guid guid = Guid.Empty;
        if (nid.Length >= 0x3B8)
        {
            guid = new Guid(nid.Slice(0x3A8, 16));
        }

        parsed = new ParsedShellTrayData(
            Signature: signature,
            Message: dwMessage,
            OwnerHwnd: new IntPtr(unchecked((int)hWnd32)),
            IconId: uId,
            Flags: uFlags,
            CallbackMessage: uCallbackMessage,
            HIcon: new IntPtr(unchecked((int)hIcon32)),
            Tooltip: tip,
            State: dwState,
            StateMask: dwStateMask,
            Version: version,
            GuidItem: guid);
        return true;
    }

    private void RunMessagePump()
    {
        _pumpThreadId = GetCurrentThreadId();
        IntPtr hInstance = GetModuleHandle(null);
        _explorerTrayHwnd = FindRealExplorerTray();

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = _wndProc,
            hInstance = hInstance,
            lpszClassName = "Shell_TrayWnd"
        };

        _classAtom = RegisterClassEx(ref wc);
        _classRegisteredByUs = _classAtom != 0;

        _hostHwnd = CreateWindowEx(
            WsExToolWindow | WsExTopmost | WsExNoActivate,
            "Shell_TrayWnd",
            "KinBarTrayHost",
            WsPopup,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_hostHwnd != IntPtr.Zero)
        {
            ChangeWindowMessageFilterEx(_hostHwnd, WmCopyData, MsgFltAllow, IntPtr.Zero);

            _notifyHwnd = CreateWindowEx(
                0,
                "Static",
                "TrayNotifyWnd",
                WsChild,
                0, 0, 0, 0,
                _hostHwnd,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            // Re-assert topmost so shell32 FindWindow("Shell_TrayWnd", null) prefers our proxy.
            NativeMethods.SetWindowPos(
                _hostHwnd,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        try { _ready.Set(); } catch (ObjectDisposedException) { }

        if (_hostHwnd == IntPtr.Zero) return;

        while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }

        if (_notifyHwnd != IntPtr.Zero)
        {
            DestroyWindow(_notifyHwnd);
            _notifyHwnd = IntPtr.Zero;
        }
        if (_hostHwnd != IntPtr.Zero)
        {
            DestroyWindow(_hostHwnd);
            _hostHwnd = IntPtr.Zero;
        }
        if (_classRegisteredByUs)
        {
            UnregisterClass("Shell_TrayWnd", hInstance);
            _classRegisteredByUs = false;
        }
    }

    private IntPtr HostWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == 0x0010 /* WM_CLOSE */)
        {
            DestroyWindow(hwnd);
            return IntPtr.Zero;
        }
        if (msg == 0x0002 /* WM_DESTROY */)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        if (msg == WmCopyData && lParam != IntPtr.Zero)
        {
            try
            {
                var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);

                // Always forward transparently to Explorer's real Shell_TrayWnd first and preserve its return value.
                IntPtr fwdResult = IntPtr.Zero;
                bool forwarded = false;
                IntPtr realTray = ResolveRealExplorerTray();
                if (realTray != IntPtr.Zero && realTray != hwnd)
                {
                    forwarded = SendMessageTimeoutCopyData(realTray, WmCopyData, wParam, lParam, SmtoAbortIfHung, 200, out fwdResult) != IntPtr.Zero;
                }

                if (cds.dwData.ToInt64() == ShTrayDataId && cds.lpData != IntPtr.Zero && cds.cbData > 0)
                {
                    int len = Math.Min(cds.cbData, 4096);
                    byte[] buffer = new byte[len];
                    Marshal.Copy(cds.lpData, buffer, 0, len);
                    if (TryParseShellTrayData(buffer, out var parsed))
                    {
                        ProcessTrayMessage(parsed);
                    }
                    return new IntPtr(1);
                }

                if (forwarded)
                    return fwdResult;
            }
            catch
            {
                return new IntPtr(1);
            }
        }

        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ProcessTrayMessage(ParsedShellTrayData parsed)
    {
        if (parsed.OwnerHwnd == IntPtr.Zero && parsed.GuidItem == Guid.Empty)
            return;

        if (parsed.Message == NimSetFocus) return;

        uint ownerPid = 0;
        if (parsed.OwnerHwnd != IntPtr.Zero)
            NativeMethods.GetWindowThreadProcessId(parsed.OwnerHwnd, out ownerPid);

        if (!IncludeSelfForTesting && ownerPid != 0 && ownerPid == _ownPid)
            return;

        string key = (parsed.Flags & NifGuid) != 0 && parsed.GuidItem != Guid.Empty
            ? $"guid:{parsed.GuidItem:N}"
            : $"hwnd:{parsed.OwnerHwnd.ToInt64():X}:{parsed.IconId}";

        bool changed = false;

        switch (parsed.Message)
        {
            case NimDelete:
                changed = _icons.TryRemove(key, out _);
                break;

            case NimSetVersion:
                if (_icons.TryGetValue(key, out var verExisting))
                {
                    _icons[key] = verExisting with { Version = parsed.Version };
                    changed = true;
                }
                break;

            case NimAdd:
            case NimModify:
                _icons.TryGetValue(key, out var existing);

                string? exePath = existing?.ExecutablePath;
                if (string.IsNullOrWhiteSpace(exePath) && ownerPid != 0)
                    exePath = NativeMethods.GetProcessExecutablePath(ownerPid);

                BitmapSource? icon = existing?.Icon;
                if ((parsed.Flags & NifIcon) != 0 && parsed.HIcon != IntPtr.Zero)
                {
                    icon = CreateFrozenBitmapFromHIcon(parsed.HIcon) ?? icon;
                }
                if (icon is null && !string.IsNullOrWhiteSpace(exePath))
                {
                    icon = _iconCache.GetIcon(parsed.OwnerHwnd, exePath);
                }

                string tooltip = (parsed.Flags & NifTip) != 0
                    ? parsed.Tooltip
                    : (existing?.Tooltip ?? string.Empty);

                if (string.IsNullOrWhiteSpace(tooltip) && !string.IsNullOrWhiteSpace(exePath))
                    tooltip = Path.GetFileNameWithoutExtension(exePath);

                uint callbackMsg = (parsed.Flags & NifMessage) != 0 && parsed.CallbackMessage != 0
                    ? parsed.CallbackMessage
                    : (existing?.CallbackMessage ?? 0);

                bool isHidden = existing?.IsHidden ?? false;
                if ((parsed.Flags & NifState) != 0 && (parsed.StateMask & NisHidden) != 0)
                    isHidden = (parsed.State & NisHidden) != 0;

                uint version = parsed.Version != 0 ? parsed.Version : (existing?.Version ?? 0);

                var updated = new HostedTrayIcon(
                    Key: key,
                    OwnerHwnd: parsed.OwnerHwnd != IntPtr.Zero ? parsed.OwnerHwnd : (existing?.OwnerHwnd ?? IntPtr.Zero),
                    OwnerPid: ownerPid != 0 ? ownerPid : (existing?.OwnerPid ?? 0),
                    IconId: parsed.IconId,
                    CallbackMessage: callbackMsg,
                    Version: version,
                    GuidItem: parsed.GuidItem != Guid.Empty ? parsed.GuidItem : (existing?.GuidItem ?? Guid.Empty),
                    Tooltip: tooltip,
                    ExecutablePath: exePath,
                    Icon: icon,
                    IsHidden: isHidden);

                _icons[key] = updated;
                changed = true;
                break;
        }

        if (changed)
            IconsChanged?.Invoke();
    }

    private static BitmapSource? CreateFrozenBitmapFromHIcon(IntPtr hIcon)
    {
        try
        {
            // Never destroy hIcon; it belongs to the calling process.
            BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
            src.Freeze();
            return src;
        }
        catch
        {
            return null;
        }
    }

    private IntPtr ResolveRealExplorerTray()
    {
        if (_explorerTrayHwnd != IntPtr.Zero &&
            _explorerTrayHwnd != _hostHwnd &&
            NativeMethods.IsWindow(_explorerTrayHwnd))
        {
            return _explorerTrayHwnd;
        }

        _explorerTrayHwnd = FindRealExplorerTray();
        return _explorerTrayHwnd;
    }

    private IntPtr FindRealExplorerTray()
    {
        IntPtr found = IntPtr.Zero;
        IntPtr desktop = GetShellWindow();
        if (desktop == IntPtr.Zero) return IntPtr.Zero;

        NativeMethods.GetWindowThreadProcessId(desktop, out uint shellPid);
        if (shellPid == 0) return IntPtr.Zero;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == _hostHwnd) return true;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == shellPid && NativeMethods.GetWindowClassName(hwnd) == "Shell_TrayWnd")
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return found;
    }

    private static IntPtr MakeLParam(int lo, int hi) =>
        new((hi << 16) | (lo & 0xFFFF));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_pumpThreadId != 0)
            PostThreadMessage(_pumpThreadId, WmQuit, IntPtr.Zero, IntPtr.Zero);

        if (_hostHwnd != IntPtr.Zero)
            PostMessage(_hostHwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        if (_pumpThread?.Join(1200) == true || _pumpThread is null)
            _ready.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public NativeMethods.POINT pt;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x, int y, int width, int height,
        IntPtr hwndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeoutCopyData(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr changeFilterStruct);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
