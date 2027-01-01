using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CoreKin.UI.Tokens;
using KinBar.App.HoverCards;
using KinBar.Core.Services;

namespace KinBar.Verification;

internal static partial class Program
{
    private static void VerifyClockAndCalendar()
    {
        Console.WriteLine("[Phase 5b — Clock & Calendar / R09 Verification]");
        EnsureAppResources();

        var tempDir = Directory.CreateTempSubdirectory("KinBar-Phase5b-");
        try
        {
            string remindersPath = System.IO.Path.Combine(tempDir.FullName, "reminders.json");
            var reminders = new CalendarReminderService(remindersPath);
            bool closed = false;
            var card = new ClockDetailCard(() => closed = true, reminders, () => { });

            // 1. Existing clock details retained
            Assert(!string.IsNullOrWhiteSpace(((TextBlock)card.FindName("TimeBigText")).Text), "Clock displays time");
            Assert(!string.IsNullOrWhiteSpace(((TextBlock)card.FindName("DateFullText")).Text), "Clock displays full date");
            Assert(((TextBlock)card.FindName("WeekText")).Text.StartsWith("W", StringComparison.Ordinal), "Clock displays ISO week");
            Assert(!string.IsNullOrWhiteSpace(((TextBlock)card.FindName("ZoneText")).Text), "Clock displays timezone");
            Assert(!string.IsNullOrWhiteSpace(((TextBlock)card.FindName("UptimeText")).Text), "Clock displays uptime");

            // 2. Local date formats & week starts
            var sampleDate = new DateOnly(2027, 1, 5);
            var enUs = CultureInfo.GetCultureInfo("en-US");
            var enGb = CultureInfo.GetCultureInfo("en-GB");
            var deDe = CultureInfo.GetCultureInfo("de-DE");

            string usCompact = ClockDetailCard.FormatCompactDate(sampleDate, enUs);
            string gbCompact = ClockDetailCard.FormatCompactDate(sampleDate, enGb);
            Assert(usCompact.Contains("Jan 5", StringComparison.Ordinal), $"en-US compact date is month-first (got '{usCompact}')");
            Assert(gbCompact.Contains("5 Jan", StringComparison.Ordinal), $"en-GB compact date is day-first (got '{gbCompact}')");
            Assert(!string.Equals(ClockDetailCard.FormatDateHeader(new DateTime(2027, 1, 5), enUs),
                                  ClockDetailCard.FormatDateHeader(new DateTime(2027, 1, 5), deDe), StringComparison.Ordinal),
                "Date header adapts to locale");

            var headersPanel = (Panel)card.FindName("WeekdayHeaderGrid");
            card.SetCultureForTesting(enUs);
            string usFirstHeader = ((TextBlock)headersPanel.Children[0]).Text;
            Assert(string.Equals(usFirstHeader, enUs.DateTimeFormat.ShortestDayNames[(int)DayOfWeek.Sunday], StringComparison.Ordinal),
                $"en-US weekday grid starts on Sunday ('{usFirstHeader}')");

            card.SetCultureForTesting(enGb);
            string gbFirstHeader = ((TextBlock)headersPanel.Children[0]).Text;
            Assert(string.Equals(gbFirstHeader, enGb.DateTimeFormat.ShortestDayNames[(int)DayOfWeek.Monday], StringComparison.Ordinal),
                $"en-GB weekday grid starts on Monday ('{gbFirstHeader}')");

            var usGrid = CalendarReminderService.BuildMonthGrid(2027, 1, DayOfWeek.Sunday);
            var gbGrid = CalendarReminderService.BuildMonthGrid(2027, 1, DayOfWeek.Monday);
            Assert(usGrid.Count == 42 && usGrid[0].DayOfWeek == DayOfWeek.Sunday, "Sunday-start grid has 42 cells starting Sunday");
            Assert(gbGrid.Count == 42 && gbGrid[0].DayOfWeek == DayOfWeek.Monday, "Monday-start grid has 42 cells starting Monday");

            // 3. Month & short-month/leap-year boundaries + Today button
            card.SelectDateForTesting(new DateOnly(2027, 1, 31));
            card.ShiftMonthForTesting(1);
            Assert(card.SelectedDate == new DateOnly(2027, 2, 28), $"Jan 31 2027 +1 month clamps to Feb 28 (got {card.SelectedDate})");

            card.SelectDateForTesting(new DateOnly(2028, 1, 31));
            card.ShiftMonthForTesting(1);
            Assert(card.SelectedDate == new DateOnly(2028, 2, 29), $"Jan 31 2028 (leap) +1 month clamps to Feb 29 (got {card.SelectedDate})");

            card.SelectDateForTesting(new DateOnly(2026, 12, 15));
            card.ShiftMonthForTesting(1);
            Assert(card.DisplayYear == 2027 && card.DisplayMonth == 1, "Dec 2026 +1 month rolls to Jan 2027");
            card.ShiftMonthForTesting(-1);
            Assert(card.DisplayYear == 2026 && card.DisplayMonth == 12, "Jan 2027 -1 month rolls to Dec 2026");

            var todayBtn = (Button)card.FindName("TodayBtn");
            Assert(todayBtn.Visibility == Visibility.Visible, "Today button visible when browsing away from today");
            todayBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(card.SelectedDate == card.CurrentToday && todayBtn.Visibility == Visibility.Collapsed,
                "Clicking Today returns to current day and hides Today button");

            // 4. Keyboard navigation
            card.SelectDateForTesting(new DateOnly(2027, 1, 31));
            Assert(card.HandleKeyForTesting(Key.Right) && card.SelectedDate == new DateOnly(2027, 2, 1), "Right arrow crosses month boundary");
            Assert(card.HandleKeyForTesting(Key.Left) && card.SelectedDate == new DateOnly(2027, 1, 31), "Left arrow returns across boundary");
            Assert(card.HandleKeyForTesting(Key.Down) && card.SelectedDate == new DateOnly(2027, 2, 7), "Down arrow advances 7 days");
            Assert(card.HandleKeyForTesting(Key.Up) && card.SelectedDate == new DateOnly(2027, 1, 31), "Up arrow rewinds 7 days");
            Assert(card.HandleKeyForTesting(Key.PageDown) && card.DisplayMonth == 2, "PageDown advances one month");
            Assert(card.HandleKeyForTesting(Key.PageUp) && card.DisplayMonth == 1, "PageUp rewinds one month");
            Assert(card.HandleKeyForTesting(Key.Home) && card.SelectedDate == card.CurrentToday, "Home jumps back to Today");
            Assert(card.HandleKeyForTesting(Key.Escape) && closed, "Escape closes clock and calendar");

            // 5. Midnight & year rollover
            card.UpdateForTime(new DateTime(2026, 12, 31, 23, 59, 59));
            card.SelectDateForTesting(new DateOnly(2026, 12, 31));
            card.UpdateForTime(new DateTime(2027, 1, 1, 0, 0, 1));
            Assert(card.CurrentToday == new DateOnly(2027, 1, 1) && card.SelectedDate == new DateOnly(2027, 1, 1) &&
                   card.DisplayYear == 2027 && card.DisplayMonth == 1,
                "Midnight year rollover advances Today and view when parked on Today");

            card.SelectDateForTesting(new DateOnly(2027, 3, 15));
            card.UpdateForTime(new DateTime(2027, 1, 2, 0, 0, 1));
            Assert(card.CurrentToday == new DateOnly(2027, 1, 2) && card.DisplayMonth == 3,
                "Midnight rollover preserves browsed future month");

            // 6. Boundary reminder dots & local persistence (R09)
            reminders.Add(new DateOnly(2026, 12, 31), "Year-end check");
            var janGrid = CalendarReminderService.BuildMonthGrid(2027, 1, DayOfWeek.Monday);
            var rangeDates = reminders.GetDatesWithReminders(janGrid[0], janGrid[^1]);
            Assert(rangeDates.Contains(new DateOnly(2026, 12, 31)),
                "Range query includes reminders on leading cells from previous month");

            card.SetCultureForTesting(enGb);
            card.SelectDateForTesting(new DateOnly(2027, 1, 10));
            var daysGrid = (Panel)card.FindName("CalendarDaysGrid");
            bool hasBoundaryDot = daysGrid.Children.OfType<Border>()
                .Select(b => b.Child as Grid)
                .Any(g => g is not null && g.Children.OfType<Ellipse>().Any());
            Assert(hasBoundaryDot, "Calendar grid renders reminder dot on visible leading-month cell");

            var input = (TextBox)card.FindName("ReminderInput");
            input.Text = "Team review";
            CollectButtons((DependencyObject)card.Content).Single(b => b.ToolTip?.ToString() == "Add reminder")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(reminders.GetForDate(new DateOnly(2027, 1, 10)).Any(r => r.Text == "Team review") && File.Exists(remindersPath),
                "Adding a reminder persists locally to reminders.json");
            Assert(string.IsNullOrEmpty(input.Text), "Reminder input clears after submit");

            card.SelectDateForTesting(new DateOnly(2027, 1, 10));
            var removeBtn = CollectButtons((Panel)card.FindName("ReminderRows")).First();
            removeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(reminders.GetForDate(new DateOnly(2027, 1, 10)).Count == 0,
                "Removing reminder updates local storage and UI");

            // 7. Render under dark (BlackPearl) and light (Porcelain) finishes
            var tm = new ThemeManager { WallpaperEdges = false, GlassOpacity = 86 };
            foreach (var preset in new[] { ThemePreset.BlackPearl, ThemePreset.Porcelain })
            {
                tm.ApplyTheme(preset, card.Resources);
                card.Measure(new Size(304, double.PositiveInfinity));
                card.Arrange(new Rect(0, 0, 304, Math.Max(420, card.DesiredSize.Height)));
                card.UpdateLayout();
                Assert(card.ActualWidth >= 300, $"ClockDetailCard renders cleanly under {preset}");
            }
        }
        finally
        {
            try { tempDir.Delete(true); } catch { }
        }
    }
}
