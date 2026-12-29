using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using KinBar.Core.Interop;

namespace KinBar.App.Capsules;

public partial class DrawerWidgetView : UserControl
{
    private readonly Action<FrameworkElement> _toggleDrawer;
    private readonly Action _toggleOverview;

    public DrawerWidgetView(Action<FrameworkElement> toggleDrawer, Action? toggleOverview = null)
    {
        InitializeComponent();
        _toggleDrawer = toggleDrawer;
        _toggleOverview = toggleOverview ?? (() => { });
        OverviewButton.Visibility = toggleOverview is null ? Visibility.Collapsed : Visibility.Visible;

        DrawerButton.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = BuildStartContextMenu();
            menu.PlacementTarget = DrawerButton;
            menu.IsOpen = true;
        };
    }

    public ContextMenu BuildStartContextMenu()
    {
        var menu = new ContextMenu { Padding = new Thickness(4) };
        menu.SetResourceReference(BackgroundProperty, "Kin.SurfaceFallbackBrush");
        menu.SetResourceReference(ForegroundProperty, "Kin.TextPrimaryBrush");
        menu.SetResourceReference(BorderBrushProperty, "Kin.SubtleBorderBrush");
        menu.BorderThickness = new Thickness(1);

        void Add(string label, Action action)
        {
            var item = new MenuItem { Header = label, Padding = new Thickness(8, 4, 12, 4) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add("Installed Apps", () => ShellLaunch("ms-settings:appsfeatures"));
        Add("Power Options", () => ShellLaunch("ms-settings:powersleep"));
        Add("Event Viewer", () => ShellLaunch("eventvwr.msc"));
        Add("System", () => ShellLaunch("ms-settings:about"));
        Add("Device Manager", () => ShellLaunch("devmgmt.msc"));
        Add("Network Connections", () => ShellLaunch("ncpa.cpl"));
        Add("Disk Management", () => ShellLaunch("diskmgmt.msc"));
        Add("Computer Management", () => ShellLaunch("compmgmt.msc"));

        menu.Items.Add(new Separator());
        Add("Terminal", () => LaunchTerminal(admin: false));
        Add("Terminal (Admin)", () => LaunchTerminal(admin: true));

        menu.Items.Add(new Separator());
        Add("Task Manager", () => ShellLaunch("taskmgr.exe"));
        Add("Settings", () => ShellLaunch("ms-settings:"));
        Add("File Explorer", () => ShellLaunch("explorer.exe"));
        Add("Run", () => ShellLaunch("explorer.exe", @"shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}"));

        menu.Items.Add(new Separator());
        var powerMenu = new MenuItem { Header = "Shut down or sign out", Padding = new Thickness(8, 4, 12, 4) };
        void AddPower(string label, Action action)
        {
            var sub = new MenuItem { Header = label };
            sub.Click += (_, _) => action();
            powerMenu.Items.Add(sub);
        }
        AddPower("Sign out", () => ShellLaunch("shutdown.exe", "/l"));
        AddPower("Sleep", () => NativeMethods.SetSuspendState(false, false, false));
        AddPower("Shut down", () => ShellLaunch("shutdown.exe", "/s /t 0"));
        AddPower("Restart", () => ShellLaunch("shutdown.exe", "/r /t 0"));
        menu.Items.Add(powerMenu);

        Add("Desktop", () => QuickSettings.ToggleDesktop());
        return menu;
    }

    private static void LaunchTerminal(bool admin)
    {
        if (!TryStart("wt.exe", admin) && !TryStart("powershell.exe", admin)) { }
    }

    private static bool TryStart(string target, bool admin)
    {
        try
        {
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (admin) psi.Verb = "runas";
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    private static void ShellLaunch(string target, string args = "")
    {
        try
        {
            var psi = new ProcessStartInfo(target, args) { UseShellExecute = true };
            Process.Start(psi);
        }
        catch { }
    }

    private void OnDrawerClick(object sender, RoutedEventArgs e) => _toggleDrawer(DrawerButton);
    private void OnOverviewClick(object sender, RoutedEventArgs e) => _toggleOverview();
}
