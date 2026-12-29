using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CoreKin.UI.Tokens;
using KinBar.Core.Models;
using KinBar.Core.Services;
using Windows.Networking.Connectivity;

namespace KinBar.App.Capsules;

public sealed class NetworkView : Button
{
    private static string Rate(double kb) => kb >= 1024 ? $"{kb / 1024:0.0} MB/s" : $"{kb:0} KB/s";

    public NetworkView(SystemStatusService status, ThemeManager theme, Action<FrameworkElement> hover,
        Action leave, Action<FrameworkElement> open)
    {
        Style = (Style)FindResource("KinIconButtonStyle");
        Background = Brushes.Transparent;
        MinWidth = 76;
        Padding = new Thickness(6, 0, 6, 0);
        Height = 38;
        var down = Label("", 11);
        var up = Label("", 11, "Kin.TextSecondaryBrush");
        var dot = new Ellipse { Width = 5, Height = 5, Margin = new Thickness(0,0,5,0) };
        Content = new StackPanel { Orientation = Orientation.Horizontal, Children =
            { dot, new StackPanel { MinWidth = 65, Children = { down, up } } } };
        void Render(object? sender, SystemTelemetrySnapshot s)
        {
            up.Visibility = s.IsNetworkConnected ? Visibility.Visible : Visibility.Collapsed;
            down.Text = s.IsNetworkConnected ? $"\u2193 {Rate(s.NetDownloadKBps)}" : "Offline";
            up.Text = s.IsNetworkConnected ? $"\u2191 {Rate(s.NetUploadKBps)}" : "";
            dot.SetResourceReference(Shape.FillProperty, s.IsNetworkConnected ? "Kin.StatusGoodBrush" : "Kin.StatusAlertBrush");
        }
        void Apply(object? sender, ThemeTokens t) => dot.Visibility = t.ShowLiveStatusDots ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            status.TelemetryUpdated += Render;
            theme.ThemeChanged += Apply;
            Apply(null, theme.CurrentTokens);
            if (status.LatestSnapshot is { } sample) Render(null, sample);
        };
        Unloaded += (_, _) => { status.TelemetryUpdated -= Render; theme.ThemeChanged -= Apply; };
        System.Windows.Automation.AutomationProperties.SetName(this, "Network traffic and controls");
        MouseEnter += (_, _) => hover(this);
        MouseLeave += (_, _) => leave();
        Click += (_, _) => open(this);
    }

    private static TextBlock Label(string text, double size, string brush = "Kin.TextPrimaryBrush")
    {
        var label = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        label.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return label;
    }

    public static FrameworkElement Card(SystemStatusService status, bool controls, Action? close = null)
    {
        var panel = new StackPanel { Width = 248, Margin = new Thickness(0) };
        var headerRow = new DockPanel();
        if (close is not null)
        {
            var closeBtn = new Button
            {
                Content = "×",
                Style = (Style)Application.Current.FindResource("KinIconButtonStyle"),
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                FontSize = 13,
                ToolTip = "Close"
            };
            closeBtn.Click += (_, _) => close();
            DockPanel.SetDock(closeBtn, Dock.Right);
            headerRow.Children.Add(closeBtn);
        }
        var title = Label("Network", 13.5);
        title.FontWeight = FontWeights.SemiBold;
        var details = Label("", 10, "Kin.TextSecondaryBrush");
        details.Margin = new Thickness(0,2,0,5);
        details.TextWrapping = TextWrapping.Wrap;
        headerRow.Children.Add(title);
        panel.Children.Add(headerRow);
        panel.Children.Add(details);
        var graphs = new List<(TextBlock Label, Polyline Line, Func<SystemTelemetrySnapshot, double> Value, string Name)>();
        void Graph(string name, string brush, Func<SystemTelemetrySnapshot, double> metric)
        {
            var caption = Label(name, 10.5, brush);
            var line = new Polyline { Height = 28, Width = 244, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
            line.SetResourceReference(Shape.StrokeProperty, brush);
            panel.Children.Add(caption);
            panel.Children.Add(new Border { Child = line, Margin = new Thickness(0,3,0,6), CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromArgb(16,255,255,255)) });
            graphs.Add((caption, line, metric, name));
        }
        Graph("Download", "Kin.AccentBrush", s => s.NetDownloadKBps);
        Graph("Upload", "Kin.StatusGoodBrush", s => s.NetUploadKBps);
        void Render(object? sender, SystemTelemetrySnapshot s)
        {
            foreach (var graph in graphs)
            {
                var values = status.History.Select(graph.Value).ToArray();
                double max = Math.Max(1, values.DefaultIfEmpty().Max());
                graph.Label.Text = $"{graph.Name}    {Rate(graph.Value(s))}";
                graph.Line.Points = new PointCollection(values.Select((v,i) =>
                    new Point(242 - (values.Length - i - 1) * 240.0 / 29, 26 - 24 * v / max)));
            }
            try
            {
                var profile = NetworkInformation.GetInternetConnectionProfile();
                var bars = profile?.GetSignalBars();
                bool online = profile?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
                var ip = NetworkInformation.GetHostNames().FirstOrDefault(h => h.Type == global::Windows.Networking.HostNameType.Ipv4 &&
                    h.IPInformation?.NetworkAdapter?.NetworkAdapterId == profile?.NetworkAdapter?.NetworkAdapterId);
                title.Text = profile?.ProfileName ?? "Network";
                details.Text = (online ? "Internet connected" : "No internet access") +
                    (bars.HasValue ? $"   Signal {bars}/5" : "") + (ip != null ? $"   {ip.DisplayName}" : "");
                if (controls)
                {
                    var vpn = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                        .FirstOrDefault(x => x.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                            x.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Ppp or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel);
                    details.Text += vpn == null ? "\nNo active tunnel detected" : $"\nTunnel: {vpn.Name}";
                }
            }
            catch (Exception) { details.Text = "Connection details unavailable"; }
        }
        panel.Loaded += (_, _) =>
        {
            status.TelemetryUpdated += Render;
            if (status.LatestSnapshot is { } s) Render(null, s);
        };
        panel.Unloaded += (_, _) => status.TelemetryUpdated -= Render;
        if (controls)
        {
            var links = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            foreach (var (label, uri) in new[] { ("Wi-Fi networks", "ms-availablenetworks:"), ("VPN", "ms-settings:network-vpn"),
                ("Data usage", "ms-settings:datausage"), ("Network settings", "ms-settings:network") })
            {
                var button = new Button { Content = label, Style = (Style)Application.Current.FindResource("KinPillButtonStyle"),
                    Margin = new Thickness(2) };
                button.Click += (_, _) => WindowTrackerService.LaunchApp(uri);
                links.Children.Add(button);
            }
            panel.Children.Add(links);
        }
        return panel;
    }
}
