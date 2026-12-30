using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using KinBar.Core.Interop;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

/// <summary>
/// Lightweight system telemetry (CPU via GetSystemTimes, RAM via GlobalMemoryStatusEx, Net Rx/Tx delta).
/// Automatically pauses when hidden in fullscreen/game mode to stay at ~0% idle overhead.
/// </summary>
public sealed class SystemStatusService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private long _prevBytesReceived;
    private long _prevBytesSent;
    private DateTime _prevSampleTime = DateTime.UtcNow;
    private bool _hasBaseline;
    private bool _isPaused;
    private bool _disposed;

    public SystemTelemetrySnapshot? LatestSnapshot { get; private set; }
    public event EventHandler<SystemTelemetrySnapshot>? TelemetryUpdated;

    public SystemStatusService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) => Sample();
    }

    public void Start()
    {
        Sample();
        if (!_isPaused)
        {
            _timer.Start();
        }
    }

    public TimeSpan SampleInterval => _timer.Interval;

    public void SetInterval(TimeSpan interval)
    {
        double secs = Math.Clamp(interval.TotalSeconds, 1.0, 10.0);
        var clamped = TimeSpan.FromSeconds(secs);
        if (_timer.Interval != clamped)
            _timer.Interval = clamped;
    }

    public void SetPaused(bool paused)
    {
        _isPaused = paused;
        if (paused)
        {
            _timer.Stop();
        }
        else if (!_disposed)
        {
            Sample();
            _timer.Start();
        }
    }

    private readonly PerformanceSampler _sampler = new();
    private readonly Queue<SystemTelemetrySnapshot> _history = new();
    public IReadOnlyCollection<SystemTelemetrySnapshot> History => _history;
    private bool _sampling;

    private async void Sample()
    {
        if (_disposed || _sampling || _isPaused) return;
        _sampling = true;
        PerformanceReading performance;
        IReadOnlyList<DriveHealthItem> drives;
        try { (performance, drives) = await Task.Run(() => (_sampler.Sample(), HardwareDetailsService.SampleDrives())); }
        finally
        {
            _sampling = false;
            if (_disposed) _sampler.Dispose();
        }
        if (_disposed || _isPaused)
        {
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        double elapsedSec = Math.Max(0.25, (nowUtc - _prevSampleTime).TotalSeconds);

        double cpuPercent = SampleCpuPercent();
        (double memPercent, double usedGb, double totalGb) = SampleMemory();
        (double rxKBps, double txKBps, bool netConnected) = SampleNetwork(elapsedSec);

        _prevSampleTime = nowUtc;
        _hasBaseline = true;

        var snapshot = new SystemTelemetrySnapshot
        {
            Timestamp = DateTime.Now,
            Performance = performance,
            Drives = drives,
            CpuPercent = cpuPercent,
            MemoryPercent = memPercent,
            MemoryUsedGb = usedGb,
            MemoryTotalGb = totalGb,
            NetDownloadKBps = rxKBps,
            NetUploadKBps = txKBps,
            IsNetworkConnected = netConnected
        };

        if (_history.Count == 30) _history.Dequeue();
        _history.Enqueue(snapshot);
        LatestSnapshot = snapshot;
        TelemetryUpdated?.Invoke(this, snapshot);
    }

    private double SampleCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return 0;
        }

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasBaseline)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            return 0;
        }

        ulong idleDelta = idle >= _prevIdle ? idle - _prevIdle : 0;
        ulong kernelDelta = kernel >= _prevKernel ? kernel - _prevKernel : 0;
        ulong userDelta = user >= _prevUser ? user - _prevUser : 0;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        ulong total = kernelDelta + userDelta;
        if (total == 0)
        {
            return 0;
        }

        double busy = total >= idleDelta ? total - idleDelta : 0;
        return Math.Clamp((busy / total) * 100.0, 0.0, 100.0);
    }

    private static (double Percent, double UsedGb, double TotalGb) SampleMemory()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };

        if (!NativeMethods.GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            return (0, 0, 0);
        }

        double totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        double availGb = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
        double usedGb = Math.Max(0, totalGb - availGb);
        return (mem.dwMemoryLoad, usedGb, totalGb);
    }

    private (double RxKBps, double TxKBps, bool Connected) SampleNetwork(double elapsedSec)
    {
        long totalRx = 0;
        long totalTx = 0;
        bool connected = false;

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                connected = true;
                var stats = nic.GetIPStatistics();
                totalRx += stats.BytesReceived;
                totalTx += stats.BytesSent;
            }
        }
        catch
        {
            // Ignore transient adapter errors.
        }

        if (!_hasBaseline)
        {
            _prevBytesReceived = totalRx;
            _prevBytesSent = totalTx;
            return (0, 0, connected);
        }

        double rxDelta = totalRx >= _prevBytesReceived ? totalRx - _prevBytesReceived : 0;
        double txDelta = totalTx >= _prevBytesSent ? totalTx - _prevBytesSent : 0;

        _prevBytesReceived = totalRx;
        _prevBytesSent = totalTx;

        return (rxDelta / 1024.0 / elapsedSec, txDelta / 1024.0 / elapsedSec, connected);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_sampling) _sampler.Dispose();
        _timer.Stop();
    }
}
