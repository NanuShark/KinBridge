using System.Globalization;
using System.Windows.Controls;
using System.Windows.Threading;

namespace KinBar.App.HoverCards;

public partial class ClockDetailCard : UserControl
{
    private readonly DispatcherTimer _timer;
    private readonly Action? _close;

    public ClockDetailCard(Action? close = null)
    {
        InitializeComponent();
        _close = close;
        CloseBtn.Visibility = close is not null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) => Update();

        Loaded += (_, _) =>
        {
            Update();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void Update()
    {
        DateTime now = DateTime.Now;
        TimeBigText.Text = now.ToString("HH:mm:ss");
        DateFullText.Text = now.ToString("dddd, MMMM d, yyyy");
        WeekText.Text = $"W{ISOWeek.GetWeekOfYear(now):00}";
        ZoneText.Text = TimeZoneInfo.Local.StandardName;

        TimeSpan up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        UptimeText.Text = up.TotalDays >= 1
            ? $"{(int)up.TotalDays}d {up.Hours}h {up.Minutes}m"
            : $"{(int)up.TotalHours}h {up.Minutes}m";
    }

    private void OnCloseClick(object sender, System.Windows.RoutedEventArgs e) => _close?.Invoke();
}
