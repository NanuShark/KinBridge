using System.Diagnostics;
using System.Runtime.InteropServices;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

public enum ResourceKind
{
    Cpu,
    Ram,
    Gpu,
    Drives
}

public readonly record struct ResourceConsumerItem(string Name, string Detail, double Percent);
public readonly record struct SystemProcessSummary(int ProcessCount, int ThreadCount);

/// <summary>
/// On-demand per-process resource consumer sampler (called off the UI thread ONLY while hover/inspector is open).
/// Strictly AV-friendly: uses standard Process APIs + documented GetProcessIoCounters.
/// </summary>
public static class ResourceConsumersService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS ioCounters);

    private static readonly object StateLock = new();
    private static readonly Dictionary<int, (double CpuMs, long TickMs)> PrevCpu = [];
    private static readonly Dictionary<int, (ulong TotalBytes, long TickMs)> PrevIo = [];

    public static SystemProcessSummary SampleProcessSummary()
    {
        int procCount = 0;
        int threadCount = 0;
        var procs = Process.GetProcesses();
        foreach (var p in procs)
        {
            using (p)
            {
                procCount++;
                try { threadCount += p.Threads.Count; }
                catch { }
            }
        }
        return new SystemProcessSummary(procCount, threadCount);
    }

    public static IReadOnlyList<ResourceConsumerItem> SampleTopConsumers(
        ResourceKind kind,
        SystemTelemetrySnapshot? snapshot,
        int count = 5) => kind switch
        {
            ResourceKind.Cpu => SampleCpu(count),
            ResourceKind.Ram => SampleRam(snapshot, count),
            ResourceKind.Gpu => SampleGpu(snapshot, count),
            ResourceKind.Drives => SampleDiskIo(count),
            _ => []
        };

    private static IReadOnlyList<ResourceConsumerItem> SampleCpu(int count)
    {
        long nowMs = Environment.TickCount64;
        int cores = Math.Max(1, Environment.ProcessorCount);
        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var seenPids = new HashSet<int>();

        lock (StateLock)
        {
            var procs = Process.GetProcesses();
            foreach (var p in procs)
            {
                using (p)
                {
                    if (p.Id <= 4) continue;
                    try
                    {
                        double cpuMs = p.TotalProcessorTime.TotalMilliseconds;
                        seenPids.Add(p.Id);
                        if (PrevCpu.TryGetValue(p.Id, out var prev))
                        {
                            double elapsedMs = Math.Max(50, nowMs - prev.TickMs);
                            double deltaMs = cpuMs - prev.CpuMs;
                            if (deltaMs > 0)
                            {
                                double pct = deltaMs / (elapsedMs * cores) * 100.0;
                                string name = FriendlyName(p.ProcessName);
                                totals[name] = totals.GetValueOrDefault(name) + pct;
                            }
                        }
                        PrevCpu[p.Id] = (cpuMs, nowMs);
                    }
                    catch { }
                }
            }

            foreach (int stale in PrevCpu.Keys.Where(id => !seenPids.Contains(id)).ToList())
                PrevCpu.Remove(stale);
        }

        if (totals.Count == 0) return [];
        double maxVal = Math.Max(1.0, totals.Values.Max());
        return totals
            .OrderByDescending(kv => kv.Value)
            .Take(count)
            .Select(kv =>
            {
                double clamped = Math.Clamp(kv.Value, 0, 100);
                return new ResourceConsumerItem(kv.Key, $"{clamped:0.0}%", Math.Clamp(clamped / maxVal * 100.0, 4, 100));
            })
            .ToList();
    }

    private static IReadOnlyList<ResourceConsumerItem> SampleRam(SystemTelemetrySnapshot? snapshot, int count)
    {
        double totalBytes = snapshot?.MemoryTotalGb > 0
            ? snapshot.MemoryTotalGb * 1024d * 1024d * 1024d
            : 16d * 1024d * 1024d * 1024d;

        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var procs = Process.GetProcesses();
        foreach (var p in procs)
        {
            using (p)
            {
                if (p.Id == 0) continue;
                try
                {
                    long bytes = p.WorkingSet64;
                    if (bytes <= 0) continue;
                    string name = FriendlyName(p.ProcessName);
                    totals[name] = totals.GetValueOrDefault(name) + bytes;
                }
                catch { }
            }
        }

        if (totals.Count == 0) return [];
        double maxBytes = Math.Max(1.0, totals.Values.Max());
        return totals
            .OrderByDescending(kv => kv.Value)
            .Take(count)
            .Select(kv =>
            {
                double mb = kv.Value / (1024d * 1024d);
                string detail = mb >= 1024 ? $"{mb / 1024d:0.0} GB" : $"{mb:0} MB";
                double barPct = Math.Clamp(kv.Value / Math.Max(maxBytes, totalBytes * 0.01) * 100.0, 4, 100);
                return new ResourceConsumerItem(kv.Key, detail, barPct);
            })
            .ToList();
    }

    private static IReadOnlyList<ResourceConsumerItem> SampleGpu(SystemTelemetrySnapshot? snapshot, int count)
    {
        if (snapshot?.Performance.GpuByPid is not { Count: > 0 } byPid)
            return [];

        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, util) in byPid)
        {
            if (util < 0.05) continue;
            string name;
            try
            {
                using var p = Process.GetProcessById(pid);
                name = FriendlyName(p.ProcessName);
            }
            catch
            {
                name = $"PID {pid}";
            }
            totals[name] = Math.Min(100, totals.GetValueOrDefault(name) + util);
        }

        if (totals.Count == 0) return [];
        double maxVal = Math.Max(1.0, totals.Values.Max());
        return totals
            .OrderByDescending(kv => kv.Value)
            .Take(count)
            .Select(kv => new ResourceConsumerItem(kv.Key, $"{kv.Value:0.0}%", Math.Clamp(kv.Value / maxVal * 100.0, 4, 100)))
            .ToList();
    }

    private static IReadOnlyList<ResourceConsumerItem> SampleDiskIo(int count)
    {
        long nowMs = Environment.TickCount64;
        var totalsKBps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var seenPids = new HashSet<int>();

        lock (StateLock)
        {
            var procs = Process.GetProcesses();
            foreach (var p in procs)
            {
                using (p)
                {
                    if (p.Id <= 4) continue;
                    try
                    {
                        if (!GetProcessIoCounters(p.Handle, out var io)) continue;
                        ulong totalBytes = io.ReadTransferCount + io.WriteTransferCount;
                        seenPids.Add(p.Id);
                        if (PrevIo.TryGetValue(p.Id, out var prev) && totalBytes >= prev.TotalBytes)
                        {
                            double elapsedSec = Math.Max(0.1, (nowMs - prev.TickMs) / 1000.0);
                            double kBps = (totalBytes - prev.TotalBytes) / 1024.0 / elapsedSec;
                            if (kBps >= 0.5)
                            {
                                string name = FriendlyName(p.ProcessName);
                                totalsKBps[name] = totalsKBps.GetValueOrDefault(name) + kBps;
                            }
                        }
                        PrevIo[p.Id] = (totalBytes, nowMs);
                    }
                    catch { }
                }
            }

            foreach (int stale in PrevIo.Keys.Where(id => !seenPids.Contains(id)).ToList())
                PrevIo.Remove(stale);
        }

        if (totalsKBps.Count == 0) return [];
        double maxVal = Math.Max(1.0, totalsKBps.Values.Max());
        return totalsKBps
            .OrderByDescending(kv => kv.Value)
            .Take(count)
            .Select(kv => new ResourceConsumerItem(kv.Key, FormatRate(kv.Value), Math.Clamp(kv.Value / maxVal * 100.0, 4, 100)))
            .ToList();
    }

    private static string FormatRate(double kBps) =>
        kBps >= 1024.0 ? $"{kBps / 1024.0:0.0} MB/s" : $"{kBps:0} KB/s";

    private static string FriendlyName(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return "Process";
        return processName.Length == 1
            ? processName.ToUpperInvariant()
            : char.ToUpperInvariant(processName[0]) + processName[1..];
    }
}
