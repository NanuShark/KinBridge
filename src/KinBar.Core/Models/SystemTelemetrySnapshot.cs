namespace KinBar.Core.Models;

public sealed record SystemTelemetrySnapshot
{
    public Services.PerformanceReading Performance { get; init; }
    public IReadOnlyList<DriveHealthItem> Drives { get; init; } = [];
    public required DateTime Timestamp { get; init; }
    public double CpuPercent { get; init; }
    public double MemoryPercent { get; init; }
    public double MemoryUsedGb { get; init; }
    public double MemoryTotalGb { get; init; }
    public double NetDownloadKBps { get; init; }
    public double NetUploadKBps { get; init; }
    public bool IsNetworkConnected { get; init; }
}
