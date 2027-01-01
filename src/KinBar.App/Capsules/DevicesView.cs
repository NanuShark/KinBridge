using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using KinBar.Core.Services;

namespace KinBar.App.Capsules;

/// <summary>
/// Optional status pill &amp; popover showing connected Bluetooth accessories and reported battery levels.
/// Only reports battery charge when exposed by Windows (DEVPKEY_Bluetooth_Battery).
/// </summary>
public sealed class DevicesView : Button
{
    private readonly DispatcherTimer _timer;
    private int _refreshing;

    public DevicesView(
        Action<FrameworkElement> hover,
        Action leave,
        Action<FrameworkElement> open)
    {
        Style = (Style)FindResource("KinIconButtonStyle");
        Background = Brushes.Transparent;
        MinWidth = 38;
        Height = 38;
        Padding = new Thickness(7, 0, 7, 0);

        var glyph = new TextBlock
        {
            Text = "\uE702",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0)
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");

        var label = new TextBlock
        {
            Text = "—",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
        label.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.ReadoutFont");
        System.Windows.Documents.Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);

        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { glyph, label }
        };

        void Apply(IReadOnlyList<BluetoothDeviceInfo> devices)
        {
            var connected = devices.Where(d => d.IsConnected).ToList();
            if (connected.Count == 0)
            {
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
                label.Text = "0";
                ToolTip = "Devices · No connected accessories";
                AutomationProperties.SetName(this, "Devices, no connected accessories");
                return;
            }

            glyph.SetResourceReference(TextBlock.ForegroundProperty, "Kin.AccentBrush");
            var batteries = connected.Where(d => d.BatteryPercent.HasValue).Select(d => d.BatteryPercent!.Value).ToList();
            if (batteries.Count > 0)
            {
                int lowest = batteries.Min();
                label.Text = $"{lowest}%";
                glyph.SetResourceReference(TextBlock.ForegroundProperty,
                    lowest <= 20 ? "Kin.StatusAlertBrush" : "Kin.AccentBrush");
                ToolTip = $"Devices · {connected.Count} connected · lowest battery {lowest}%";
                AutomationProperties.SetName(this, $"Devices, {connected.Count} connected, lowest battery {lowest} percent");
            }
            else
            {
                label.Text = connected.Count.ToString();
                ToolTip = $"Devices · {connected.Count} connected";
                AutomationProperties.SetName(this, $"Devices, {connected.Count} connected");
            }
        }

        async Task RefreshAsync()
        {
            if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;
            try
            {
                var devices = await WindowsQuickControlsService.GetBluetoothDevicesAsync(includeUnpaired: false);
                _ = Dispatcher.InvokeAsync(() => Apply(devices));
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
            }
        }

        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _timer.Tick += (_, _) => _ = RefreshAsync();

        Loaded += (_, _) =>
        {
            _ = RefreshAsync();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();

        AutomationProperties.SetName(this, "Devices");
        MouseEnter += (_, _) => hover(this);
        MouseLeave += (_, _) => leave();
        Click += (_, _) => open(this);
    }

    private static string GlyphForCategory(string category) => category switch
    {
        "Audio" => "\uE7F6",
        "Input" => "\uE962",
        "Phone" => "\uE8EA",
        _ => "\uE702"
    };

    internal static FrameworkElement BuildCardFromDevices(
        IReadOnlyList<BluetoothDeviceInfo> devices,
        Action? close = null,
        Action? openAudio = null,
        Action? refresh = null)
    {
        var root = new StackPanel { Width = 284 };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);

        if (refresh is not null)
        {
            var refBtn = new Button
            {
                Content = "\uE72C",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Style = (Style)Application.Current.FindResource("KinIconButtonStyle"),
                Width = 24, Height = 24, Padding = new Thickness(0), FontSize = 10.5,
                Margin = new Thickness(0, 0, 2, 0),
                ToolTip = "Refresh devices"
            };
            AutomationProperties.SetName(refBtn, "Refresh devices");
            refBtn.Click += (_, _) => refresh();
            actions.Children.Add(refBtn);
        }
        if (close is not null)
        {
            var closeBtn = new Button
            {
                Content = "×",
                Style = (Style)Application.Current.FindResource("KinIconButtonStyle"),
                Width = 24, Height = 24, Padding = new Thickness(0), FontSize = 14,
                ToolTip = "Close"
            };
            AutomationProperties.SetName(closeBtn, "Close devices");
            closeBtn.Click += (_, _) => close();
            actions.Children.Add(closeBtn);
        }
        header.Children.Add(actions);

        var title = new TextBlock
        {
            Text = "Devices",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
        header.Children.Add(title);
        root.Children.Add(header);

        var visible = devices.OrderByDescending(d => d.IsConnected).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Take(6).ToList();
        if (visible.Count == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 20, 8, 20) };
            var heading = new TextBlock
            {
                Text = "No connected accessories",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
            var sub = new TextBlock
            {
                Text = "Connect Bluetooth headphones, mice or keyboards in Windows settings.",
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
            empty.Children.Add(heading);
            empty.Children.Add(sub);
            root.Children.Add(empty);
        }
        else
        {
            foreach (var device in visible)
            {
                var row = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 5)
                };
                row.SetResourceReference(Border.BackgroundProperty, "Kin.TileFillBrush");
                row.SetResourceReference(Border.BorderBrushProperty, "Kin.SubtleBorderBrush");

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var ico = new TextBlock
                {
                    Text = GlyphForCategory(device.Category),
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };
                ico.SetResourceReference(TextBlock.ForegroundProperty, device.IsConnected ? "Kin.AccentBrush" : "Kin.TextMutedBrush");
                grid.Children.Add(ico);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(info, 1);
                var name = new TextBlock
                {
                    Text = device.Name,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                name.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextPrimaryBrush");
                var status = new TextBlock
                {
                    Text = device.BatteryPercent.HasValue
                        ? (device.IsConnected ? "Connected" : "Paired")
                        : (device.IsConnected ? "Connected · Battery not reported" : "Paired · Battery not reported"),
                    FontSize = 9.5
                };
                status.SetResourceReference(TextBlock.ForegroundProperty, "Kin.TextMutedBrush");
                info.Children.Add(name);
                info.Children.Add(status);

                if (device.BatteryPercent is int pct)
                {
                    var bar = new ProgressBar
                    {
                        Minimum = 0,
                        Maximum = 100,
                        Value = pct,
                        Height = 4,
                        Margin = new Thickness(0, 5, 10, 0),
                        BorderThickness = new Thickness(0)
                    };
                    bar.SetResourceReference(Control.BackgroundProperty, "Kin.WellFillBrush");
                    bar.SetResourceReference(Control.ForegroundProperty,
                        pct <= 20 ? "Kin.StatusAlertBrush" : "Kin.StatusGoodBrush");
                    info.Children.Add(bar);

                    var pctText = new TextBlock
                    {
                        Text = $"{pct}%",
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    pctText.SetResourceReference(TextBlock.ForegroundProperty,
                        pct <= 20 ? "Kin.StatusAlertBrush" : "Kin.TextPrimaryBrush");
                    pctText.SetResourceReference(TextBlock.FontFamilyProperty, "Kin.ReadoutFont");
                    System.Windows.Documents.Typography.SetNumeralAlignment(pctText, FontNumeralAlignment.Tabular);
                    Grid.SetColumn(pctText, 2);
                    grid.Children.Add(pctText);
                }

                grid.Children.Add(info);
                row.Child = grid;
                root.Children.Add(row);
            }
        }

        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var btBtn = new Button
        {
            Content = "Bluetooth settings",
            Style = (Style)Application.Current.FindResource("KinPillButtonStyle"),
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 10
        };
        btBtn.Click += (_, _) =>
        {
            close?.Invoke();
            WindowTrackerService.LaunchApp("ms-settings:bluetooth");
        };
        footer.Children.Add(btBtn);

        var audioBtn = new Button
        {
            Content = openAudio is not null ? "Audio output" : "Sound settings",
            Style = (Style)Application.Current.FindResource("KinPillButtonStyle"),
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        DockPanel.SetDock(audioBtn, Dock.Right);
        audioBtn.Click += (_, _) =>
        {
            if (openAudio is not null) openAudio();
            else
            {
                close?.Invoke();
                WindowTrackerService.LaunchApp("ms-settings:sound");
            }
        };
        footer.Children.Insert(0, audioBtn);
        root.Children.Add(footer);

        return root;
    }

    public static FrameworkElement Card(
        Action? close = null,
        Func<Task<List<BluetoothDeviceInfo>>>? loader = null,
        Action? openAudio = null)
    {
        var host = new ContentControl { Width = 284 };
        var load = loader ?? (() => WindowsQuickControlsService.GetBluetoothDevicesAsync(includeUnpaired: false));

        async Task ReloadAsync()
        {
            try
            {
                var devices = await load();
                _ = host.Dispatcher.InvokeAsync(() =>
                {
                    host.Content = BuildCardFromDevices(devices, close, openAudio, () => _ = ReloadAsync());
                });
            }
            catch
            {
                _ = host.Dispatcher.InvokeAsync(() =>
                {
                    host.Content = BuildCardFromDevices([], close, openAudio, () => _ = ReloadAsync());
                });
            }
        }

        host.Content = BuildCardFromDevices([], close, openAudio, () => _ = ReloadAsync());
        host.Loaded += (_, _) => _ = ReloadAsync();
        return host;
    }
}
