using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Capsules;

public sealed class WeatherView : Button
{
    private static Brush HexBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public WeatherView(
        WeatherService weather,
        KinBarConfig config,
        Action<FrameworkElement> hover,
        Action leave,
        Action<FrameworkElement> open)
    {
        Style = (Style)FindResource("KinIconButtonStyle");
        Background = Brushes.Transparent;
        MinWidth = 68;
        Padding = new Thickness(8, 0, 8, 0);
        Height = 38;

        var glyph = new TextBlock
        {
            Text = "\u2601",
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");

        var temp = new TextBlock
        {
            Text = "—°",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        temp.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
        System.Windows.Documents.Typography.SetNumeralAlignment(temp, FontNumeralAlignment.Tabular);

        var cond = new TextBlock
        {
            Text = "Weather",
            FontSize = 9.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 72
        };
        cond.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");

        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { glyph, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { temp, cond } } }
        };

        void Apply(WeatherSnapshot? snap)
        {
            if (snap is null)
            {
                glyph.Text = "\u2601";
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
                temp.Text = "—°";
                cond.Text = weather.LastError is not null ? "Offline" : "Weather";
                ToolTip = weather.LastError ?? "Weather";
                return;
            }

            glyph.Text = WeatherService.SymbolForCode(snap.WeatherCode, snap.IsDay);
            glyph.Foreground = HexBrush(WeatherService.ColorHexForCode(snap.WeatherCode, snap.IsDay));
            temp.Text = WeatherService.FormatTemp(snap.TempC, config.WeatherUseFahrenheit);
            cond.Text = WeatherService.DescribeCode(snap.WeatherCode, snap.IsDay);
            ToolTip = $"{snap.LocationName} · {temp.Text} · {cond.Text}";
        }

        void OnUpdated(WeatherSnapshot? snap) => Dispatcher.InvokeAsync(() => Apply(snap));

        Loaded += (_, _) =>
        {
            weather.WeatherUpdated += OnUpdated;
            Apply(weather.LatestSnapshot);
        };
        Unloaded += (_, _) => weather.WeatherUpdated -= OnUpdated;

        System.Windows.Automation.AutomationProperties.SetName(this, "Weather");
        MouseEnter += (_, _) => hover(this);
        MouseLeave += (_, _) => leave();
        Click += (_, _) => open(this);
    }

    public static FrameworkElement Card(WeatherService weather, KinBarConfig config, bool interactive, Action? close = null)
    {
        var root = new StackPanel { Width = 296 };
        var contentHost = new StackPanel();
        var resultsHost = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var statusText = new TextBlock { FontSize = 9.5, Margin = new Thickness(2, 4, 0, 0), Visibility = Visibility.Collapsed };
        statusText.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");

        void RenderSnapshot()
        {
            contentHost.Children.Clear();
            var snap = weather.LatestSnapshot;

            // Header row
            var header = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(controls, Dock.Right);

            if (interactive)
            {
                var unitBtn = new Button
                {
                    Content = config.WeatherUseFahrenheit ? "°F" : "°C",
                    Style = (Style)Application.Current.FindResource("KinPillButtonStyle"),
                    Padding = new Thickness(7, 2, 7, 2),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 4, 0),
                    ToolTip = "Switch Celsius / Fahrenheit"
                };
                unitBtn.Click += (_, _) => weather.ToggleUnits();
                controls.Children.Add(unitBtn);

                var refreshBtn = new Button
                {
                    Content = "\uE72C",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    Style = (Style)Application.Current.FindResource("KinIconButtonStyle"),
                    Width = 24,
                    Height = 24,
                    Padding = new Thickness(0),
                    FontSize = 10.5,
                    Margin = new Thickness(0, 0, 2, 0),
                    ToolTip = "Refresh weather"
                };
                refreshBtn.Click += async (_, _) =>
                {
                    statusText.Text = "Refreshing weather…";
                    statusText.Visibility = Visibility.Visible;
                    await weather.RefreshAsync(force: true);
                    statusText.Visibility = Visibility.Collapsed;
                };
                controls.Children.Add(refreshBtn);

                if (close is not null)
                {
                    var closeBtn = new Button
                    {
                        Content = "×",
                        Style = (Style)Application.Current.FindResource("KinIconButtonStyle"),
                        Width = 24,
                        Height = 24,
                        Padding = new Thickness(0),
                        FontSize = 14,
                        ToolTip = "Close"
                    };
                    closeBtn.Click += (_, _) => close();
                    controls.Children.Add(closeBtn);
                }
            }
            header.Children.Add(controls);

            var cityTitle = new TextBlock
            {
                Text = snap?.LocationName ?? (string.IsNullOrWhiteSpace(config.WeatherLocation) ? "Weather" : config.WeatherLocation),
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            cityTitle.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            header.Children.Add(cityTitle);
            contentHost.Children.Add(header);

            if (snap is null)
            {
                var emptyStack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(8, 22, 8, 22)
                };
                var empty = new TextBlock
                {
                    Text = weather.LastError ?? "Loading current forecast…",
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
                emptyStack.Children.Add(empty);
                if (interactive)
                {
                    var retryBtn = new Button
                    {
                        Content = "Retry",
                        Style = (Style)Application.Current.FindResource("KinPillButtonStyle"),
                        Padding = new Thickness(12, 4, 12, 4),
                        FontSize = 10.5,
                        Margin = new Thickness(0, 10, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Center
                    };
                    retryBtn.Click += async (_, _) =>
                    {
                        statusText.Text = "Refreshing weather…";
                        statusText.Visibility = Visibility.Visible;
                        await weather.RefreshAsync(force: true);
                        statusText.Visibility = Visibility.Collapsed;
                    };
                    emptyStack.Children.Add(retryBtn);
                }
                contentHost.Children.Add(emptyStack);
                return;
            }

            // Hero row
            var hero = new Grid { Margin = new Thickness(2, 0, 2, 10) };
            hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var heroIcon = new TextBlock
            {
                Text = WeatherService.SymbolForCode(snap.WeatherCode, snap.IsDay),
                FontSize = 34,
                Foreground = HexBrush(WeatherService.ColorHexForCode(snap.WeatherCode, snap.IsDay)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            hero.Children.Add(heroIcon);

            var heroText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(heroText, 1);
            var tempRow = new StackPanel { Orientation = Orientation.Horizontal };
            var tempBig = new TextBlock
            {
                Text = WeatherService.FormatTemp(snap.TempC, config.WeatherUseFahrenheit),
                FontSize = 26,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 8, 0)
            };
            tempBig.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            System.Windows.Documents.Typography.SetNumeralAlignment(tempBig, FontNumeralAlignment.Tabular);
            var descText = new TextBlock
            {
                Text = WeatherService.DescribeCode(snap.WeatherCode, snap.IsDay),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4)
            };
            descText.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextSecondaryBrush");
            tempRow.Children.Add(tempBig);
            tempRow.Children.Add(descText);

            var feelsLine = new TextBlock
            {
                Text = $"Feels like {WeatherService.FormatTemp(snap.FeelsLikeC, config.WeatherUseFahrenheit, false)}  ·  H {WeatherService.FormatTemp(snap.HighC, config.WeatherUseFahrenheit, false)} / L {WeatherService.FormatTemp(snap.LowC, config.WeatherUseFahrenheit, false)}",
                FontSize = 10
            };
            feelsLine.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            heroText.Children.Add(tempRow);
            heroText.Children.Add(feelsLine);
            hero.Children.Add(heroText);
            contentHost.Children.Add(hero);

            // 3-column metrics strip
            var metricsWell = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 7, 8, 7),
                Margin = new Thickness(0, 0, 0, 8)
            };
            metricsWell.SetResourceReference(Border.BackgroundProperty, "Kin.WellFillBrush");
            metricsWell.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");
            var metricsGrid = new UniformGrid { Columns = 3 };
            void AddMetric(string label, string value)
            {
                var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                var v = new TextBlock { Text = value, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
                v.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
                var l = new TextBlock { Text = label, FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center };
                l.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
                cell.Children.Add(v);
                cell.Children.Add(l);
                metricsGrid.Children.Add(cell);
            }
            AddMetric("Humidity", $"{snap.HumidityPercent}%");
            AddMetric("Wind", $"{Math.Round(snap.WindKmh):0} km/h");
            AddMetric("Rain", $"{snap.RainChancePercent}%");
            metricsWell.Child = metricsGrid;
            contentHost.Children.Add(metricsWell);

            // 5-Day Daily Forecast strip
            if (snap.Daily.Count > 0)
            {
                var dayWell = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 8, 6, 8)
                };
                dayWell.SetResourceReference(Border.BackgroundProperty, "Kin.TileFillBrush");
                dayWell.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");
                var dayGrid = new UniformGrid { Columns = Math.Min(5, snap.Daily.Count) };
                for (int i = 0; i < snap.Daily.Count && i < 5; i++)
                {
                    var d = snap.Daily[i];
                    bool isToday = i == 0;
                    bool iconIsDay = isToday ? snap.IsDay : true;
                    var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                    var lbl = new TextBlock
                    {
                        Text = d.Label,
                        FontSize = 9.5,
                        FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center
                    };
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, isToday ? "Kin.AccentBrush" : "Kin.TextMutedBrush");
                    var ico = new TextBlock
                    {
                        Text = WeatherService.SymbolForCode(d.Code, iconIsDay),
                        FontSize = 15,
                        Foreground = HexBrush(WeatherService.ColorHexForCode(d.Code, iconIsDay)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 3, 0, 3)
                    };
                    var hi = new TextBlock
                    {
                        Text = WeatherService.FormatTemp(d.HighC, config.WeatherUseFahrenheit, false),
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center
                    };
                    hi.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
                    var lo = new TextBlock
                    {
                        Text = WeatherService.FormatTemp(d.LowC, config.WeatherUseFahrenheit, false),
                        FontSize = 9,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 1, 0, 0)
                    };
                    lo.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
                    col.Children.Add(lbl);
                    col.Children.Add(ico);
                    col.Children.Add(hi);
                    col.Children.Add(lo);
                    dayGrid.Children.Add(col);
                }
                dayWell.Child = dayGrid;
                contentHost.Children.Add(dayWell);
            }
        }

        root.Children.Add(contentHost);

        if (interactive)
        {
            var searchFrame = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 4, 4, 4),
                Margin = new Thickness(0, 10, 0, 0)
            };
            searchFrame.SetResourceReference(Border.BackgroundProperty, "Kin.WellFillBrush");
            searchFrame.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");

            var searchDock = new DockPanel();
            var searchBtn = new Button
            {
                Content = "Search",
                Style = (Style)Application.Current.FindResource("KinPillButtonStyle"),
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 10,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(searchBtn, Dock.Right);
            searchDock.Children.Add(searchBtn);

            var boxGrid = new Grid();
            var hint = new TextBlock { Text = "Change city…", FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            var box = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 11,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            box.SetResourceReference(TextBox.ForegroundProperty, "Kin.TextPrimaryBrush");
            box.SetResourceReference(TextBox.CaretBrushProperty, "Kin.AccentBrush");
            box.TextChanged += (_, _) => hint.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
            boxGrid.Children.Add(hint);
            boxGrid.Children.Add(box);
            searchDock.Children.Add(boxGrid);
            searchFrame.Child = searchDock;

            async Task RunCitySearchAsync()
            {
                string q = box.Text?.Trim() ?? string.Empty;
                if (q.Length < 2) return;
                resultsHost.Children.Clear();
                statusText.Text = "Searching cities…";
                statusText.Visibility = Visibility.Visible;
                var matches = await WeatherService.SearchCitiesAsync(q);
                statusText.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (matches.Count == 0) statusText.Text = "No matching cities found";
                foreach (var city in matches.Take(4))
                {
                    var capture = city;
                    var btn = new Button
                    {
                        Content = capture.Display,
                        Style = (Style)Application.Current.FindResource("KinPillButtonStyle"),
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(9, 5, 9, 5),
                        FontSize = 10.5,
                        Margin = new Thickness(0, 2, 0, 0)
                    };
                    btn.Click += async (_, _) =>
                    {
                        resultsHost.Children.Clear();
                        box.Text = string.Empty;
                        statusText.Text = $"Loading {capture.Name}…";
                        statusText.Visibility = Visibility.Visible;
                        await weather.SetLocationAsync(capture);
                        statusText.Visibility = Visibility.Collapsed;
                    };
                    resultsHost.Children.Add(btn);
                }
            }

            searchBtn.Click += async (_, _) => await RunCitySearchAsync();
            box.KeyDown += async (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter)
                {
                    e.Handled = true;
                    await RunCitySearchAsync();
                }
            };

            root.Children.Add(searchFrame);
            root.Children.Add(statusText);
            root.Children.Add(resultsHost);
        }

        void OnUpdated(WeatherSnapshot? _) => root.Dispatcher.InvokeAsync(RenderSnapshot);
        root.Loaded += (_, _) =>
        {
            weather.WeatherUpdated += OnUpdated;
            RenderSnapshot();
        };
        root.Unloaded += (_, _) => weather.WeatherUpdated -= OnUpdated;
        RenderSnapshot();
        return root;
    }
}
