using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace KinPulse.App.Services;

public readonly record struct PulseSample(
    double CpuPercent,
    double? CpuTempC,
    double? GpuPercent,
    double? GpuTempC,
    double RamPercent,
    double RamUsedGb,
    double RamTotalGb,
    DateTime LocalNow);

/// <summary>
/// Strictly user-mode, anti-cheat-safe, AV-friendly telemetry service (zero DLL injection, zero kernel drivers):
/// - CPU %: GetSystemTimes delta
/// - RAM %: GlobalMemoryStatusEx
/// - GPU %: PDH "\GPU Engine(*)\Utilization Percentage"
/// - CPU/System Temp °C: PDH "\Thermal Zone Information(*)\Temperature" (Kelvin -> °C)
/// - GPU Temp °C: Dynamic user-mode nvml.dll (if NVIDIA driver present)
/// </summary>
public sealed class PulseTelemetryService : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;

    private readonly DispatcherTimer _timer;
    private readonly object _pdhLock = new();
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    private nint _pdhQuery;
    private nint _gpuCounter;
    private nint _thermalCounter;
    private nint _thermalHighPrecCounter;
    private bool _pdhInitAttempted;

    private bool _nvmlInitAttempted;
    private bool _nvmlReady;
    private nint _nvmlLib;
    private nint _nvmlDevice;
    private NvmlGetTempDelegate? _nvmlGetTemp;
    private NvmlShutdownDelegate? _nvmlShutdown;

    private long _nextTempTick;
    private long _nextSensorPipeTick;
    private int _sensorPipeMisses;
    private double? _cachedCpuTemp;
    private double? _cachedGpuTemp;

    private bool _isPaused;
    private bool _sampling;
    private bool _disposed;

    public PulseSample? Latest { get; private set; }
    public event EventHandler<PulseSample>? SampleUpdated;

    public PulseTelemetryService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _timer.Tick += (_, _) => SampleOnce();
    }

    public void Start()
    {
        SampleOnce();
        if (!_isPaused && !_disposed)
            _timer.Start();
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
            SampleOnce();
            _timer.Start();
        }
    }

    private async void SampleOnce()
    {
        if (_disposed || _sampling || _isPaused) return;
        _sampling = true;
        PulseSample sample;
        try
        {
            sample = await Task.Run(CollectSample);
        }
        catch
        {
            _sampling = false;
            return;
        }
        _sampling = false;
        if (_disposed || _isPaused) return;
        Latest = sample;
        SampleUpdated?.Invoke(this, sample);
    }

    private PulseSample CollectSample()
    {
        double cpu = SampleCpuPercent();
        var (ramPct, usedGb, totalGb) = SampleMemory();
        double? gpu = null;
        double? cpuTemp = null;
        double? gpuTemp = null;

        lock (_pdhLock)
        {
            if (!_disposed)
            {
                EnsurePdhInitializedLocked();
                if (_pdhQuery != nint.Zero)
                {
                    _ = PdhCollectQueryData(_pdhQuery);
                    gpu = ReadGpuPercentLocked();
                }

                long now = Environment.TickCount64;
                if (now >= _nextTempTick)
                {
                    _nextTempTick = now + 3000;
                    _cachedCpuTemp = ReadCpuTempCelsiusLocked();
                    _cachedGpuTemp = ReadGpuTempCelsiusLocked();
                }
                cpuTemp = _cachedCpuTemp;
                gpuTemp = _cachedGpuTemp;
            }
        }

        return new PulseSample(cpu, cpuTemp, gpu, gpuTemp, ramPct, usedGb, totalGb, DateTime.Now);
    }

    private double SampleCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        ulong i = idle.ToUInt64();
        ulong k = kernel.ToUInt64();
        ulong u = user.ToUInt64();

        if (!_hasCpuBaseline)
        {
            _prevIdle = i;
            _prevKernel = k;
            _prevUser = u;
            _hasCpuBaseline = true;
            return 0;
        }

        ulong dIdle = i - _prevIdle;
        ulong dKernel = k - _prevKernel;
        ulong dUser = u - _prevUser;
        _prevIdle = i;
        _prevKernel = k;
        _prevUser = u;

        ulong total = dKernel + dUser;
        if (total == 0) return 0;
        double busy = (double)(total > dIdle ? total - dIdle : 0) / total * 100.0;
        return Math.Clamp(busy, 0, 100);
    }

    private static (double Percent, double UsedGb, double TotalGb) SampleMemory()
    {
        var ms = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref ms) || ms.ullTotalPhys == 0)
            return (0, 0, 0);
        const double gb = 1024d * 1024d * 1024d;
        double total = ms.ullTotalPhys / gb;
        double used = (ms.ullTotalPhys - ms.ullAvailPhys) / gb;
        double pct = Math.Clamp(used / total * 100.0, 0, 100);
        return (pct, used, total);
    }

    private void EnsurePdhInitializedLocked()
    {
        if (_pdhInitAttempted) return;
        _pdhInitAttempted = true;
        try
        {
            if (PdhOpenQueryW(null, nint.Zero, out _pdhQuery) != 0)
            {
                _pdhQuery = nint.Zero;
                return;
            }
            if (PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*)\Utilization Percentage", nint.Zero, out _gpuCounter) != 0)
                _gpuCounter = nint.Zero;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(*)\High Precision Temperature", nint.Zero, out _thermalHighPrecCounter) != 0)
                _thermalHighPrecCounter = nint.Zero;
            if (PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(*)\Temperature", nint.Zero, out _thermalCounter) != 0)
                _thermalCounter = nint.Zero;
            _ = PdhCollectQueryData(_pdhQuery);
        }
        catch
        {
            _pdhQuery = nint.Zero;
            _gpuCounter = nint.Zero;
            _thermalCounter = nint.Zero;
            _thermalHighPrecCounter = nint.Zero;
        }
    }

    private double? ReadGpuPercentLocked()
    {
        if (_gpuCounter == nint.Zero) return null;
        try
        {
            uint size = 0, count = 0;
            uint status = PdhGetFormattedCounterArray(_gpuCounter, PdhFmtDouble, ref size, out count, nint.Zero);
            if (status != PdhMoreData || size == 0) return null;

            nint buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                status = PdhGetFormattedCounterArray(_gpuCounter, PdhFmtDouble, ref size, out count, buffer);
                if (status == PdhMoreData && size > 0)
                {
                    Marshal.FreeHGlobal(buffer);
                    buffer = Marshal.AllocHGlobal((int)size);
                    status = PdhGetFormattedCounterArray(_gpuCounter, PdhFmtDouble, ref size, out count, buffer);
                }
                if (status != 0)
                    return null;

                int itemSize = Marshal.SizeOf<CounterItem>();
                var byEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(nint.Add(buffer, i * itemSize));
                    if (item.Value.CStatus != 0) continue;
                    double val = item.Value.DoubleValue;
                    if (!double.IsFinite(val) || val <= 0) continue;

                    string name = Marshal.PtrToStringUni(item.Name) ?? string.Empty;
                    int luidIdx = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                    int engIdx = name.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
                    if (luidIdx < 0 || engIdx < 0) continue;

                    int luidEnd = name.IndexOf("_phys_", luidIdx, StringComparison.OrdinalIgnoreCase);
                    string adapterKey = luidEnd > luidIdx ? name[luidIdx..luidEnd] : name[luidIdx..];
                    string engKey = name[engIdx..];
                    string bucket = $"{adapterKey}|{engKey}";
                    byEngine[bucket] = byEngine.TryGetValue(bucket, out double cur) ? cur + val : val;
                }

                if (byEngine.Count == 0) return 0;
                return Math.Clamp(byEngine.Values.Max(), 0, 100);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return null;
        }
    }

    private double? ReadCpuTempCelsiusLocked()
    {
        long now = Environment.TickCount64;
        if (now >= _nextSensorPipeTick)
        {
            if (PawnIoSensorBridge.TryQueryCpuTempC() is double pawnTemp)
            {
                _sensorPipeMisses = 0;
                _nextSensorPipeTick = 0;
                return pawnTemp;
            }
            _sensorPipeMisses = Math.Min(_sensorPipeMisses + 1, 5);
            long backoffMs = _sensorPipeMisses switch
            {
                1 => 3_000,
                2 => 6_000,
                3 => 15_000,
                4 => 30_000,
                _ => 60_000
            };
            _nextSensorPipeTick = now + backoffMs;
        }
        if (ReadThermalZoneCounterLocked(_thermalHighPrecCounter, isTenthsOfKelvin: true) is double hp)
            return hp;
        return ReadThermalZoneCounterLocked(_thermalCounter, isTenthsOfKelvin: false);
    }

    private static double? ReadThermalZoneCounterLocked(nint counter, bool isTenthsOfKelvin)
    {
        if (counter == nint.Zero) return null;
        try
        {
            uint size = 0, count = 0;
            uint status = PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, out count, nint.Zero);
            if (status != PdhMoreData || size == 0) return null;

            nint buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, out count, buffer) != 0)
                    return null;

                int itemSize = Marshal.SizeOf<CounterItem>();
                double minRaw = isTenthsOfKelvin ? 2500 : 250;
                double maxRaw = isTenthsOfKelvin ? 4000 : 400;
                double scale = isTenthsOfKelvin ? 10.0 : 1.0;

                double? maxC = null;
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(nint.Add(buffer, i * itemSize));
                    if (item.Value.CStatus != 0) continue;
                    double raw = item.Value.DoubleValue;
                    if (!double.IsFinite(raw) || raw < minRaw || raw > maxRaw) continue;
                    double c = (raw / scale) - 273.15;
                    if (maxC is null || c > maxC) maxC = c;
                }
                return maxC;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return null;
        }
    }

    private double? ReadGpuTempCelsiusLocked()
    {
        EnsureNvmlInitializedLocked();
        if (!_nvmlReady || _nvmlGetTemp is null || _nvmlDevice == nint.Zero) return null;
        try
        {
            if (_nvmlGetTemp(_nvmlDevice, 0, out uint tempC) == 0 && tempC is > 0 and < 130)
                return tempC;
        }
        catch { }
        return null;
    }

    private void EnsureNvmlInitializedLocked()
    {
        if (_nvmlInitAttempted) return;
        _nvmlInitAttempted = true;
        try
        {
            if (!NativeLibrary.TryLoad("nvml.dll", typeof(PulseTelemetryService).Assembly, DllImportSearchPath.System32, out _nvmlLib))
                return;

            if (!NativeLibrary.TryGetExport(_nvmlLib, "nvmlInit_v2", out nint initPtr) ||
                !NativeLibrary.TryGetExport(_nvmlLib, "nvmlShutdown", out nint shutdownPtr) ||
                !NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetHandleByIndex_v2", out nint handlePtr) ||
                !NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetTemperature", out nint tempPtr))
            {
                FreeNvmlLibraryLocked();
                return;
            }

            var init = Marshal.GetDelegateForFunctionPointer<NvmlInitDelegate>(initPtr);
            if (init() != 0)
            {
                FreeNvmlLibraryLocked();
                return;
            }

            var getHandle = Marshal.GetDelegateForFunctionPointer<NvmlGetHandleByIndexDelegate>(handlePtr);
            if (getHandle(0, out _nvmlDevice) != 0 || _nvmlDevice == nint.Zero)
            {
                Marshal.GetDelegateForFunctionPointer<NvmlShutdownDelegate>(shutdownPtr)();
                FreeNvmlLibraryLocked();
                return;
            }

            _nvmlShutdown = Marshal.GetDelegateForFunctionPointer<NvmlShutdownDelegate>(shutdownPtr);
            _nvmlGetTemp = Marshal.GetDelegateForFunctionPointer<NvmlGetTempDelegate>(tempPtr);
            _nvmlReady = true;
        }
        catch
        {
            _nvmlReady = false;
            FreeNvmlLibraryLocked();
        }
    }

    private void FreeNvmlLibraryLocked()
    {
        if (_nvmlLib != nint.Zero)
        {
            try { NativeLibrary.Free(_nvmlLib); } catch { }
            _nvmlLib = nint.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        lock (_pdhLock)
        {
            if (_pdhQuery != nint.Zero)
            {
                try { _ = PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = nint.Zero;
            }
            if (_nvmlReady && _nvmlShutdown is not null)
            {
                try { _ = _nvmlShutdown(); } catch { }
                _nvmlReady = false;
            }
            if (_nvmlLib != nint.Zero)
            {
                try { NativeLibrary.Free(_nvmlLib); } catch { }
                _nvmlLib = nint.Zero;
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlInitDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlShutdownDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetHandleByIndexDelegate(uint index, out nint device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlGetTempDelegate(nint device, uint sensorType, out uint tempC);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public readonly ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public PdhFmtCounterValue Value;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, nint dwUserData, out nint phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nint dwUserData, out nint phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(nint hQuery);

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, nint buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(nint hQuery);
}
