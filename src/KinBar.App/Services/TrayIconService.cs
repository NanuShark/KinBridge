using KinBar.Core.Models;
using CoreKin.UI.Tokens;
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
        Action? restartApp = null, Action? toggleKinDeck = null, Func<bool>? kinDeckAvailable = null,
        KinBarConfig? preferences = null, Action<ThemePreset>? chooseFinish = null, Action? editLayout = null)
        : base("KinBar", "KinBar", new KinBarTrayMenu(
            openDrawer, openSettings, cycleTheme, relinkAll, exitApp, preview, setPreview, trial, openHomeOverview,
            string.IsNullOrWhiteSpace(configFolder) ? null : () => OpenFolder(configFolder),
            restartApp, toggleKinDeck, kinDeckAvailable, preferences, chooseFinish, editLayout),
            () => { if (preferences?.TrayAction == "KinDesk") openHomeOverview?.Invoke(); else openSettings(); },
            () => preferences?.TrayAction == "Menu")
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
        Action? openHomeOverview, Action? openFolder, Action? restartApp, Action? toggleKinDeck, Func<bool>? kinDeckAvailable,
        KinBarConfig? preferences = null, Action<ThemePreset>? chooseFinish = null, Action? editLayout = null)
        : base("KinBar", Color.FromArgb(217, 236, 140), Color.FromArgb(52, 43, 59), Color.FromArgb(74, 60, 80))
    {
        var header = Header(openSettings);
        header.Hint = "Settings";

        var swatches = new Dictionary<ThemePreset, Forms.Button>();
        if (chooseFinish != null)
        {
            var strip = new Forms.TableLayoutPanel { ColumnCount = 4, RowCount = 1, BackColor = BackColor };
            foreach (var (preset, name, colour) in new[]
            {
                (ThemePreset.FolioPorcelain, "Porcelain", "#F8F1E7"),
                (ThemePreset.FolioSmokedGlass, "Smoke", "#423348"),
                (ThemePreset.Champagne, "Gold", "#FFDAA6"),
                (ThemePreset.FrostedObsidian, "Obsidian", "#192334")
            })
            {
                strip.ColumnStyles.Add(new Forms.ColumnStyle(Forms.SizeType.Percent, 25));
                var button = new Forms.Button
                {
                    Text = name, AccessibleName = name, BackColor = ColorTranslator.FromHtml(colour),
                    Dock = Forms.DockStyle.Fill, FlatStyle = Forms.FlatStyle.Flat, Margin = new Forms.Padding(2),
                    ForeColor = preset is ThemePreset.Champagne or ThemePreset.FolioPorcelain ? Color.Black : Color.White
                };
                button.Click += (_, _) => { Close(); chooseFinish(preset); };
                swatches.Add(preset, button);
                strip.Controls.Add(button);
            }
            Items.Add(new Forms.ToolStripControlHost(strip) { AutoSize = false, Height = Font.Height + 22, Margin = Forms.Padding.Empty });
        }
        Group("Workspace");
        var drawer = Add("App drawer", "\uE71D", openDrawer);
        var home = openHomeOverview == null ? null : Add("KinDesk overview", "\uE7F3", openHomeOverview);
        var layout = editLayout == null ? null : Add("Edit layout", "\uE713", editLayout);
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
            foreach (var (preset, button) in swatches)
            {
                button.FlatAppearance.BorderSize = preferences?.ActiveTheme == preset ? 3 : 1;
                button.FlatAppearance.BorderColor = preferences?.ActiveTheme == preset ? Color.YellowGreen : BackColor;
            }
            drawer.Available = preferences?.TrayDrawer ?? true;
            if (home != null) home.Available = preferences?.TrayOverview ?? true;
            if (layout != null) layout.Available = preferences?.TrayLayout ?? true;
            if (fences != null) fences.Available = (preferences?.TrayFences ?? true) && (kinDeckAvailable?.Invoke() ?? true);
        };
    }
}
