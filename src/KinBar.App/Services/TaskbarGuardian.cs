using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using KinBar.Core.Interop;

namespace KinBar.App.Services;

// Only the helper hides shell windows. The UI can independently undo its changes
// if the helper exits unexpectedly. No Explorer settings are written.
internal sealed class TaskbarGuardian : IDisposable
{
    private readonly string _key = "KinBar." + Guid.NewGuid().ToString("N");
    private readonly EventWaitHandle _stop;
    private readonly EventWaitHandle _pulse;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Process? _worker;
    private bool _disposed;

    public bool HasStopped { get; private set; }
    public event Action? Stopped;

    public TaskbarGuardian()
    {
        _stop = new(false, EventResetMode.ManualReset, _key + ".stop");
        _pulse = new(false, EventResetMode.AutoReset, _key + ".pulse");
        _timer.Tick += Check;
    }

    public void Start()
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, _key + ".ready");
        string path = Environment.ProcessPath ?? throw new InvalidOperationException("Missing KinBar executable.");
        if (!Path.GetFileName(path).Equals("KinBar.App.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Start KinBar.App.exe directly to use Replacement Mode.");
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("--guardian");
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add(_key);
        _worker = Process.Start(info) ?? throw new InvalidOperationException("Guardian could not start.");
        for (int i = 0; i < 100 && !_worker.HasExited; i++)
        {
            if (!ready.WaitOne(100)) continue;
            _timer.Start();
            return;
        }
        string reason = _worker.HasExited
            ? _worker.ExitCode switch
            {
                2 => "executable path check failed.",
                3 => "the Windows taskbar was unavailable or already guarded.",
                4 => "the recovery shortcut (Ctrl+Alt+Shift+K / Ctrl+Alt+Shift+R) is already in use.",
                _ => $"helper exited unexpectedly (code {_worker.ExitCode})."
            }
            : "helper did not respond in time.";
        throw new InvalidOperationException($"Could not enable Replacement Mode: {reason}");
    }

    private void Check(object? sender, EventArgs args)
    {
        if (_worker?.HasExited == true)
        {
            _timer.Stop();
            HasStopped = true;
            Stopped?.Invoke();
        }
        else _pulse.Set();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _stop.Set();
        if (_worker is not null)
        {
            if (!_worker.WaitForExit(1500))
            {
                try { _worker.Kill(entireProcessTree: true); } catch { }
            }
        }
        Restore(_key);
        _worker?.Dispose();
        _stop.Dispose();
        _pulse.Dispose();
    }

    private const int HotKey = 0x4B;
    private const string GuardMutex = @"Local\CoreKin.KinBar.TaskbarGuard";
    private const string RecoveryMarker = "CoreKin.KinBar.HiddenTaskbar";

    // If both processes were terminated together, repair only previously marked
    // Explorer windows. Never compete with a live helper during a fast restart.
    public static void RecoverInterruptedSession()
    {
        using var exclusive = new Mutex(true, GuardMutex, out bool acquired);
        if (!acquired) return;
        try { Restore(RecoveryMarker); }
        finally { exclusive.ReleaseMutex(); }
    }
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint hwnd, string key, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint hwnd, string key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint hwnd, string key);

    private static List<nint> Taskbars()
    {
        var result = new List<nint>();
        nint desktop = GetShellWindow();
        if (desktop == 0) return result;
        NativeMethods.GetWindowThreadProcessId(desktop, out uint shell);
        if (shell == 0) return result;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == shell && NativeMethods.GetWindowClassName(hwnd) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                result.Add(hwnd);
            return true;
        }, 0);
        return result;
    }

    private static void HideVisible(string key)
    {
        foreach (var hwnd in Taskbars())
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) continue;
            // Window properties die with the HWND, so recycled handles cannot inherit ownership.
            if (!SetProp(hwnd, key, 1) || !SetProp(hwnd, RecoveryMarker, 1))
                throw new InvalidOperationException("Could not temporarily hide the Windows taskbar.");
            if (!ShowWindowAsync(hwnd, 0) && NativeMethods.IsWindowVisible(hwnd))
                throw new InvalidOperationException("Could not temporarily hide the Windows taskbar.");
        }
    }

    private static void Restore(string key)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            bool pending = false;
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (GetProp(hwnd, key) != 1 ||
                    NativeMethods.GetWindowClassName(hwnd) is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return true;
                if (attempt > 0 && NativeMethods.IsWindowVisible(hwnd))
                {
                    RemoveProp(hwnd, key);
                    RemoveProp(hwnd, RecoveryMarker);
                }
                else
                {
                    ShowWindowAsync(hwnd, 4); // SW_SHOWNOACTIVATE
                    pending = true;
                }
                return true;
            }, 0);
            if (!pending) break;
            Thread.Sleep(50);
        }
    }

    public static int Run(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[1], out int pid) ||
            !args[2].StartsWith("KinBar.", StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[2][7..], "N", out _)) return 2;
        string key = args[2];
        try
        {
            using Process owner = Process.GetProcessById(pid);
            if (owner.HasExited || !string.Equals(owner.MainModule?.FileName, Environment.ProcessPath,
                StringComparison.OrdinalIgnoreCase)) return 2;
            using var stop = EventWaitHandle.OpenExisting(key + ".stop");
            using var pulse = EventWaitHandle.OpenExisting(key + ".pulse");
            using var ready = EventWaitHandle.OpenExisting(key + ".ready");
            using var exclusive = new Mutex(true, GuardMutex, out bool acquired);
            if (!acquired || stop.WaitOne(0)) return 3;
            try
            {
            // At early Windows logon, Explorer may still be creating Shell_TrayWnd.
            var shellWait = Stopwatch.StartNew();
            while (Taskbars().Count == 0 && shellWait.ElapsedMilliseconds < 4000)
            {
                if (owner.HasExited || stop.WaitOne(0)) return 3;
                Thread.Sleep(50);
            }
            if (Taskbars().Count == 0) return 3;
            using var window = new HwndSource(new HwndSourceParameters("KinBar recovery")
            {
                ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0
            });
            int claimedKey = HotKey;
            if (!RegisterHotKey(window.Handle, HotKey, 0x4007, HotKey))
            {
                claimedKey = 0x52; // Fallback: Ctrl+Alt+Shift+R
                if (!RegisterHotKey(window.Handle, claimedKey, 0x4007, (uint)claimedKey)) return 4;
            }
            var frame = new DispatcherFrame();
            window.AddHook((nint hwnd, int msg, nint w, nint l, ref bool handled) =>
            {
                if (msg == 0x0312 && w == claimedKey) frame.Continue = false;
                return 0;
            });
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            var lastPulse = Stopwatch.StartNew();
            timer.Tick += (_, _) =>
            {
                if (pulse.WaitOne(0)) lastPulse.Restart();
                if (owner.HasExited || stop.WaitOne(0) || lastPulse.Elapsed.TotalSeconds > 15)
                {
                    frame.Continue = false;
                    return;
                }
                HideVisible(key);
            };
            try
            {
                HideVisible(key);
                ready.Set();
                timer.Start();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                timer.Stop();
                Restore(key);
                UnregisterHotKey(window.Handle, claimedKey);
            }
            return 0;
            }
            finally
            {
                try { exclusive.ReleaseMutex(); } catch { }
            }
        }
        catch (Exception) { return 5; }
    }
}
