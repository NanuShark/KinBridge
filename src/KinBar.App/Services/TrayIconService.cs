using System.Diagnostics;
using System.Drawing;
using CoreKin.Desktop;
using Forms = System.Windows.Forms;

namespace KinBar.App.Services;

internal sealed class TrayIconService : DesktopTrayIcon
{
    public TrayIconService(
        Action openDrawer, Action openSettings, Action cycleTheme, Action relinkAll, Action exitApp,
        Func<bool> preview, Action<bool> setPreview, Func<bool> trial,
        Action? openHomeOverview = null, string? configFolder = null,
        Action? restartApp = null, Action? toggleKinDeck = null, Func<bool>? kinDeckAvailable = null)
        : base("KinBar", "KinBar", new KinBarTrayMenu(
            openDrawer, openSettings, cycleTheme, relinkAll, exitApp, preview, setPreview, trial, openHomeOverview,
            string.IsNullOrWhiteSpace(configFolder) ? null : () => OpenFolder(configFolder),
            restartApp, toggleKinDeck, kinDeckAvailable), openSettings)
    {
    }

    private static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Forms.MessageBox.Show(ex.Message, "KinBar"); }
    }
}

internal sealed class KinBarTrayMenu : DesktopTrayMenu
{
    internal KinBarTrayMenu(
        Action openDrawer, Action openSettings, Action cycleTheme, Action relinkAll, Action exitApp,
        Func<bool> preview, Action<bool> setPreview, Func<bool> trial,
        Action? openHomeOverview, Action? openFolder, Action? restartApp, Action? toggleKinDeck, Func<bool>? kinDeckAvailable)
        : base("KinBar", Color.FromArgb(158, 197, 206), Color.FromArgb(38, 50, 55), Color.FromArgb(48, 70, 78))
    {
        var header = Header(openSettings);
        header.Hint = "Settings";

        Group("Workspace");
        Add("App drawer", "\uE71D", openDrawer);
        if (openHomeOverview != null) Add("Home overview", "\uE7F3", openHomeOverview);
        var fences = toggleKinDeck == null ? null : Add("Toggle KinDeck fences", "\uE8A9", toggleKinDeck);

        Group("Taskbar");
        var mode = Add("Replace Windows taskbar", "\uE7F4", () =>
        {
            if (!trial()) setPreview(!preview());
        });
        Add("Next theme", "\uE790", cycleTheme);
        Add("Re-link all widgets", "\uE71B", relinkAll);

        if (openFolder != null || restartApp != null)
        {
            Group("KinBar");
            if (openFolder != null) Add("Open settings folder", "\uE838", openFolder);
            if (restartApp != null) Add("Restart KinBar", "\uE777", restartApp);
        }
        Items.Add(new Forms.ToolStripSeparator());
        Add("Exit KinBar", "\uE7E8", exitApp).Destructive = true;

        RefreshState = () =>
        {
            bool temporary = trial(), safe = preview();
            header.Caption = temporary ? "Temporary test" : safe ? "Safe preview" : "Replacement active";
            header.AccessibleName = $"KinBar, {header.Caption}, open settings";
            mode.Text = safe ? "Replace Windows taskbar" : "Restore Windows taskbar";
            mode.Enabled = !temporary;
            mode.Hint = temporary ? "Install first" : safe ? "" : "Ctrl+Alt+Shift+K";
            mode.ToolTipText = temporary ? "Install KinBar to enable replacement." :
                safe ? "Save this choice for startup. Ctrl+Alt+Shift+K restores Windows." : "Return to safe preview.";
            if (fences != null) fences.Available = kinDeckAvailable?.Invoke() ?? true;
        };
    }
}
