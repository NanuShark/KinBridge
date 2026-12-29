using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace KinDeck.App.Services;

public sealed class KinDeckTrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private bool _disposed;

    public KinDeckTrayService(
        Action newFence,
        Action newPortalFence,
        Action toggleVisible,
        Action toggleLockAll,
        Action syncThemeFromBridge,
        Action exitApp)
    {
        _icon = BuildKinDeckIcon();

        var menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            Padding = new WinForms.Padding(4),
            Renderer = new DarkMenuRenderer(),
            BackColor = Color.FromArgb(18, 24, 38),
            ForeColor = Color.FromArgb(241, 245, 249),
            Font = new Font("Segoe UI", 9.5f)
        };

        var title = new WinForms.ToolStripMenuItem("KinDeck Fences")
        {
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(241, 245, 249)
        };
        title.Click += (_, _) => toggleVisible();
        menu.Items.Add(title);

        menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem(menu, "New Fence", newFence);
        AddItem(menu, "New Folder Portal…", newPortalFence);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem(menu, "Show / Hide Fences", toggleVisible);
        AddItem(menu, "Lock / Unlock All Fences", toggleLockAll);
        AddItem(menu, "Sync Theme from KinBar", syncThemeFromBridge);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem(menu, "Exit KinDeck", exitApp);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "KinDeck Fences (CoreKin Technologies)",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => toggleVisible();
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

    private static Icon BuildKinDeckIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var bg = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), Color.FromArgb(128, 230, 255), Color.FromArgb(168, 139, 255), 45f);
            using var path = new GraphicsPath();
            const int r = 8;
            path.AddArc(1, 1, r, r, 180, 90);
            path.AddArc(23, 1, r, r, 270, 90);
            path.AddArc(23, 23, r, r, 0, 90);
            path.AddArc(1, 23, r, r, 90, 90);
            path.CloseFigure();
            g.FillPath(bg, path);

            using var panel = new SolidBrush(Color.FromArgb(215, 16, 22, 38));
            g.FillRectangle(panel, 6, 7, 9, 8);
            g.FillRectangle(panel, 17, 7, 9, 8);
            g.FillRectangle(panel, 6, 17, 20, 8);
        }
        return Icon.FromHandle(bmp.GetHicon());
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
                using var brush = new SolidBrush(Color.FromArgb(46, 36, 78));
                e.Graphics.FillRectangle(brush, new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2));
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
        public override Color MenuItemSelected => Color.FromArgb(46, 36, 78);
        public override Color SeparatorDark => Color.FromArgb(46, 62, 89);
        public override Color SeparatorLight => Color.Transparent;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
