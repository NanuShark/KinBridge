namespace KinBar.App;

internal static class MetricFormatting
{
    public static string Display(this double? value, string unit, string format = "0") =>
        value.HasValue ? value.Value.ToString(format) + unit : "—";

    public static string Rate(this double? kbps) => kbps switch
    {
        >= 1048576 => (kbps / 1048576).Display(" GB/s", "0.0"),
        >= 1024 => (kbps / 1024).Display(" MB/s", "0.0"),
        _ => kbps.Display(" KB/s")
    };
}
