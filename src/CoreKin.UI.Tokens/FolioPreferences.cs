using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CoreKin.UI.Tokens;

/// <summary>A modeless preferences window for the standalone tray apps.</summary>
public sealed class FolioPreferences : Window
{
    private readonly StackPanel _nav = new();
    private readonly StackPanel _body = new();
    private readonly List<(string Name, Action<FolioPreferences> Build)> _sections = [];
    private int _selected;
    private static Brush Colour(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    private FolioPreferences(string product)
    {
        Title = product + " settings";
        Width = 752;
        Height = 536;
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Colour("#302837");
        Foreground = Colour("#FFF4ED");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        var root = new DockPanel();
        var side = new Border { Width = 184, Background = Colour("#251F2A"), Padding = new Thickness(14,24,14,14), Child = _nav };
        DockPanel.SetDock(side, Dock.Left);
        root.Children.Add(side);
        _nav.Children.Add(new TextBlock { Text = product, FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8,0,0,26) });
        root.Children.Add(new ScrollViewer { Content = _body, Padding = new Thickness(24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    public static void Open(string product, params (string Name, Action<FolioPreferences> Build)[] sections)
    {
        var existing = Application.Current.Windows.OfType<FolioPreferences>().FirstOrDefault();
        if (existing != null)
        {
            existing.WindowState = WindowState.Normal;
            existing.RefreshPage();
            existing.Activate();
            return;
        }
        var window = new FolioPreferences(product);
        window._sections.AddRange(sections);
        for (int i = 0; i < sections.Length; i++)
        {
            int index = i;
            var tab = MakeButton(sections[i].Name);
            tab.Click += (_, _) => { window._selected = index; window.RefreshPage(); };
            window._nav.Children.Add(tab);
        }
        window.Activated += (_, _) => window.RefreshPage();
        window.RefreshPage();
        window.Show();
    }

    private static Button MakeButton(string label)
    {
        var button = new Button { Content = label, Padding = new Thickness(12,9,12,9), Margin = new Thickness(2,4,2,4),
            Background = Colour("#493D51"), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
        button.Resources[typeof(Border)] = new Style(typeof(Border)) { Setters = { new Setter(Border.CornerRadiusProperty, new CornerRadius(10)) } };
        return button;
    }

    private void RefreshPage()
    {
        _body.Children.Clear();
        for (int i = 0; i < _sections.Count; i++)
        {
            var tab = (Button)_nav.Children[i + 1];
            tab.Background = Colour(i == _selected ? "#D9EC8C" : "#251F2A");
            tab.Foreground = i == _selected ? Colour("#251F2A") : Brushes.White;
        }
        var section = _sections[_selected];
        _body.Children.Add(new TextBlock { Text = section.Name, FontSize = 30, FontFamily = new FontFamily("Georgia"), Margin = new Thickness(0,0,0,20) });
        section.Build(this);
    }

    public void Row(string label, string value, Action apply)
    {
        var button = MakeButton(value);
        button.MinWidth = 96;
        button.Click += (_, _) => { apply(); RefreshPage(); };
        System.Windows.Automation.AutomationProperties.SetName(button, label + ", " + value);
        var row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        _body.Children.Add(new Border { Background = Colour("#3B3242"), Padding = new Thickness(16,6,10,6), Margin = new Thickness(0,0,0,6), CornerRadius = new CornerRadius(14), Child = row });
    }

    public void Toggle(string label, bool active, Action apply) => Row(label, active ? "On" : "Off", apply);
}
