using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KinBar.App.Services;
using KinBar.Core.Services;
using KinBar.Core.Models;

namespace KinBar.App.Windows;

public partial class AiDashboard : Window
{
    private static readonly Dictionary<string, string> Providers = new()
    {
        ["Codex"] = "https://chatgpt.com/codex/settings/usage",
        ["Claude Code"] = "https://claude.ai/settings/usage",
        ["GitHub Copilot"] = "https://github.com/settings/billing/usage",
        ["Antigravity"] = "https://antigravity.google/",
        ["Cursor"] = "https://cursor.com/dashboard",
        ["Gemini CLI"] = "https://aistudio.google.com/usage",
        ["OpenRouter"] = "https://openrouter.ai/activity"
    };

    private readonly CenterState _state;
    private readonly Action _save;
    private readonly Dictionary<string, (TextBlock Tokens, TextBlock Spend, TextBlock Last)> _cells = [];
    private readonly string _currency = LocalExchange.Currency;
    private decimal? _factor;
    private KinBarConfig _display = new();

    private string Money(decimal? value) => value.HasValue
        ? $"{(_currency == "ZAR" ? "R" : RegionInfo.CurrentRegion.CurrencySymbol)}{value:N2}" : "\u2014";

    private string DailyCost(string name)
    {
        var recorded = AiSpending.Total(_display, Today, Today, name);
        var estimate = AiSpending.Estimate(_display, _state.Activity, Today, name);
        return estimate.HasValue ? $"Est. {Money(estimate)}" : Money(recorded);
    }

    private void SelectTab(object sender, RoutedEventArgs e)
    {
        bool usage = sender == UsageTab;
        UsagePanel.Visibility = usage ? Visibility.Visible : Visibility.Collapsed;
        SpendPanel.Visibility = usage ? Visibility.Collapsed : Visibility.Visible;
        UsageTab.SetResourceReference(BackgroundProperty, usage ? "Kin.SurfaceActiveBrush" : "Kin.SurfaceHoverBrush");
        SpendTab.SetResourceReference(BackgroundProperty, usage ? "Kin.SurfaceHoverBrush" : "Kin.SurfaceActiveBrush");
        Message.Text = "";
    }

    private async void LoadQuote(object? sender, EventArgs e)
    {
        if (_currency == "USD") return;
        Quote.Text = $"Checking ECB reference rate for {_currency}...";
        var rate = await LocalExchange.LoadAsync(_currency);
        if (rate == null)
        {
            Quote.Text = $"Exchange rate unavailable. Only recorded {_currency} amounts are shown.";
            return;
        }
        _factor = rate.PerDollar;
        Quote.Text = $"ECB {rate.Date:dd MMM yyyy}    1 USD = {Money(_factor)}    |    {_currency}";
        UpdateAmounts();
        if (!Monthly.IsKeyboardFocusWithin && Monthly.Text == "0") Monthly.Text = _display.AiMonthlyBudgetUsd.ToString("0.##");
        if (!Rate.IsKeyboardFocusWithin && Rate.Text == "0" && Provider.SelectedItem is string name)
            Rate.Text = _display.AiRatesUsdPerMillion.GetValueOrDefault(name).ToString("0.######");
        if (!Amount.IsKeyboardFocusWithin && Amount.Text.Length == 0 && Entry is string key &&
            _display.AiDailySpendUsd.TryGetValue(key, out var value)) Amount.Text = value.ToString("0.##");
        Render();
    }

    private void UpdateAmounts()
    {
        _display = AiSpending.InCurrency(_state.Config, _currency, _factor);
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    public AiDashboard(CenterState state, StartMenuIndexService apps, Action save)
    {
        InitializeComponent();
        _state = state;
        _save = save;
        _factor = _currency == "USD" ? 1 : null;
        CostHeading.Text = $"{_currency} TODAY";
        BudgetHeading.Text = $"Monthly budget ({_currency})";
        RateHeading.Text = $"{_currency} / 1M tokens";
        SelectTab(UsageTab, new RoutedEventArgs());
        UpdateAmounts();
        ContentRendered += LoadQuote;
        Provider.ItemsSource = Providers.Keys;
        Day.DisplayDateEnd = DateTime.Today;
        Day.SelectedDate = DateTime.Today;
        Provider.SelectedIndex = 0;
        Monthly.Text = _display.AiMonthlyBudgetUsd.ToString("0.##");
        foreach (var (name, url) in Providers)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 31 };
            Rows.Children.Add(row);
            TextBlock Cell(int width, string text = "")
            {
                var label = new TextBlock { Width = width, Text = text, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(label);
                return label;
            }
            Cell(146, name).FontWeight = FontWeights.SemiBold;
            _cells[name] = (Cell(111), Cell(92), Cell(105));
            void Link(string caption, string target)
            {
                var button = new Button { Content = caption, Style = (Style)FindResource("KinPillButtonStyle"),
                    Foreground = Brushes.White, Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 2, 4, 2),
                    ToolTip = target };
                button.Click += (_, _) => Message.Text = WindowTrackerService.LaunchApp(target) ? "" : $"Could not open {name}.";
                row.Children.Add(button);
            }
            Link("Web", url);
            var app = apps.GetAllApps().FirstOrDefault(x => x.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (app != null) Link("Open", app.ShortcutPath);
        }
        state.Changed += Render;
        Closed += (_, _) => state.Changed -= Render;
        Render();
    }

    public static FrameworkElement Preview(CenterState state, Action? open = null)
    {
        var panel = new StackPanel { Width = 314, Margin = new Thickness(12) };
        TextBlock Label(string text, bool strong = false)
        {
            var label = new TextBlock { Text = text, FontSize = strong ? 13 : 11, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal };
            label.SetResourceReference(TextBlock.ForegroundProperty, strong ? "Kin.TextPrimaryBrush" : "Kin.TextSecondaryBrush");
            return label;
        }
        var header = new DockPanel();
        var details = new Button { Content = "Details  \u2197", Padding = new Thickness(8,3,8,3),
            Style = (Style)Application.Current.FindResource("KinPillButtonStyle") };
        details.Click += (_, _) => open?.Invoke();
        DockPanel.SetDock(details, Dock.Right);
        header.Children.Add(details);
        header.Children.Add(Label("AI usage", true));
        panel.Children.Add(header);
        var rows = new StackPanel();
        panel.Children.Add(rows);
        void RenderRows()
        {
            rows.Children.Clear();
            if (state.Tools.Length == 0) rows.Children.Add(Label("No local AI tools detected"));
            var active = state.ActiveTools;
            foreach (var tool in state.Tools.OrderByDescending(active.Contains))
            {
                var row = new DockPanel { Margin = new Thickness(0,10,0,0) };
                var tokens = state.Activity.Where(x => x.Provider == tool.Name && x.Day == Today).Sum(x => x.Tokens);
                var report = state.Report(tool.Name);
                var status = Label(report.Status.Length > 0 ? report.Status :
                    tokens > 0 ? $"{tokens:N0} tokens today" : tool.Running ? "Running" : "");
                status.ToolTip = tool.Name + (tool.Running ? " is running" : " is installed");
                DockPanel.SetDock(status, Dock.Right);
                row.Children.Add(status);
                row.Children.Add(Capsules.AiMonitorView.Indicator(state, tool));
                row.Children.Add(Label("  " + tool.Name, true));
                rows.Children.Add(row);
                foreach (var limit in report.Limits)
                {
                    bool valid = limit.Current;
                    var labels = new DockPanel { Margin = new Thickness(3,8,3,4) };
                    var reset = Label(limit.ResetText);
                    DockPanel.SetDock(reset, Dock.Right);
                    var parts = limit.Label.Split(" / ");
                    if (parts.Length > 1 && report.Limits.First(x => x.Label.StartsWith(parts[0] + " / ")) == limit)
                        rows.Children.Add(Label(parts[0], true));
                    labels.Children.Add(reset);
                    labels.Children.Add(Label(valid ? $"{parts[^1]}   {limit.Remaining:0.#}% left" : parts[^1]));
                    rows.Children.Add(labels);
                    var track = new Grid { Height = 5, Margin = new Thickness(3,0,3,2) };
                    var bg = new Border { CornerRadius = new CornerRadius(2.5) };
                    bg.SetResourceReference(BackgroundProperty, "Kin.DividerBrush");
                    track.Children.Add(bg);
                    var fill = new Border { CornerRadius = new CornerRadius(2.5),
                        RenderTransform = new ScaleTransform(valid ? limit.Remaining / 100 : 0, 1) };
                    fill.SetResourceReference(BackgroundProperty, limit.Remaining <= 10 ? "Kin.StatusAlertBrush" :
                        limit.Remaining <= state.Config.CodexWarningPercent ? "Kin.StatusWarnBrush" : "Kin.AccentBrush");
                    track.Children.Add(fill);
                    rows.Children.Add(track);
                }
            }
        }
        RenderRows();
        var hint = new TextBlock
        {
            Text = "Click AI pill or Details \u2197 for full dashboard",
            FontSize = 9.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
        panel.Children.Add(hint);
        panel.Loaded += (_, _) => state.Changed += RenderRows;
        panel.Unloaded += (_, _) => state.Changed -= RenderRows;
        return panel;
    }

    private void Render()
    {
        var config = _display;
        var today = Today;
        decimal? Spend(DateOnly start) => AiSpending.Total(config, start, today);
        var month = Spend(today.AddDays(1 - today.Day));
        Summary.Text = $"Today   {Money(Spend(today))}       7 days   {Money(Spend(today.AddDays(-6)))}       This month   {Money(month)}";
        Day.DisplayDateEnd = DateTime.Today;
        var recent = _state.Activity.Where(x => x.Last > DateTimeOffset.Now.AddMinutes(-5)).Select(x => x.Session).Distinct().Count();
        var budget = config.AiMonthlyBudgetUsd;
        Budget.Text = $"{recent} recent sessions   \u00b7   " + (budget <= 0 ? "No monthly budget" :
            month >= budget ? $"Budget reached ({Money(budget)})" : $"Monthly budget {Money(budget)}");
        Budget.Foreground = budget > 0 && month >= budget ? Brushes.Orange : Brushes.White;
        Limits.Text = string.Join("\n", _state.Tools.SelectMany(tool =>
        {
            var report = _state.Report(tool.Name);
            return report.Limits.Length == 0 ? new[] { $"{tool.Name}   {report.Status}" } :
                report.Limits.Select(x => $"{tool.Name}   {x.Label}   {(x.Current ? $"{x.Remaining:0.#}% left" : "")}   {x.ResetText}");
        }));
        if (_state.Tools.Any(x => x.Name == "GitHub Copilot") && _state.Report("GitHub Copilot").Status == "Sign in to Copilot CLI")
            Limits.Text += "\nRun copilot login in your terminal, then click Refresh.";
        if (_state.Usage != null && _state.Estimate.Length > 0) Limits.Text += "\n" + _state.Estimate;
        Chart.Children.Clear();
        var days = Enumerable.Range(-6, 7).Select(today.AddDays).ToArray();
        var values = days.Select(day => AiSpending.Total(config, day, day)).ToArray();
        var max = Math.Max(0.01m, values.Max() ?? 0);
        for (int i = 0; i < days.Length; i++)
        {
            var col = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3,0,3,0) };
            col.Children.Add(new TextBlock { Text = Money(values[i]), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11 });
            col.Children.Add(new Border { Height = 2 + 38 * (double)((values[i] ?? 0) / max), CornerRadius = new CornerRadius(3),
                Background = values[i] == null ? Brushes.SlateGray : Brushes.LightSkyBlue, Margin = new Thickness(0,4,0,3) });
            col.Children.Add(new TextBlock { Text = days[i].ToString("ddd"), HorizontalAlignment = HorizontalAlignment.Center });
            Chart.Children.Add(col);
        }
        foreach (var (name, cells) in _cells)
        {
            var events = _state.Activity.Where(x => x.Provider == name).ToArray();
            var count = events.Where(x => x.Day == today).Sum(x => x.Tokens);
            cells.Tokens.Text = count > 0 ? count.ToString("N0") : "\u2014";
            cells.Spend.Text = DailyCost(name);
            cells.Last.Text = events.Length == 0 ? "\u2014" : events.Max(x => x.Last).LocalDateTime.ToString("dd MMM HH:mm");
        }
    }

    private string? Entry => Provider.SelectedItem is string name && Day.SelectedDate is DateTime day
        ? AiSpending.Key(name, DateOnly.FromDateTime(day)) : null;

    private void SelectEntry(object sender, RoutedEventArgs e)
    {
        if (sender == Provider && Provider.SelectedItem is string name)
        {
            RateRow.Visibility = name is "Codex" or "Claude Code" ? Visibility.Visible : Visibility.Collapsed;
            RateProvider.Text = name;
            Rate.Text = _display.AiRatesUsdPerMillion.GetValueOrDefault(name).ToString("0.######");
        }
        if (Entry is string key)
            Amount.Text = _display.AiDailySpendUsd.TryGetValue(key, out var value) ? value.ToString("0.##") : "";
    }

    private bool Parse(string text, out decimal value)
    {
        if (decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value) && value <= 1000000000m) return true;
        Message.Text = "Enter a non-negative amount without thousands separators.";
        return false;
    }

    private void SaveAmount(object sender, RoutedEventArgs e)
    {
        if (Entry is not string key) { Message.Text = "Select a provider and date."; return; }
        var localKey = $"{_currency}/{key}";
        if (string.IsNullOrWhiteSpace(Amount.Text))
        {
            _state.Config.AiLocalAmounts.Remove(localKey);
            _state.Config.AiDailySpendUsd.Remove(key);
        }
        else if (Parse(Amount.Text, out var amount)) _state.Config.AiLocalAmounts[localKey] = amount;
        else return;
        Commit();
    }

    private void SaveRate(object sender, RoutedEventArgs e)
    {
        if (Provider.SelectedItem is not string name || !Parse(Rate.Text, out var rate)) return;
        _state.Config.AiLocalAmounts[$"{_currency}/rate/{name}"] = rate;
        Commit();
    }

    private void SaveBudget(object sender, RoutedEventArgs e)
    {
        if (!Parse(Monthly.Text, out var budget)) return;
        _state.Config.AiLocalAmounts[$"{_currency}/budget"] = budget;
        Commit();
    }

    private void Commit()
    {
        UpdateAmounts();
        try { _save(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Message.Text = "Changed in memory only. KinBar could not save the configuration.";
            return;
        }
        Message.Text = "Saved locally.";
        Render();
        _state.Refresh();
    }

    private void RefreshClick(object sender, RoutedEventArgs e)
    {
        _state.Refresh();
        _state.RefreshQuotas(true);
        LoadQuote(sender, e);
    }
}
