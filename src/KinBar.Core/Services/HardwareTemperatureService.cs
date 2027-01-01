using System.Runtime.InteropServices;
using KinBar.Core.Interop;

namespace KinBar.Core.Services;

/// <summary>
/// Strictly AV-friendly, user-mode hardware temperature reader.
/// Zero ring-0 kernel drivers and zero admin elevation:
/// - CPU/System: PDH "\Thermal Zone Information(*)\Temperature" (Kelvin -> °C)
/// - GPU: NVIDIA NVML user-mode driver DLL (nvml.dll), loaded dynamically if present
/// - Drives: Documented IOCTL_STORAGE_QUERY_PROPERTY (StorageDeviceTemperatureProperty)
/// Missing/unsupported sensors gracefully return null.
/// </summary>
public sealed class HardwareTemperatureService : IDisposable
{
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const uint StorageDeviceTemperatureProperty = 13;
    private const uint PropertyStandardQuery = 0;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private static readonly nint InvalidHandle = new(-1);

    private readonly object _lock = new();
    private nint _pdhQuery;
    private nint _thermalCounter;
    private bool _pdhInitAttempted;

    private bool _nvmlInitAttempted;
    private bool _nvmlReady;
    private nint _nvmlLib;
    private nint _nvmlDevice;
    private NvmlGetTempDelegate? _nvmlGetTemp;
    private NvmlShutdownDelegate? _nvmlShutdown;

    private long _nextSampleTick;
    private long _nextSensorPipeTick;
    private int _sensorPipeMisses;
    private double? _cachedCpuTemp;
    private double? _cachedGpuTemp;
    private readonly Dictionary<string, (long ExpiresTick, double? TempC)> _driveCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    internal static string ResolveSensorPipeName()
    {
        try
        {
            string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            if (!string.IsNullOrWhiteSpace(sid))
            {
                byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sid));
                string tag = Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
                return $"CoreKin.KinPulse.SensorV1.{tag}";
            }
        }
        catch { }
        return "CoreKin.KinPulse.SensorV1";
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
    private struct StoragePropertyQuery
    {
        public uint PropertyId;
        public uint QueryType;
        public uint AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public NativeMethods.PDH_FMT_COUNTERVALUE Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, nint buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        nint device,
        uint ioControlCode,
        ref StoragePropertyQuery inBuffer,
        int inBufferSize,
        byte[] outBuffer,
        int outBufferSize,
        out uint bytesReturned,
        nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    public double? GetCpuTemperatureC()
    {
        lock (_lock)
        {
            if (_disposed) return null;
            RefreshSystemTempsLocked();
            return _cachedCpuTemp;
        }
    }

    public double? GetGpuTemperatureC()
    {
        lock (_lock)
        {
            if (_disposed) return null;
            RefreshSystemTempsLocked();
            return _cachedGpuTemp;
        }
    }

    public double? GetDriveTemperatureC(string driveName)
    {
        if (string.IsNullOrWhiteSpace(driveName)) return null;
        string normalized = driveName.Trim().TrimEnd('\\');
        if (normalized.Length < 2 || normalized[1] != ':') return null;
        normalized = normalized[..2];

        lock (_lock)
        {
            if (_disposed) return null;
            long now = Environment.TickCount64;
            if (_driveCache.TryGetValue(normalized, out var cached) && now < cached.ExpiresTick)
                return cached.TempC;

            double? temp = ReadDriveTemperatureCelsius(normalized);
            _driveCache[normalized] = (now + 2000, temp);
            return temp;
        }
    }

    private void RefreshSystemTempsLocked()
    {
        long now = Environment.TickCount64;
        if (now < _nextSampleTick) return;
        _nextSampleTick = now + 2000;

        double? pipeTemp = null;
        if (now >= _nextSensorPipeTick)
        {
            pipeTemp = TryQueryKinPulseSensorPipe();
            if (pipeTemp.HasValue)
            {
                _sensorPipeMisses = 0;
                _nextSensorPipeTick = 0;
            }
            else
            {
                _sensorPipeMisses = Math.Min(_sensorPipeMisses + 1, 5);
                long backoffMs = _sensorPipeMisses switch
                {
                    1 => 3_000,
                    2 => 6_000,
                    3 => 15_000,
                    _ => 30_000
                };
                _nextSensorPipeTick = now + backoffMs;
            }
        }

        _cachedCpuTemp = pipeTemp ?? ReadThermalZoneCelsiusLocked();
        _cachedGpuTemp = ReadGpuTemperatureCelsiusLocked();
    }

    private static double? TryQueryKinPulseSensorPipe()
    {
        string scoped = ResolveSensorPipeName();
        double? temp = QuerySensorPipe(scoped);
        if (temp.HasValue || string.Equals(scoped, "CoreKin.KinPulse.SensorV1", StringComparison.OrdinalIgnoreCase))
            return temp;
        // Graceful fallback for an older sensor daemon before migration.
        return QuerySensorPipe("CoreKin.KinPulse.SensorV1");
    }

    private static double? QuerySensorPipe(string pipeName)
    {
        try
        {
            using var client = new System.IO.Pipes.NamedPipeClientStream(
                ".", pipeName, System.IO.Pipes.PipeDirection.InOut,
                System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
            client.Connect(80);
            using var cts = new CancellationTokenSource(300);
            using var writer = new System.IO.StreamWriter(client, new System.Text.UTF8Encoding(false), 64, leaveOpen: true) { AutoFlush = true };
            using var reader = new System.IO.StreamReader(client, System.Text.Encoding.UTF8, false, 128, leaveOpen: true);
            writer.WriteLine("TEMP");
            string? line = reader.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(line)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("cpuTempC", out var el) && el.ValueKind == System.Text.Json.JsonValueKind.Number)
            {
                double val = el.GetDouble();
                if (double.IsFinite(val) && val is >= 10 and <= 125) return val;
            }
        }
        catch { }
        return null;
    }

    private double? ReadThermalZoneCelsiusLocked()
    {
        try
        {
            if (!_pdhInitAttempted)
            {
                _pdhInitAttempted = true;
                if (NativeMethods.PdhOpenQuery(null, 0, out _pdhQuery) == 0 && _pdhQuery != 0)
                {
                    if (NativeMethods.PdhAddEnglishCounter(_pdhQuery, @"\Thermal Zone Information(*)\Temperature", 0, out _thermalCounter) != 0)
                        _thermalCounter = 0;
                }
            }

            if (_pdhQuery == 0 || _thermalCounter == 0) return null;
            if (NativeMethods.PdhCollectQueryData(_pdhQuery) != 0) return null;

            uint size = 0, count = 0;
            uint status = PdhGetFormattedCounterArray(_thermalCounter, NativeMethods.PDH_FMT_DOUBLE, ref size, out count, 0);
            if (status != 0x800007D2 /* PDH_MORE_DATA */ || size == 0) return null;

            nint buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(_thermalCounter, NativeMethods.PDH_FMT_DOUBLE, ref size, out count, buffer) != 0)
                    return null;

                int itemSize = Marshal.SizeOf<CounterItem>();
                double? maxC = null;
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(buffer + i * itemSize);
                    if (item.Value.CStatus > 1 || !double.IsFinite(item.Value.DoubleValue)) continue;
                    double raw = item.Value.DoubleValue;
                    // Windows reports Thermal Zone Information\Temperature in Kelvin.
                    double celsius = raw > 150 ? raw - 273.15 : raw;
                    if (celsius is >= 15 and <= 115 && (maxC is null || celsius > maxC.Value))
                        maxC = celsius;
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

    private double? ReadGpuTemperatureCelsiusLocked()
    {
        try
        {
            if (!_nvmlInitAttempted)
            {
                _nvmlInitAttempted = true;
                if (NativeLibrary.TryLoad("nvml.dll", typeof(HardwareTemperatureService).Assembly, DllImportSearchPath.System32, out _nvmlLib) &&
                    NativeLibrary.TryGetExport(_nvmlLib, "nvmlInit_v2", out nint initPtr) &&
                    NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetHandleByIndex_v2", out nint handlePtr) &&
                    NativeLibrary.TryGetExport(_nvmlLib, "nvmlDeviceGetTemperature", out nint tempPtr) &&
                    NativeLibrary.TryGetExport(_nvmlLib, "nvmlShutdown", out nint shutPtr))
                {
                    var init = Marshal.GetDelegateForFunctionPointer<NvmlInitDelegate>(initPtr);
                    var getHandle = Marshal.GetDelegateForFunctionPointer<NvmlGetHandleByIndexDelegate>(handlePtr);
                    _nvmlGetTemp = Marshal.GetDelegateForFunctionPointer<NvmlGetTempDelegate>(tempPtr);
                    _nvmlShutdown = Marshal.GetDelegateForFunctionPointer<NvmlShutdownDelegate>(shutPtr);

                    if (init() == 0 && getHandle(0, out _nvmlDevice) == 0 && _nvmlDevice != 0)
                        _nvmlReady = true;
                }
            }

            if (!_nvmlReady || _nvmlGetTemp is null || _nvmlDevice == 0) return null;
            if (_nvmlGetTemp(_nvmlDevice, 0 /* NVML_TEMPERATURE_GPU */, out uint tempC) != 0) return null;
            return tempC is >= 15 and <= 115 ? tempC : null;
        }
        catch
        {
            return null;
        }
    }

    private static double? ReadDriveTemperatureCelsius(string driveLetter)
    {
        nint handle = InvalidHandle;
        try
        {
            string volumePath = @"\\.\" + driveLetter;
            handle = CreateFileW(volumePath, 0, FileShareRead | FileShareWrite, 0, OpenExisting, 0, 0);
            if (handle == 0 || handle == InvalidHandle) return null;

            var query = new StoragePropertyQuery
            {
                PropertyId = StorageDeviceTemperatureProperty,
                QueryType = PropertyStandardQuery
            };
            byte[] buffer = new byte[256];
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, ref query, Marshal.SizeOf<StoragePropertyQuery>(), buffer, buffer.Length, out uint returned, 0))
                return null;

            // STORAGE_TEMPERATURE_DATA_DESCRIPTOR:
            //   offset 12: ushort InfoCount
            //   offset 24: STORAGE_TEMPERATURE_INFO[0] (Index:2, Temperature:2 signed °C)
            if (returned < 28) return null;
            ushort infoCount = BitConverter.ToUInt16(buffer, 12);
            if (infoCount < 1) return null;
            short tempC = BitConverter.ToInt16(buffer, 26);
            return tempC is >= 10 and <= 95 ? tempC : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (handle != 0 && handle != InvalidHandle)
                CloseHandle(handle);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_pdhQuery != 0)
            {
                try { NativeMethods.PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = 0;
                _thermalCounter = 0;
            }
            if (_nvmlReady && _nvmlShutdown is not null)
            {
                try { _nvmlShutdown(); } catch { }
                _nvmlReady = false;
            }
            if (_nvmlLib != 0)
            {
                try { NativeLibrary.Free(_nvmlLib); } catch { }
                _nvmlLib = 0;
            }
        }
    }
}
