namespace KinBar.Core.Models;

public sealed record DriveHealthItem(
    string Name,
    string Label,
    double UsedGb,
    double TotalGb,
    double UsedPercent,
    double FreeGb,
    double? TemperatureC = null)
{
    public bool IsWarning => UsedPercent >= 80;
    public bool IsLow => UsedPercent >= 90;
}

public sealed record GpuInfoItem(
    string Name,
    double TotalVramGb,
    double? UtilizationPercent,
    double? UsedVramGb);

/// <summary>
/// Detailed hardware diagnostics snapshot sampled ONLY while the System hover card is visible.
/// </summary>
public sealed record HardwareDetailsSnapshot
{
    public required DateTime Timestamp { get; init; }

    public required string CpuName { get; init; }
    public required int LogicalCores { get; init; }
    public required double CpuUtilizationPercent { get; init; }
    public required string CpuTemperatureDisplay { get; init; }
    public double? CpuTemperatureC { get; init; }
    public double? GpuTemperatureC { get; init; }

    public required double RamUsedGb { get; init; }
    public required double RamAvailableGb { get; init; }
    public required double RamTotalGb { get; init; }
    public required double RamPercent { get; init; }

    public required IReadOnlyList<GpuInfoItem> Gpus { get; init; }
    public required IReadOnlyList<DriveHealthItem> Drives { get; init; }

    public required string NetworkAdapterName { get; init; }
    public required string PrimaryIpAddress { get; init; }
    public required bool IsNetworkConnected { get; init; }
    public required double NetDownloadKBps { get; init; }
    public required double NetUploadKBps { get; init; }
}
