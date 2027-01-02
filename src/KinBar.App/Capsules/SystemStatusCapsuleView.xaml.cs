using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Capsules;

public partial class SystemStatusCapsuleView : UserControl
{
    private const int SparkCapacity = 16;
    private readonly SystemStatusService _telemetry;
    private readonly KinBarConfig _config;
    private readonly Queue<double> _cpuHistory = new();
    private readonly Queue<double> _ramHistory = new();
    private readonly Queue<double> _gpuHistory = new();
    private string _drivesSignature = string.Empty;
    private static readonly Brush TrackBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0x90, 0x90, 0x98)));
    private static readonly Brush HotBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0x8A, 0x6C)));

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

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

        void WireBlock(FrameworkElement block, ResourceKind kind)
        {
            block.MouseEnter += (_, _) =>
            {
                if (ringHover is not null) ringHover(kind, block);
                else hoverEnter(block);
            };
            block.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (ringClick is not null) ringClick(kind, block);
                else toggle(block);
            };
        }

        RootArea.MouseLeave += (_, _) => hoverLeave();

        WireBlock(CpuBlock, ResourceKind.Cpu);
        WireBlock(RamBlock, ResourceKind.Ram);
        WireBlock(GpuBlock, ResourceKind.Gpu);
        WireBlock(DriveBlock, ResourceKind.Drives);

        // Seed flat baseline sparklines before first sample arrives.
        SeedBaseline(_cpuHistory, 12);
        SeedBaseline(_ramHistory, 40);
        SeedBaseline(_gpuHistory, 6);
        RenderSpark(CpuSpark, _cpuHistory);
        RenderSpark(RamSpark, _ramHistory);
        RenderSpark(GpuSpark, _gpuHistory);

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

    private static void SeedBaseline(Queue<double> queue, double value)
    {
        queue.Clear();
        for (int i = 0; i < 6; i++) queue.Enqueue(value);
    }

    private static void PushSample(Queue<double> queue, double value)
    {
        queue.Enqueue(Math.Clamp(value, 0, 100));
        while (queue.Count > SparkCapacity) queue.Dequeue();
    }

    private static void RenderSpark(Polyline line, Queue<double> samples)
    {
        if (samples.Count < 2) return;
        const double width = 42.0;
        const double height = 8.0;
        var pts = new PointCollection(samples.Count);
        int count = samples.Count;
        int idx = 0;
        foreach (double v in samples)
        {
            double x = width * idx / (count - 1);
            double y = height - (Math.Clamp(v, 0, 100) / 100.0 * (height - 1.0));
            pts.Add(new Point(x, y));
            idx++;
        }
        pts.Freeze();
        line.Points = pts;
    }

    private void ApplyHotState(TextBlock text, Polyline spark, double value, string defaultStrokeResource)
    {
        if (value >= 80)
        {
            text.Foreground = HotBrush;
            spark.Stroke = HotBrush;
            spark.Opacity = 1.0;
        }
        else
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            spark.SetResourceReference(Shape.StrokeProperty, defaultStrokeResource);
            spark.Opacity = 0.72;
        }
    }

    private void OnTelemetryUpdated(object? sender, SystemTelemetrySnapshot snapshot) =>
        Dispatcher.InvokeAsync(() => ApplySnapshot(snapshot));

    private void ApplySnapshot(SystemTelemetrySnapshot s)
    {
        CpuText.Text = $"{Math.Round(s.CpuPercent)}%";
        PushSample(_cpuHistory, s.CpuPercent);
        RenderSpark(CpuSpark, _cpuHistory);
        ApplyHotState(CpuText, CpuSpark, s.CpuPercent, "Kin.TextPrimaryBrush");

        RamText.Text = $"{Math.Round(s.MemoryPercent)}%";
        PushSample(_ramHistory, s.MemoryPercent);
        RenderSpark(RamSpark, _ramHistory);
        ApplyHotState(RamText, RamSpark, s.MemoryPercent, "Kin.AccentBrush");

        double gpuVal = s.Performance.GpuPercent ?? 0;
        GpuText.Text = s.Performance.GpuPercent.Display("%");
        PushSample(_gpuHistory, gpuVal);
        RenderSpark(GpuSpark, _gpuHistory);
        ApplyHotState(GpuText, GpuSpark, gpuVal, "Kin.TextPrimaryBrush");

        if (s.Drives.Count > 0) ApplyDrives(s.Drives);
    }

    private void ApplyDrives(IReadOnlyList<DriveHealthItem> drives)
    {
        var shown = drives.Take(3).ToList();
        string sig = string.Join("|", shown.Select(d => $"{d.Name}:{Math.Round(d.UsedPercent)}"));
        if (string.Equals(sig, _drivesSignature, StringComparison.Ordinal)) return;
        _drivesSignature = sig;

        DrivesStack.Children.Clear();
        if (shown.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "DRV —",
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            empty.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.MonoFont");
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            DrivesStack.Children.Add(empty);
            return;
        }

        const double barWidth = 34;
        double barHeight = shown.Count >= 3 ? 3.5 : 4.0;
        double vMargin = shown.Count >= 3 ? 1.0 : 2.0;

        foreach (var d in shown)
        {
            double pct = Math.Clamp(d.UsedPercent, 0, 100);
            var row = new Grid { Margin = new Thickness(0, vMargin, 0, vMargin) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(barWidth + 6) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });

            var letter = new TextBlock
            {
                Text = d.Name.Length >= 2 ? d.Name[..2] : d.Name,
                FontSize = 8.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            letter.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.MonoFont");
            letter.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");

            var fill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = barWidth * Math.Clamp(pct, 4, 100) / 100.0,
                Height = barHeight,
                CornerRadius = new CornerRadius(barHeight / 2)
            };
            fill.SetResourceReference(Border.BackgroundProperty,
                d.IsLow ? "Kin.StatusAlertBrush" : d.IsWarning ? "Kin.StatusWarnBrush" : "Kin.TextPrimaryBrush");
            fill.Opacity = d.IsLow || d.IsWarning ? 1.0 : 0.72;

            var track = new Border
            {
                Width = barWidth,
                Height = barHeight,
                CornerRadius = new CornerRadius(barHeight / 2),
                Background = TrackBrush,
                Margin = new Thickness(2, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ClipToBounds = true,
                Child = fill
            };
            Grid.SetColumn(track, 1);

            var pctText = new TextBlock
            {
                Text = $"{Math.Round(pct):0}%",
                FontSize = 8.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            pctText.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.MonoFont");
            pctText.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            System.Windows.Documents.Typography.SetNumeralAlignment(pctText, FontNumeralAlignment.Tabular);
            Grid.SetColumn(pctText, 2);

            row.Children.Add(letter);
            row.Children.Add(track);
            row.Children.Add(pctText);
            DrivesStack.Children.Add(row);
        }
    }
}
