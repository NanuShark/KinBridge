using System.Windows;
using System.Windows.Controls;
using KinBar.App.Capsules;

namespace KinBar.App.Windows;

public partial class LinkedDockWindow
{
    internal void ShowFolioWidget(string id, bool show)
    {
        if (_slots.TryGetValue(id, out var view) && view.Parent is StackPanel { Parent: Border pill }
            && pill.Parent == FolioRail)
            pill.Visibility = show || pill.IsMouseOver ? Visibility.Visible : Visibility.Collapsed;
    }

    private int _folioGap = 10;
    internal int FolioGap
    {
        get => _folioGap;
        set
        {
            _folioGap = value;
            foreach (var pill in FolioRail.Children.OfType<Border>())
                pill.Margin = new Thickness(FolioRail.Children.IndexOf(pill) == 0 ? 0 : value, 0, 0, 0);
        }
    }

    // Compose the existing live controls. A theme switch creates fresh views, so the
    // saved widget order, detached windows and shortcut bindings remain independent.
    private void BuildFolioRail(IReadOnlyList<(string Id, UIElement Content)> widgets)
    {
        var remaining = widgets.ToDictionary(w => w.Id, w => (FrameworkElement)w.Content);
        FrameworkElement? Take(string id)
        {
            if (!remaining.Remove(id, out var view)) return null;
            _slots[id] = view;
            return view;
        }

        void AddGroup(params FrameworkElement?[] parts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var part in parts)
                if (part != null) row.Children.Add(part);
            if (row.Children.Count == 0) return;
            var pill = new Border
            {
                Height = 52, Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(FolioRail.Children.Count == 0 ? 0 : FolioGap, 0, 0, 0),
                BorderThickness = new Thickness(1), Child = row
            };
            if (TryFindResource("Kin.IsFolioTheme") is true)
                pill.SetResourceReference(Border.CornerRadiusProperty, "Kin.CapsuleCornerRadius");
            else pill.CornerRadius = new CornerRadius(26);
            pill.SetResourceReference(Border.BackgroundProperty, "Kin.SurfaceBrush");
            pill.SetResourceReference(Border.BorderBrushProperty, "Kin.BarRimBrush");
            FolioRail.Children.Add(pill);
        }

        var hub = Take("center") as CenterHubWidgetView;
        if (hub != null)
        {
            hub.UseFolioPrism();
            FolioRail.Children.Add(hub);
        }
        var drawer = Take("drawer") as DrawerWidgetView;
        var apps = Take("apps");
        if (drawer != null && hub != null && hub.IsOverviewShortcut)
            drawer.OverviewButton.Visibility = Visibility.Collapsed;
        AddGroup(drawer, hub?.UtilityShortcut, apps != null && (drawer != null || hub != null) ? Divider() : null, apps);

        var clock = Take("clock") as ClockWidgetView;
        if (clock != null)
        {
            var controls = (StackPanel)clock.Content;
            controls.Children.Remove(clock.TrayOverflowButton);
            controls.Children.Insert(controls.Children.IndexOf(clock.ClockSettings), Divider());
        }
        AddGroup(clock?.TrayOverflowButton, Take("network"), hub?.QuickStatus, clock);
        foreach (var (id, _) in widgets)
            if (Take(id) is { } extra) AddGroup(extra);
    }

    private static Border Divider()
    {
        var line = new Border { Width = 1, Height = 24, Margin = new Thickness(6, 0, 6, 0) };
        line.SetResourceReference(Border.BackgroundProperty, "Kin.DividerBrush");
        return line;
    }
}
