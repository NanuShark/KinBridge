using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KinBar.Core.Services;

namespace KinBar.App.HoverCards;

public partial class ResourceGlanceCard : UserControl
{
    private readonly ResourceKind _kind;
    private readonly HardwareDetailsService _hardware;
    private readonly DispatcherTimer _timer;
    private bool _sampling;

    public ResourceGlanceCard(ResourceKind kind, HardwareDetailsService hardware)
    {
        InitializeComponent();
        _kind = kind;
        _hardware = hardware;

        TitleText.Text = kind switch
        {
            ResourceKind.Cpu => "CPU Usage",
            ResourceKind.Ram => "Memory",
            ResourceKind.Gpu => "GPU Engine",
            _ => "Drives & I/O"
        };
        TopHeading.Text = kind switch
        {
            ResourceKind.Cpu => "TOP 5 CPU APPS",
            ResourceKind.Ram => "TOP 5 MEMORY APPS",
            ResourceKind.Gpu => "TOP 5 GPU APPS",
            _ => "TOP 5 DISK I/O APPS"
        };

        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1400)
        };
        _timer.Tick += async (_, _) => await RefreshAsync();

        Loaded += async (_, _) =>
        {
            UpdateHeadline();
            await RefreshAsync();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void UpdateHeadline()
    {
        var snap = _hardware.Telemetry.LatestSnapshot;
        switch (_kind)
        {
            case ResourceKind.Cpu:
                HeadlineText.Text = snap is not null ? $"{snap.CpuPercent:0}%" : "—";
                break;
            case ResourceKind.Ram:
                HeadlineText.Text = snap is not null ? $"{snap.MemoryUsedGb:0.0} / {snap.MemoryTotalGb:0} GB" : "—";
                break;
            case ResourceKind.Gpu:
                HeadlineText.Text = snap?.Performance.GpuPercent.Display("%") ?? "—";
                break;
            case ResourceKind.Drives:
                var drives = snap?.Drives is { Count: > 0 } cached ? cached : HardwareDetailsService.SampleDrives();
                double busiest = drives.Count > 0 ? drives.Max(d => d.UsedPercent) : 0;
                HeadlineText.Text = drives.Count > 0 ? $"{busiest:0}% full" : "—";
                DrivesSummaryText.Visibility = drives.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                DrivesSummaryText.Text = string.Join("  ·  ", drives.Select(d => $"{d.Name} {d.UsedPercent:0}% ({d.FreeGb:0}G free)"));
                break;
        }
    }

    private async Task RefreshAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            UpdateHeadline();
            var snap = _hardware.Telemetry.LatestSnapshot;
            var items = await Task.Run(() => ResourceConsumersService.SampleTopConsumers(_kind, snap, 5));
            ConsumersList.ItemsSource = items;
            EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = _kind is ResourceKind.Gpu ? "No active GPU processes" : "Measuring activity…";
        }
        finally
        {
            _sampling = false;
        }
    }
}
