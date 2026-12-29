using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Capsules;

public partial class SystemStatusCapsuleView : UserControl
{
    private readonly SystemStatusService _telemetry;
    private readonly KinBarConfig _config;

    public SystemStatusCapsuleView(
        KinBarConfig config,
        SystemStatusService telemetry,
        Action<FrameworkElement> hoverEnter,
        Action hoverLeave,
        Action<FrameworkElement> toggle,
        Action<ResourceKind, FrameworkElement>? ringHover = null,
        Action<ResourceKind, FrameworkElement>? ringClick = null)
    {
        InitializeComponent();
        _config = config;
        _telemetry = telemetry;

        bool showCpu = config.CpuOnBar;
        bool showRam = config.RamOnBar;
        bool showGpu = config.GpuOnBar;
        bool showDrv = config.DiskOnBar || config.StorageOnBar;

        CpuBlock.Visibility = showCpu ? Visibility.Visible : Visibility.Collapsed;
        RamBlock.Visibility = showRam ? Visibility.Visible : Visibility.Collapsed;
        GpuBlock.Visibility = showGpu ? Visibility.Visible : Visibility.Collapsed;
        DriveBlock.Visibility = showDrv ? Visibility.Visible : Visibility.Collapsed;

        Div1.Visibility = showCpu && (showRam || showGpu || showDrv) ? Visibility.Visible : Visibility.Collapsed;
        Div2.Visibility = showRam && (showGpu || showDrv) ? Visibility.Visible : Visibility.Collapsed;
        Div3.Visibility = showGpu && showDrv ? Visibility.Visible : Visibility.Collapsed;

        if (!showCpu && !showRam && !showGpu && !showDrv)
        {
            SummaryText.Text = "System";
            SummaryText.Visibility = Visibility.Visible;
            SummaryText.MouseEnter += (_, _) => hoverEnter(RootArea);
            SummaryText.MouseLeave += (_, _) => hoverLeave();
            SummaryText.MouseLeftButtonUp += (_, _) => toggle(RootArea);
        }

        void WireRing(FrameworkElement ring, ResourceKind kind)
        {
            ring.MouseEnter += (_, _) =>
            {
                if (ringHover is not null) ringHover(kind, ring);
                else hoverEnter(ring);
            };
            ring.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (ringClick is not null) ringClick(kind, ring);
                else toggle(ring);
            };
        }

        RootArea.MouseLeave += (_, _) => hoverLeave();

        WireRing(CpuBlock, ResourceKind.Cpu);
        WireRing(RamBlock, ResourceKind.Ram);
        WireRing(GpuBlock, ResourceKind.Gpu);
        WireRing(DriveBlock, ResourceKind.Drives);

        if (_telemetry.LatestSnapshot is not null)
        {
            ApplySnapshot(_telemetry.LatestSnapshot);
        }
        else if (showDrv)
        {
            ApplyDrives(HardwareDetailsService.SampleDrives());
        }

        Loaded += (_, _) =>
        {
            _telemetry.TelemetryUpdated -= OnTelemetryUpdated;
            _telemetry.TelemetryUpdated += OnTelemetryUpdated;
            if (_telemetry.LatestSnapshot is not null) ApplySnapshot(_telemetry.LatestSnapshot);
        };
        Unloaded += (_, _) => _telemetry.TelemetryUpdated -= OnTelemetryUpdated;
    }

    private void OnTelemetryUpdated(object? sender, SystemTelemetrySnapshot snapshot) =>
        Dispatcher.InvokeAsync(() => ApplySnapshot(snapshot));

    private void ApplySnapshot(SystemTelemetrySnapshot s)
    {
        CpuText.Text = $"{Math.Round(s.CpuPercent)}%";
        SetArc(CpuArc, s.CpuPercent);

        RamText.Text = $"{Math.Round(s.MemoryPercent)}%";
        SetArc(RamArc, s.MemoryPercent);

        GpuText.Text = s.Performance.GpuPercent.Display("%");
        SetArc(GpuArc, s.Performance.GpuPercent ?? 0);

        if (s.Drives.Count > 0) ApplyDrives(s.Drives);
    }

    private void ApplyDrives(IReadOnlyList<DriveHealthItem> drives)
    {
        if (drives.Count == 0)
        {
            DriveText.Text = "—";
            SetArc(DriveArc, 0);
            return;
        }
        var busiest = drives.OrderByDescending(d => d.UsedPercent).First();
        DriveText.Text = $"{Math.Round(busiest.UsedPercent)}%";
        SetArc(DriveArc, busiest.UsedPercent);
        DriveArc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,
            busiest.IsLow ? "Kin.StatusAlertBrush" : busiest.IsWarning ? "Kin.StatusWarnBrush" : "Kin.StatusGoodBrush");
    }

    private static void SetArc(System.Windows.Shapes.Ellipse arc, double percent)
    {
        double diameter = arc.ActualWidth > 0 ? arc.ActualWidth : 38;
        double length = Math.PI * (diameter - arc.StrokeThickness) / arc.StrokeThickness;
        arc.StrokeDashArray = new DoubleCollection { length * Math.Clamp(percent, 0, 100) / 100, length + 1 };
    }
}
