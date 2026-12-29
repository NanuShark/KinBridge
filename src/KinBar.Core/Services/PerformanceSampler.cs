using System.Runtime.InteropServices;
using KinBar.Core.Interop;

namespace KinBar.Core.Services;

public readonly record struct PerformanceReading(double? GpuPercent, double? VramGb, double? DiskPercent,
    double? ReadKBps, double? WriteKBps, IReadOnlyDictionary<int, double>? GpuByPid = null);

internal sealed class PerformanceSampler : IDisposable
{
    private nint _query, _idle, _read, _write, _engines, _memory;

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public NativeMethods.PDH_FMT_COUNTERVALUE Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern uint GetArray(nint counter, uint format, ref uint size, out uint count, nint buffer);

    public PerformanceReading Sample()
    {
        if (_query == 0)
        {
            if (NativeMethods.PdhOpenQuery(null, 0, out _query) != 0) return default;
            _idle = Add(@"\PhysicalDisk(_Total)\% Idle Time");
            _read = Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
            _write = Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
            _engines = Add(@"\GPU Engine(*)\Utilization Percentage");
            _memory = Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        }
        if (NativeMethods.PdhCollectQueryData(_query) != 0) return default;
        var memory = ReadArray(_memory);
        var engines = ReadArray(_engines);
        return new PerformanceReading(BusiestEngine(engines),
            memory.Count == 0 ? null : memory.Sum(x => x.Value) / 1073741824d,
            Read(_idle) is double idle ? Math.Clamp(100 - idle, 0, 100) : null,
            Read(_read) / 1024, Read(_write) / 1024,
            ExtractGpuByPid(engines));
    }

    internal static IReadOnlyDictionary<int, double>? ExtractGpuByPid(IEnumerable<(string Name, double Value)> instances)
    {
        var perPidEngine = new Dictionary<(int Pid, string Engine), double>();
        foreach (var (name, value) in instances)
        {
            if (!double.IsFinite(value) || value <= 0) continue;
            int pidStart = name.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
            if (pidStart < 0) continue;
            pidStart += 4;
            int pidEnd = name.IndexOf('_', pidStart);
            if (pidEnd <= pidStart || !int.TryParse(name.AsSpan(pidStart, pidEnd - pidStart), out int pid) || pid <= 0)
                continue;
            int engIdx = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            string engKey = engIdx >= 0 ? name[engIdx..] : name;
            var key = (pid, engKey);
            perPidEngine[key] = perPidEngine.GetValueOrDefault(key) + value;
        }

        if (perPidEngine.Count == 0) return null;
        var byPid = new Dictionary<int, double>();
        foreach (var ((pid, _), util) in perPidEngine)
        {
            double clamped = Math.Min(100, util);
            if (!byPid.TryGetValue(pid, out double existing) || clamped > existing)
                byPid[pid] = clamped;
        }
        return byPid;
    }

    private nint Add(string path) =>
        NativeMethods.PdhAddEnglishCounter(_query, path, 0, out var counter) == 0 ? counter : 0;

    private static double? Read(nint counter) =>
        counter != 0 && NativeMethods.PdhGetFormattedCounterValue(counter, NativeMethods.PDH_FMT_DOUBLE,
            0, out var value) == 0 && value.CStatus <= 1 && double.IsFinite(value.DoubleValue)
                ? Math.Max(0, value.DoubleValue) : null;

    // Each engine has one instance per process. Sum processes sharing the same
    // adapter and engine, then report the busiest engine across adapters.
    internal static double? BusiestEngine(IEnumerable<(string Name, double Value)> instances)
    {
        var totals = new Dictionary<string, double>();
        foreach (var (name, value) in instances)
        {
            int index = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            if (index < 0 || !double.IsFinite(value) || value < 0) continue;
            string key = name[index..];
            totals[key] = totals.GetValueOrDefault(key) + value;
        }
        return totals.Count == 0 ? null : Math.Min(100, totals.Values.Max());
    }

    private static List<(string Name, double Value)> ReadArray(nint counter)
    {
        List<(string, double)> items = [];
        uint size = 0;
        const uint moreData = 0x800007D2;
        if (counter == 0 || GetArray(counter, NativeMethods.PDH_FMT_DOUBLE, ref size, out _, 0) != moreData)
            return items;
        int stride = Marshal.SizeOf<CounterItem>();
        for (int retry = 0; retry < 3 && size is > 0 and <= 16777216; retry++)
        {
            int capacity = (int)size;
            nint buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                uint status = GetArray(counter, NativeMethods.PDH_FMT_DOUBLE, ref size, out uint count, buffer);
                if (status == moreData) continue;
                if (status != 0 || count > capacity / stride) break;
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(buffer + stride * i);
                    if (item.Value.CStatus <= 1 && double.IsFinite(item.Value.DoubleValue) &&
                        Marshal.PtrToStringUni(item.Name) is string name)
                        items.Add((name, item.Value.DoubleValue));
                }
                break;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return items;
    }

    public void Dispose()
    {
        if (_query != 0) NativeMethods.PdhCloseQuery(_query);
        _query = 0;
    }
}
