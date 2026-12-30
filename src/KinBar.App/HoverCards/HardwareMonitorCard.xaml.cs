using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CoreKin.UI.Tokens;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.HoverCards;

public partial class HardwareMonitorCard : UserControl
{
    private readonly HardwareDetailsService _hardware;
    private readonly ThemeManager _themeManager;
    private readonly DispatcherTimer _liveTimer;
    private readonly ResourceKind _resource;
    private readonly Action? _close;
    private bool _samplingProcesses;

    public HardwareMonitorCard(
        HardwareDetailsService hardware,
        ThemeManager themeManager,
        KinBarConfig config,
        ResourceKind resource = ResourceKind.Cpu,
        Action? close = null)
    {
        InitializeComponent();
        _hardware = hardware;
        _themeManager = themeManager;
        _resource = resource;
        _close = close;
        CloseBtn.Visibility = close is not null ? Visibility.Visible : Visibility.Collapsed;

        _liveTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _liveTimer.Tick += (_, _) =>
        {
            Refresh();
            _ = RefreshProcessesAsync();
        };

        ConfigureForResource(_resource);

        Loaded += (_, _) =>
        {
            Refresh();
            _ = RefreshProcessesAsync();
            _liveTimer.Start();
        };
        Unloaded += (_, _) => _liveTimer.Stop();
    }

    private void OnOpenTaskManager(object sender, RoutedEventArgs e) =>
        WindowTrackerService.LaunchApp("taskmgr.exe");

    private void OnCloseClick(object sender, RoutedEventArgs e) => _close?.Invoke();

    private void ConfigureForResource(ResourceKind kind)
    {
        HeaderTitleText.Text = kind switch
        {
            ResourceKind.Cpu => "CPU Diagnostics",
            ResourceKind.Ram => "Memory Diagnostics",
            ResourceKind.Gpu => "GPU Diagnostics",
            _ => "Drives & Storage"
        };

        CpuTabPanel.Visibility = kind == ResourceKind.Cpu ? Visibility.Visible : Visibility.Collapsed;
        RamTabPanel.Visibility = kind == ResourceKind.Ram ? Visibility.Visible : Visibility.Collapsed;
        GpuTabPanel.Visibility = kind == ResourceKind.Gpu ? Visibility.Visible : Visibility.Collapsed;
        DrivesTabPanel.Visibility = kind == ResourceKind.Drives ? Visibility.Visible : Visibility.Collapsed;

        ConsumersHeading.Text = kind switch
        {
            ResourceKind.Cpu => "TOP 5 CPU APPS",
            ResourceKind.Ram => "TOP 5 MEMORY APPS",
            ResourceKind.Gpu => "TOP 5 GPU APPS",
            _ => "TOP 5 DISK I/O APPS"
        };
    }

    public void Refresh()
    {
        HardwareDetailsSnapshot s = _hardware.SampleDetailedSnapshot();
        ThemeTokens tokens = _themeManager.CurrentTokens;
        var performance = _hardware.Telemetry.LatestSnapshot?.Performance ?? default;

        switch (_resource)
        {
            case ResourceKind.Cpu:
                CpuNameText.Text = s.CpuName;
                CpuPercentText.Text = $"{s.CpuUtilizationPercent:F0}%";
                CpuBar.Value = s.CpuUtilizationPercent;
                CpuBar.Foreground = ResolveBrush(s.CpuUtilizationPercent, tokens);
                CpuCoresText.Text = $"{s.LogicalCores} logical";
                if (s.CpuTemperatureC is double ct)
                {
                    CpuTempText.Text = $"{ct:0}°C";
                    CpuTempText.Foreground = ResolveTempBrush(ct, 65, 83, tokens);
                }
                else
                {
                    CpuTempText.Text = "—";
                    CpuTempText.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
                }
                var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
                CpuUptimeText.Text = up.Days > 0 ? $"{up.Days}d {up.Hours}h {up.Minutes}m" : $"{up.Hours}h {up.Minutes}m";
                Draw(CpuGraph, x => x.CpuPercent, 284, 30);
                break;

            case ResourceKind.Ram:
                RamPercentText.Text = $"{s.RamPercent:F0}%";
                RamBar.Value = s.RamPercent;
                RamBar.Foreground = ResolveBrush(s.RamPercent, tokens);
                RamDetailText.Text = $"{s.RamUsedGb:F1} / {s.RamTotalGb:F1} GB used";
                RamAvailText.Text = $"{s.RamAvailableGb:F1} GB available";
                Draw(RamGraph, x => x.MemoryPercent, 284, 30);
                break;

            case ResourceKind.Gpu:
                AdapterText.Text = s.Gpus.Count == 0 ? "Graphics" : string.Join(" · ", s.Gpus.Select(g => g.Name));
                if (s.Gpus.Count > 0 && s.Gpus.All(g => g.TotalVramGb > 0))
                    AdapterText.Text += $" · {s.Gpus.Sum(g => g.TotalVramGb):0.#} GB";
                GpuText.Text = performance.GpuPercent.Display("%");
                if (s.GpuTemperatureC is double gt)
                {
                    GpuTempBadge.Visibility = Visibility.Visible;
                    GpuTempText.Text = $"{gt:0}°C";
                    GpuTempText.Foreground = ResolveTempBrush(gt, 70, 85, tokens);
                }
                else
                {
                    GpuTempBadge.Visibility = Visibility.Collapsed;
                }
                VramText.Text = performance.VramGb.Display(" GB", "0.0");
                Draw(GpuGraph, x => x.Performance.GpuPercent, 284, 28);
                Draw(VramGraph, x => x.Performance.VramGb, 284, 22, 0);
                break;

            case ResourceKind.Drives:
                DiskText.Text = performance.DiskPercent.Display("%");
                ReadText.Text = performance.ReadKBps.Rate();
                WriteText.Text = performance.WriteKBps.Rate();
                Draw(DiskGraph, x => x.Performance.DiskPercent, 88, 18);
                Draw(ReadGraph, x => x.Performance.ReadKBps, 88, 18, 0);
                Draw(WriteGraph, x => x.Performance.WriteKBps, 88, 18, 0);

                DriveHeading.Text = s.Drives.Count == 0 ? "NO READY FIXED DRIVES" : $"LOCAL DRIVES ({s.Drives.Count})";
                DrivesList.ItemsSource = s.Drives.Select(d => new
                {
                    Title = $"{d.Name} ({d.Label})",
                    SpaceText = $"{d.UsedGb:N1} of {d.TotalGb:N1} GiB used",
                    FreeText = $"{d.FreeGb:N1} GiB free",
                    d.UsedPercent,
                    BarBrush = Freeze(new SolidColorBrush(d.IsLow ? tokens.StatusAlertColor : d.IsWarning ? tokens.StatusWarnColor : tokens.StatusGoodColor)),
                    TempVisibility = d.TemperatureC.HasValue ? Visibility.Visible : Visibility.Collapsed,
                    TempText = d.TemperatureC is double dt ? $"{dt:0}°C" : string.Empty,
                    TempBrush = d.TemperatureC is double dt2 ? ResolveTempBrush(dt2, 45, 56, tokens) : Brushes.Transparent
                }).ToList();
                break;
        }
    }

    private async Task RefreshProcessesAsync()
    {
        if (_samplingProcesses) return;
        _samplingProcesses = true;
        try
        {
            var resource = _resource;
            var snap = _hardware.Telemetry.LatestSnapshot;
            var (items, procSummary) = await Task.Run(() => (
                ResourceConsumersService.SampleTopConsumers(resource, snap, 5),
                resource == ResourceKind.Cpu ? ResourceConsumersService.SampleProcessSummary() : default));

            ConsumersList.ItemsSource = items;
            ConsumersEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ConsumersEmpty.Text = resource == ResourceKind.Gpu ? "No active GPU processes" : "Measuring activity…";
            if (resource == ResourceKind.Cpu && procSummary.ProcessCount > 0)
            {
                CpuProcText.Text = $"{procSummary.ProcessCount} / {procSummary.ThreadCount}";
            }
        }
        finally
        {
            _samplingProcesses = false;
        }
    }

    private void Draw(Polyline line, Func<SystemTelemetrySnapshot, double?> select, double width, double height, double scale = 100)
    {
        var values = _hardware.Telemetry.History.Select(select).ToArray();
        if (values.Length == 0) return;
        if (scale == 0) scale = Math.Max(0.01, values.Max() ?? 0);
        double step = width / 29.0;
        var points = new PointCollection();
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] is not double value) { points.Clear(); continue; }
            points.Add(new Point((30 - values.Length + i) * step, height - 2 - (height - 4) * Math.Clamp(value / scale, 0, 1)));
        }
        line.Points = points;
    }

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush ResolveBrush(double pct, ThemeTokens tokens) =>
        Freeze(new SolidColorBrush(pct >= 88 ? tokens.StatusAlertColor : pct >= 70 ? tokens.StatusWarnColor : tokens.StatusGoodColor));

    private static SolidColorBrush ResolveTempBrush(double tempC, double warnC, double hotC, ThemeTokens tokens) =>
        Freeze(new SolidColorBrush(tempC >= hotC ? tokens.StatusAlertColor : tempC >= warnC ? tokens.StatusWarnColor : tokens.StatusGoodColor));
}
