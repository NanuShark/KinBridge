using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KinBar.App.Services;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;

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
    private IntPtr _hwnd;
    private bool _allowClose;
    private long _lastDeactivatedTick;
    private NativeMethods.RECT _anchor;
    private DockEdge _edge;

    public bool WasJustDeactivated => Environment.TickCount64 - _lastDeactivatedTick < 220;

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget is not null)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }
        DwmGlassHelper.ConfigureToolWindow(_hwnd, noActivate: false);
        ShellBorder.SetResourceReference(Border.BackgroundProperty, "Kin.SurfaceElevatedBrush");
    }

    public void ShowNear(NativeMethods.RECT anchorRect, DockEdge edge)
    {
        _anchor = anchorRect;
        _edge = edge;
        Show();
        UpdateLayout();
        double originX = PositionAtAnchor(anchorRect, edge);
        PanelPerspective.AnimateEntrance(ShellBorder, edge, PanelMotion.Settings, originX);
        Activate();
    }

    private double PositionAtAnchor(NativeMethods.RECT anchorRect, DockEdge edge)
    {
        MonitorBounds monitor = DwmGlassHelper.ForAnchor(anchorRect);
        var (dpiScaleX, dpiScaleY) = PanelPerspective.GetMonitorDpi(monitor, this);
        double wPx = (ActualWidth > 0 ? ActualWidth : Width) * dpiScaleX;
        double hPx = (ActualHeight > 0 ? ActualHeight : 460) * dpiScaleY;

        double anchorCx = (anchorRect.Left + anchorRect.Right) * 0.5;
        double targetX = anchorCx - wPx * 0.5;
        double targetY = edge == DockEdge.Bottom
            ? anchorRect.Top - hPx - 8 * dpiScaleY
            : anchorRect.Bottom + 8 * dpiScaleY;

        (double cx, double cy) = LayoutPersistenceService.ClampToAvailableMonitors(targetX, targetY, wPx, hPx, [monitor]);

        IntPtr hwnd = _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, (int)Math.Round(cx), (int)Math.Round(cy), 0, 0, NativeMethods.SWP_NOSIZE);
        }
        return wPx > 1 ? Math.Clamp((anchorCx - cx) / wPx, 0.1, 0.9) : 0.5;
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try { DragMove(); } catch { }
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Hide();
    }

    private void OnWindowDeactivated(object sender, EventArgs e)
    {
        if (!_allowClose && IsVisible)
        {
            _lastDeactivatedTick = Environment.TickCount64;
            Hide();
        }
    }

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
        if (usage)
        {
            UsageTab.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
            UsageTab.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
            SpendTab.Background = Brushes.Transparent;
            SpendTab.BorderBrush = Brushes.Transparent;
        }
        else
        {
            SpendTab.SetResourceReference(BackgroundProperty, "Kin.SurfaceActiveBrush");
            SpendTab.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
            UsageTab.Background = Brushes.Transparent;
            UsageTab.BorderBrush = Brushes.Transparent;
        }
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
        SizeChanged += (_, _) => { if (IsVisible && _hwnd != IntPtr.Zero) PositionAtAnchor(_anchor, _edge); };
        _state = state;
        _save = save;
        _factor = _currency == "USD" ? 1 : null;
        CostHeading.Text = _currency;
        BudgetHeading.Text = $"Budget ({_currency})";
        RateHeading.Text = $"{_currency} / 1M tok";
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
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 29 };
            Rows.Children.Add(row);
            TextBlock Cell(int width, string text = "", bool primary = false, bool tabular = false)
            {
                var label = new TextBlock { Width = width, Text = text, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                label.SetResourceReference(TextBlock.ForegroundProperty, primary ? "Kin.TextPrimaryBrush" : "Kin.TextSecondaryBrush");
                if (tabular)
                {
                    label.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.ReadoutFont");
                    System.Windows.Documents.Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
                }
                row.Children.Add(label);
                return label;
            }
            Cell(110, name, primary: true).FontWeight = FontWeights.SemiBold;
            _cells[name] = (Cell(74, tabular: true), Cell(64, tabular: true), Cell(76, tabular: true));
            void Link(string caption, string target)
            {
                var button = new Button
                {
                    Content = caption,
                    Style = (Style)FindResource("KinPillButtonStyle"),
                    Padding = new Thickness(7, 2, 7, 2),
                    FontSize = 10,
                    Margin = new Thickness(0, 2, 3, 2),
                    ToolTip = target
                };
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
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(Render);
            return;
        }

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
        Budget.SetResourceReference(TextBlock.ForegroundProperty, budget > 0 && month >= budget ? "Kin.StatusWarnBrush" : "Kin.TextSecondaryBrush");

        QuotaCards.Children.Clear();
        var notes = new List<string>();
        var active = _state.ActiveTools;
        if (_state.Tools.Length == 0)
        {
            var empty = new TextBlock { Text = "No local AI tools detected.", FontSize = 11 };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            QuotaCards.Children.Add(empty);
        }
        else
        {
            foreach (var tool in _state.Tools.OrderByDescending(active.Contains))
            {
                var report = _state.Report(tool.Name);
                var card = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                card.SetResourceReference(Border.BackgroundProperty, "Kin.WellFillBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");
                var body = new StackPanel();
                card.Child = body;

                var topRow = new DockPanel();
                var badgeText = report.Limits.Length == 0
                    ? (string.IsNullOrWhiteSpace(report.Status) ? "Waiting" : report.Status)
                    : (active.Contains(tool) ? "Active" : "Idle");
                var statusLbl = new TextBlock { Text = badgeText, FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
                statusLbl.SetResourceReference(TextBlock.ForegroundProperty,
                    active.Contains(tool) ? "Kin.AccentBrush" : "Kin.TextMutedBrush");
                DockPanel.SetDock(statusLbl, Dock.Right);
                topRow.Children.Add(statusLbl);

                var leftHeader = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftHeader.Children.Add(Capsules.AiMonitorView.Indicator(_state, tool));
                var toolName = new TextBlock { Text = tool.Name, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                toolName.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
                leftHeader.Children.Add(toolName);
                topRow.Children.Add(leftHeader);
                body.Children.Add(topRow);

                foreach (var limit in report.Limits)
                {
                    bool valid = limit.Current;
                    var labels = new DockPanel { Margin = new Thickness(2, 6, 2, 3) };
                    var resetLbl = new TextBlock { Text = limit.ResetText, FontSize = 10 };
                    resetLbl.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
                    DockPanel.SetDock(resetLbl, Dock.Right);
                    labels.Children.Add(resetLbl);

                    var pctText = new TextBlock
                    {
                        Text = valid ? $"{limit.Remaining:0.#}% left" : "Awaiting update",
                        Visibility = !valid && !string.IsNullOrWhiteSpace(limit.ResetText) ? Visibility.Collapsed : Visibility.Visible,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(7, 0, 7, 0)
                    };
                    pctText.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.ReadoutFont");
                    System.Windows.Documents.Typography.SetNumeralAlignment(pctText, FontNumeralAlignment.Tabular);
                    pctText.SetResourceReference(TextBlock.ForegroundProperty,
                        !valid ? "Kin.TextMutedBrush" :
                        limit.Remaining <= 10 ? "Kin.StatusAlertBrush" :
                        limit.Remaining <= _state.Config.CodexWarningPercent ? "Kin.StatusWarnBrush" : "Kin.TextPrimaryBrush");

                    var winStack = new StackPanel { Orientation = Orientation.Horizontal };
                    var winLbl = new TextBlock { Text = limit.Label, FontSize = 10.5 };
                    winLbl.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
                    winStack.Children.Add(winLbl);
                    winStack.Children.Add(pctText);
                    labels.Children.Add(winStack);
                    body.Children.Add(labels);

                    var track = new Grid { Height = 5, Margin = new Thickness(2, 0, 2, 1) };
                    var bg = new Border { CornerRadius = new CornerRadius(2.5) };
                    bg.SetResourceReference(BackgroundProperty, "Kin.DividerBrush");
                    track.Children.Add(bg);
                    var fill = new Border
                    {
                        CornerRadius = new CornerRadius(2.5),
                        RenderTransform = new ScaleTransform(valid ? Math.Clamp(limit.Remaining / 100.0, 0, 1) : 0, 1)
                    };
                    fill.SetResourceReference(BackgroundProperty,
                        limit.Remaining <= 10 ? "Kin.StatusAlertBrush" :
                        limit.Remaining <= _state.Config.CodexWarningPercent ? "Kin.StatusWarnBrush" : "Kin.AccentBrush");
                    track.Children.Add(fill);
                    body.Children.Add(track);
                }

                QuotaCards.Children.Add(card);
            }
        }

        if (_state.Tools.Any(x => x.Name == "GitHub Copilot") && _state.Report("GitHub Copilot").Status == "Sign in to Copilot CLI")
            notes.Add("Run `copilot login` in your terminal, then click Refresh.");
        if (_state.Usage != null && _state.Estimate.Length > 0)
            notes.Add(_state.Estimate);

        Limits.Text = string.Join("\n", notes);
        Limits.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        Chart.Children.Clear();
        var days = Enumerable.Range(-6, 7).Select(today.AddDays).ToArray();
        var values = days.Select(day => AiSpending.Total(config, day, day)).ToArray();
        var max = Math.Max(0.01m, values.Max() ?? 0);
        for (int i = 0; i < days.Length; i++)
        {
            var col = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3, 0, 3, 0) };
            var valLbl = new TextBlock { Text = Money(values[i]), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 10 };
            valLbl.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.ReadoutFont");
            valLbl.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
            System.Windows.Documents.Typography.SetNumeralAlignment(valLbl, FontNumeralAlignment.Tabular);
            col.Children.Add(valLbl);
            var bar = new Border
            {
                Height = 2 + 38 * (double)((values[i] ?? 0) / max),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 4, 0, 3)
            };
            bar.SetResourceReference(Border.BackgroundProperty, values[i] == null ? "Kin.DividerBrush" : "Kin.AccentBrush");
            col.Children.Add(bar);
            var dayLbl = new TextBlock { Text = days[i].ToString("ddd"), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 10 };
            dayLbl.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            col.Children.Add(dayLbl);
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
