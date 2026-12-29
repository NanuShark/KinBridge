using System.Drawing;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace KinDeck.App.Services;

public sealed class KinDeckTrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Font _menuFont;
    private readonly Font _titleFont;
    private readonly Icon _icon;
    private bool _disposed;

    public KinDeckTrayService(
        Action newFence,
        Action newPortalFence,
        Action peekFences,
        Action openRules,
        Func<bool> getDoubleClickToggle,
        Action toggleDoubleClickDesktop,
        Action toggleVisible,
        Action toggleLockAll,
        Action syncThemeFromBridge,
        Action exitApp)
    {
        _icon = BuildKinDeckIcon();
        _menuFont = new Font("Segoe UI", 9.5f);
        _titleFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);

        _menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = true,
            Padding = new WinForms.Padding(4),
            Renderer = new DarkMenuRenderer(),
            BackColor = Color.FromArgb(18, 24, 38),
            ForeColor = Color.FromArgb(241, 245, 249),
            Font = _menuFont
        };

        var title = new WinForms.ToolStripMenuItem("KinDeck Fences")
        {
            Font = _titleFont,
            ForeColor = Color.FromArgb(241, 245, 249)
        };
        title.Click += (_, _) => toggleVisible();
        _menu.Items.Add(title);

        _menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem(_menu, "New Fence", newFence);
        AddItem(_menu, "New Folder Portal…", newPortalFence);
        AddItem(_menu, "Auto-Sort Rules…", openRules);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem(_menu, "Peek Fences (Ctrl+Alt+Space)", peekFences);
        AddItem(_menu, "Show / Hide Fences", toggleVisible);
        AddItem(_menu, "Lock / Unlock All Fences", toggleLockAll);

        var dblClickItem = new WinForms.ToolStripMenuItem("Double-Click Desktop to Hide/Show")
        {
            ForeColor = Color.FromArgb(226, 232, 240),
            Padding = new WinForms.Padding(8, 4, 14, 4),
            CheckOnClick = true,
            Checked = getDoubleClickToggle()
        };
        dblClickItem.Click += (_, _) => toggleDoubleClickDesktop();
        _menu.Items.Add(dblClickItem);

        _menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem(_menu, "Sync Theme from KinBar", syncThemeFromBridge);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        AddItem(_menu, "Exit KinDeck", exitApp);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "KinDeck Fences (CoreKin Technologies)",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                SetForegroundWindow(_menu.Handle);
                _menu.Show(WinForms.Cursor.Position);
            }
        };
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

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
        using var stream = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/KinDeck.App;component/Assets/KinDeck.ico")).Stream;
        using var icon = new Icon(stream, 32, 32);
        return (Icon)icon.Clone();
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
        _menu.Dispose();
        _titleFont.Dispose();
        _menuFont.Dispose();
        _icon.Dispose();
    }
}
