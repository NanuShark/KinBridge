using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using KinBar.Core.Services;

namespace KinBar.App.HoverCards;

public partial class ClockDetailCard : UserControl
{
    private readonly DispatcherTimer _timer;
    private readonly Action? _close;
    private readonly CalendarReminderService? _reminders;
    private readonly Action? _keepOpen;
    private readonly bool _interactive;

    private CultureInfo? _cultureOverride;
    private bool _loadedOnce;
    private DateOnly _lastToday;
    private DateOnly _selectedDate;
    private int _displayYear;
    private int _displayMonth;

    internal DateOnly SelectedDate => _selectedDate;
    internal DateOnly CurrentToday => _lastToday;
    internal int DisplayYear => _displayYear;
    internal int DisplayMonth => _displayMonth;
    internal void FocusCalendar() => Focus();

    private CultureInfo ActiveCulture => _cultureOverride ?? CultureInfo.CurrentCulture;

    internal static string FormatDateHeader(DateTime now, CultureInfo culture) =>
        now.ToString("D", culture);

    internal static string FormatMonthTitle(int year, int month, CultureInfo culture) =>
        new DateTime(year, month, 1).ToString("Y", culture);

    internal static string FormatCompactDate(DateOnly date, CultureInfo culture)
    {
        string shortPattern = culture.DateTimeFormat.ShortDatePattern;
        int dIdx = shortPattern.IndexOf('d');
        int mIdx = shortPattern.IndexOf('M');
        string fmt = dIdx >= 0 && mIdx >= 0 && dIdx < mIdx ? "ddd, d MMM" : "ddd, MMM d";
        return date.ToDateTime(TimeOnly.MinValue).ToString(fmt, culture);
    }

    public ClockDetailCard(
        Action? close = null,
        CalendarReminderService? reminders = null,
        Action? keepOpen = null)
    {
        InitializeComponent();
        _close = close;
        _reminders = reminders;
        _keepOpen = keepOpen;
        _interactive = close is not null;

        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        _lastToday = today;
        _selectedDate = today;
        _displayYear = today.Year;
        _displayMonth = today.Month;

        CloseBtn.Visibility = _interactive ? Visibility.Visible : Visibility.Collapsed;
        DayDetailsBorder.Visibility = _interactive && _reminders is not null ? Visibility.Visible : Visibility.Collapsed;

        // Populate immediately so initial layout & Silk entrance measure exact height.
        BuildWeekdayHeaders();
        UpdateForTime(now);
        RenderCalendar();

        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) => Update();

        Loaded += (_, _) =>
        {
            if (_loadedOnce)
            {
                BuildWeekdayHeaders();
                Update();
                RenderCalendar();
            }
            _loadedOnce = true;
            _timer.Start();
            if (_reminders is not null)
            {
                _reminders.Changed -= OnRemindersChanged;
                _reminders.Changed += OnRemindersChanged;
            }
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            if (_reminders is not null)
                _reminders.Changed -= OnRemindersChanged;
        };
    }

    internal void SetCultureForTesting(CultureInfo culture)
    {
        _cultureOverride = culture;
        BuildWeekdayHeaders(culture);
        RenderCalendar(culture);
    }

    internal void ShiftMonthForTesting(int delta) => ShiftMonth(delta);

    internal void SelectDateForTesting(DateOnly date) => SelectDate(date);

    internal bool HandleKeyForTesting(Key key) => HandleCalendarKey(key, inputFocused: false);

    private void OnRemindersChanged() =>
        Dispatcher.InvokeAsync(() => RenderCalendar());

    private void BuildWeekdayHeaders(CultureInfo? culture = null)
    {
        var effective = culture ?? ActiveCulture;
        WeekdayHeaderGrid.Children.Clear();
        var dtf = effective.DateTimeFormat;
        int start = (int)dtf.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
        {
            string name = dtf.ShortestDayNames[(start + i) % 7];
            var tb = new TextBlock
            {
                Text = name,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            WeekdayHeaderGrid.Children.Add(tb);
        }
    }

    private void Update() => UpdateForTime(DateTime.Now);

    internal void UpdateForTime(DateTime now, CultureInfo? culture = null)
    {
        var effective = culture ?? ActiveCulture;
        TimeBigText.Text = now.ToString("HH:mm:ss", effective);
        DateFullText.Text = FormatDateHeader(now, effective);
        WeekText.Text = $"W{ISOWeek.GetWeekOfYear(now):00}";
        var tz = TimeZoneInfo.Local;
        ZoneText.Text = tz.IsDaylightSavingTime(now) ? tz.DaylightName : tz.StandardName;

        TimeSpan up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        UptimeText.Text = up.TotalDays >= 1
            ? $"{(int)up.TotalDays}d {up.Hours}h {up.Minutes}m"
            : $"{(int)up.TotalHours}h {up.Minutes}m";

        var today = DateOnly.FromDateTime(now);
        if (today != _lastToday)
        {
            bool wasOnToday = _selectedDate == _lastToday;
            _lastToday = today;
            if (wasOnToday)
            {
                _selectedDate = today;
                _displayYear = today.Year;
                _displayMonth = today.Month;
            }
            RenderCalendar(effective);
        }
    }

    private void RenderCalendar(CultureInfo? culture = null)
    {
        var effective = culture ?? ActiveCulture;
        MonthTitleText.Text = FormatMonthTitle(_displayYear, _displayMonth, effective);
        TodayBtn.Visibility = (_displayYear != _lastToday.Year || _displayMonth != _lastToday.Month || _selectedDate != _lastToday)
            ? Visibility.Visible
            : Visibility.Collapsed;

        var firstDay = effective.DateTimeFormat.FirstDayOfWeek;
        var gridDays = CalendarReminderService.BuildMonthGrid(_displayYear, _displayMonth, firstDay);
        var withReminders = _reminders?.GetDatesWithReminders(gridDays[0], gridDays[^1]) ?? [];

        CalendarDaysGrid.Children.Clear();
        foreach (var day in gridDays)
        {
            bool inMonth = day.Year == _displayYear && day.Month == _displayMonth;
            bool isToday = day == _lastToday;
            bool isSelected = day == _selectedDate;
            bool hasDot = withReminders.Contains(day);

            var border = new Border
            {
                CornerRadius = new CornerRadius(7),
                Margin = new Thickness(1),
                Height = 29,
                BorderThickness = new Thickness(isSelected || isToday ? 1 : 0),
                Cursor = _interactive ? Cursors.Hand : Cursors.Arrow,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent
            };
            AutomationProperties.SetName(border, day.ToDateTime(TimeOnly.MinValue).ToString("D", effective));

            if (isToday)
            {
                border.SetResourceReference(Border.BackgroundProperty, "Kin.SurfaceActiveBrush");
                border.SetResourceReference(Border.BorderBrushProperty, "Kin.AccentBrush");
            }
            else if (isSelected && _interactive)
            {
                border.SetResourceReference(Border.BackgroundProperty, "Kin.TileFillBrush");
                border.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");
            }

            var cell = new Grid();
            var label = new TextBlock
            {
                Text = day.Day.ToString(CultureInfo.InvariantCulture),
                FontSize = 11,
                FontFamily = TryFindResource("Kin.ReadoutFont") as FontFamily ?? FontFamily,
                FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = inMonth ? 1.0 : 0.36
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, isToday ? "Kin.AccentBrush" : "Kin.TextPrimaryBrush");
            cell.Children.Add(label);

            if (hasDot)
            {
                var dot = new Ellipse
                {
                    Width = 3.5,
                    Height = 3.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 2.5)
                };
                dot.SetResourceReference(Shape.FillProperty, "Kin.AccentBrush");
                cell.Children.Add(dot);
            }

            border.Child = cell;
            if (_interactive)
            {
                var captured = day;
                border.MouseLeftButtonUp += (_, _) =>
                {
                    _keepOpen?.Invoke();
                    Focus();
                    SelectDate(captured);
                };
            }
            CalendarDaysGrid.Children.Add(border);
        }

        RenderSelectedDayDetails(effective);
    }

    private void RenderSelectedDayDetails(CultureInfo? culture = null)
    {
        if (!_interactive || _reminders is null) return;
        var effective = culture ?? ActiveCulture;
        var dt = _selectedDate.ToDateTime(TimeOnly.MinValue);
        SelectedDayTitleText.Text = FormatCompactDate(_selectedDate, effective);
        int week = ISOWeek.GetWeekOfYear(dt);
        int delta = _selectedDate.DayNumber - _lastToday.DayNumber;
        string rel = delta switch
        {
            0 => "Today",
            1 => "Tomorrow",
            -1 => "Yesterday",
            > 1 => $"In {delta}d",
            _ => $"{-delta}d ago"
        };
        SelectedDayMetaText.Text = $"W{week:00} · {rel}";

        ReminderRows.Children.Clear();
        var items = _reminders.GetForDate(_selectedDate);
        if (items.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No reminders for this day",
                FontSize = 10,
                Margin = new Thickness(1, 0, 0, 2)
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            ReminderRows.Children.Add(empty);
            return;
        }

        foreach (var item in items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 2) };
            var del = new Button
            {
                Content = "×",
                Width = 18,
                Height = 18,
                Padding = new Thickness(0),
                FontSize = 11,
                Style = (Style)FindResource("KinIconButtonStyle"),
                ToolTip = "Remove reminder"
            };
            DockPanel.SetDock(del, Dock.Right);
            string id = item.Id;
            del.Click += (_, _) =>
            {
                _keepOpen?.Invoke();
                _reminders.Remove(id);
            };

            var txt = new TextBlock
            {
                Text = item.Text,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            txt.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            row.Children.Add(del);
            row.Children.Add(txt);
            ReminderRows.Children.Add(row);
        }
    }

    private void SelectDate(DateOnly date)
    {
        _selectedDate = date;
        _displayYear = date.Year;
        _displayMonth = date.Month;
        RenderCalendar();
    }

    private void ShiftMonth(int delta)
    {
        _keepOpen?.Invoke();
        var target = new DateOnly(_displayYear, _displayMonth, 1).AddMonths(delta);
        _displayYear = target.Year;
        _displayMonth = target.Month;
        int clampedDay = Math.Min(_selectedDate.Day, DateTime.DaysInMonth(target.Year, target.Month));
        _selectedDate = new DateOnly(target.Year, target.Month, clampedDay);
        RenderCalendar();
    }

    private void OnPrevMonthClick(object sender, RoutedEventArgs e) => ShiftMonth(-1);
    private void OnNextMonthClick(object sender, RoutedEventArgs e) => ShiftMonth(1);

    private void OnTodayClick(object sender, RoutedEventArgs e)
    {
        _keepOpen?.Invoke();
        SelectDate(_lastToday);
    }

    private void OnReminderInputChanged(object sender, TextChangedEventArgs e) =>
        ReminderHint.Visibility = string.IsNullOrEmpty(ReminderInput.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void OnReminderInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SubmitReminder();
        }
    }

    private void OnAddReminderClick(object sender, RoutedEventArgs e) => SubmitReminder();

    private void SubmitReminder()
    {
        if (_reminders is null) return;
        _keepOpen?.Invoke();
        if (_reminders.Add(_selectedDate, ReminderInput.Text) is not null)
            ReminderInput.Text = string.Empty;
    }

    private bool HandleCalendarKey(Key key, bool inputFocused)
    {
        if (!_interactive) return false;
        if (key == Key.Escape)
        {
            _close?.Invoke();
            return true;
        }
        if (inputFocused) return false;
        switch (key)
        {
            case Key.Left:
                SelectDate(_selectedDate.AddDays(-1));
                return true;
            case Key.Right:
                SelectDate(_selectedDate.AddDays(1));
                return true;
            case Key.Up:
                SelectDate(_selectedDate.AddDays(-7));
                return true;
            case Key.Down:
                SelectDate(_selectedDate.AddDays(7));
                return true;
            case Key.PageUp:
                ShiftMonth(-1);
                return true;
            case Key.PageDown:
                ShiftMonth(1);
                return true;
            case Key.Home:
                SelectDate(_lastToday);
                return true;
            default:
                return false;
        }
    }

    private void OnCalendarKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleCalendarKey(e.Key, ReminderInput.IsKeyboardFocused))
            e.Handled = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => _close?.Invoke();
}
