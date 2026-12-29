using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using WinForms = System.Windows.Forms;

namespace KinBar.App.Services;

/// <summary>
/// System tray companion icon with single-click open, sleek dark menu chrome, and upgraded controls.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private bool _disposed;

    public TrayIconService(
        Action openDrawer,
        Action openSettings,
        Action cycleTheme,
        Action relinkAll,
        Action exitApp,
        Action? openHomeOverview = null,
        string? configFolder = null,
        Action? restartApp = null,
        Action? toggleKinDeck = null)
    {
        _trayIcon = BuildCoreKinIcon();

        var menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            Padding = new WinForms.Padding(4),
            Renderer = new DarkMenuRenderer(),
            BackColor = Color.FromArgb(18, 24, 38),
            ForeColor = Color.FromArgb(241, 245, 249),
            Font = new Font("Segoe UI", 9.5f)
        };

        var settingsItem = new WinForms.ToolStripMenuItem("KinBar Control Center")
        {
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(241, 245, 249)
        };
        settingsItem.Click += (_, _) => openSettings();
        menu.Items.Add(settingsItem);

        AddItem(menu, "App Drawer", openDrawer);
        if (openHomeOverview is not null)
            AddItem(menu, "KinDesk Overview", openHomeOverview);
        if (toggleKinDeck is not null)
            AddItem(menu, "KinDeck Fences (Toggle / Launch)", toggleKinDeck);

        menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem(menu, "Cycle Theme Preset", cycleTheme);
        AddItem(menu, "Re-link All Widgets", relinkAll);

        if (!string.IsNullOrWhiteSpace(configFolder))
        {
            AddItem(menu, "Open Config Folder", () =>
            {
                try
                {
                    if (Directory.Exists(configFolder))
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{configFolder}\"") { UseShellExecute = true });
                }
                catch { }
            });
        }

        menu.Items.Add(new WinForms.ToolStripSeparator());
        if (restartApp is not null)
            AddItem(menu, "Restart KinBar", restartApp);
        AddItem(menu, "Exit KinBar", exitApp);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "KinBar (CoreKin Technologies)",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                openSettings();
        };
        _notifyIcon.DoubleClick += (_, _) => openSettings();
    }

    private static void AddItem(WinForms.ContextMenuStrip menu, string text, Action action)
    {
        var item = new WinForms.ToolStripMenuItem(text)
        {
            ForeColor = Color.FromArgb(226, 232, 240),
            Padding = new WinForms.Padding(8, 4, 14, 4)
        };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private sealed class DarkMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }

        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(52, 70, 99));
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected)
            {
                using var brush = new SolidBrush(Color.FromArgb(36, 52, 78));
                var rect = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
                e.Graphics.FillRectangle(brush, rect);
            }
            else
            {
                base.OnRenderMenuItemBackground(e);
            }
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(46, 62, 89));
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }
    }

    private sealed class DarkColorTable : WinForms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(18, 24, 38);
        public override Color MenuBorder => Color.FromArgb(52, 70, 99);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Color.FromArgb(36, 52, 78);
        public override Color SeparatorDark => Color.FromArgb(46, 62, 89);
        public override Color SeparatorLight => Color.Transparent;
    }

    private static Icon BuildCoreKinIcon()
    {
        using var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/KinBar.ico")).Stream;
        using var icon = new Icon(stream, 32, 32);
        return (Icon)icon.Clone();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
