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
    private string _drivesSignature = string.Empty;
    private static readonly Brush TrackBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)));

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
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            DrivesStack.Children.Add(empty);
            return;
        }

        double barWidth = 38;
        double barHeight = shown.Count >= 3 ? 3.5 : 4.5;
        double vMargin = shown.Count >= 3 ? 0.5 : 1.5;

        foreach (var d in shown)
        {
            double pct = Math.Clamp(d.UsedPercent, 0, 100);
            var row = new Grid { Margin = new Thickness(0, vMargin, 0, vMargin) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(barWidth + 8) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });

            var letter = new TextBlock
            {
                Text = d.Name.Length >= 2 ? d.Name[..2] : d.Name,
                FontSize = 8.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            letter.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");

            var fill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = barWidth * Math.Clamp(pct, 3, 100) / 100.0,
                Height = barHeight,
                CornerRadius = new CornerRadius(barHeight / 2)
            };
            fill.SetResourceReference(Border.BackgroundProperty,
                d.IsLow ? "Kin.StatusAlertBrush" : d.IsWarning ? "Kin.StatusWarnBrush" : "Kin.StatusGoodBrush");

            var track = new Border
            {
                Width = barWidth,
                Height = barHeight,
                CornerRadius = new CornerRadius(barHeight / 2),
                Background = TrackBrush,
                Margin = new Thickness(3, 0, 5, 0),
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
            pctText.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.ReadoutFont");
            pctText.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            System.Windows.Documents.Typography.SetNumeralAlignment(pctText, FontNumeralAlignment.Tabular);
            Grid.SetColumn(pctText, 2);

            row.Children.Add(letter);
            row.Children.Add(track);
            row.Children.Add(pctText);
            DrivesStack.Children.Add(row);
        }
    }

    private static void SetArc(System.Windows.Shapes.Ellipse arc, double percent)
    {
        double diameter = arc.ActualWidth > 0 ? arc.ActualWidth : 38;
        double length = Math.PI * (diameter - arc.StrokeThickness) / arc.StrokeThickness;
        arc.StrokeDashArray = new DoubleCollection { length * Math.Clamp(percent, 0, 100) / 100, length + 1 };
    }
}
