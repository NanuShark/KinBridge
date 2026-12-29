using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using WinForms = System.Windows.Forms;

namespace KinBar.App.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Font _font = new("Segoe UI", 10f);
    private readonly Icon _trayIcon;
    private bool _disposed;

    public TrayIconService(
        Action openDrawer, Action openSettings, Action cycleTheme, Action relinkAll, Action exitApp,
        Func<bool> preview, Action<bool> setPreview, Func<bool> trial,
        Action? openHomeOverview = null, string? configFolder = null,
        Action? restartApp = null, Action? toggleKinDeck = null)
    {
        using var stream = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/KinBar.App;component/Assets/KinBar.ico")).Stream;
        using var icon = new Icon(stream, 32, 32);
        _trayIcon = (Icon)icon.Clone();

        _menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            Padding = new WinForms.Padding(6),
            Renderer = new GlassRenderer(),
            BackColor = Color.FromArgb(14, 24, 41),
            ForeColor = Color.White,
            Font = _font
        };

        MenuRow Add(string label, string glyph, Action action)
        {
            var item = new MenuRow(label, glyph);
            item.Click += (_, _) => action();
            _menu.Items.Add(item);
            return item;
        }

        void Divide() => _menu.Items.Add(new WinForms.ToolStripSeparator());

        var header = Add("KinBar Control Center", "", openSettings);
        header.Logo = _trayIcon;
        var mode = Add("Replace Windows taskbar", "\uE7F4", () => setPreview(!preview()));
        _menu.Opening += (_, _) =>
        {
            _menu.MinimumSize = new Size(header.GetPreferredSize(Size.Empty).Width + 4, 0);
            bool safe = preview();
            header.Caption = trial() ? "Temporary test" : safe ? "Safe preview" : "Replacement active";
            mode.Text = safe ? "Replace Windows taskbar" : "Restore Windows taskbar";
            mode.Enabled = !trial();
            mode.ToolTipText = trial() ? "Install KinBar to enable replacement." :
                safe ? "For this session only. Ctrl+Alt+Shift+K restores Windows." : "Return to safe preview.";
        };
        Divide();
        Add("App drawer", "\uE71D", openDrawer);
        if (openHomeOverview != null) Add("KinDesk overview", "\uE7F3", openHomeOverview);
        if (toggleKinDeck != null) Add("Toggle KinDeck fences", "\uE8A9", toggleKinDeck);
        Divide();
        Add("Next theme", "\uE790", cycleTheme);
        Add("Re-link all widgets", "\uE71B", relinkAll);
        if (!string.IsNullOrWhiteSpace(configFolder))
            Add("Open settings folder", "\uE838", () =>
            {
                try { Process.Start(new ProcessStartInfo(configFolder) { UseShellExecute = true }); }
                catch (Exception error) { WinForms.MessageBox.Show(error.Message, "KinBar"); }
            });
        Divide();
        if (restartApp != null) Add("Restart KinBar", "\uE777", restartApp);
        Add("Exit KinBar", "\uE7E8", exitApp).Destructive = true;

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon, Text = "KinBar", ContextMenuStrip = _menu, Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) openSettings();
        };
    }

    // Keep native menu navigation, accessibility and Windows tray positioning.
    private sealed class MenuRow(string label, string glyph) : WinForms.ToolStripMenuItem(label)
    {
        internal Icon? Logo;
        internal string Caption = "Safe preview";
        internal bool Destructive;
        private int Px(int n) => (int)Math.Round(n * (Owner?.DeviceDpi ?? 96) / 96d);
        public override Size GetPreferredSize(Size constraint) =>
            new(Math.Max(Px(264), WinForms.TextRenderer.MeasureText(Text, Font).Width + Px(68)),
                Math.Max(Px(Logo == null ? 35 : 62), Font.Height * (Logo == null ? 1 : 2) + Px(12)));

        protected override void OnPaint(WinForms.PaintEventArgs e)
        {
            var g = e.Graphics;
            bool active = Selected && Enabled;
            var accent = Destructive ? Color.FromArgb(255, 152, 165) : Color.FromArgb(116, 221, 255);
            var ink = Enabled ? Color.FromArgb(236, 244, 255) : Color.FromArgb(139, 156, 178);
            if (Logo != null || active)
            {
                var rect = new Rectangle(Px(5), Px(3), Width - Px(8), Height - Px(6));
                if (rect.Width > 0 && rect.Height > 0)
                {
                    using var fill = new LinearGradientBrush(rect,
                        Destructive ? Color.FromArgb(101, 43, 60) : active ? Color.FromArgb(31, 92, 131) : Color.FromArgb(26, 62, 96),
                        active ? Color.FromArgb(34, 54, 82) : Color.FromArgb(23, 38, 63), 15f);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillRoundedRectangle(fill, rect, new Size(Px(9), Px(9)));
                }
            }
            void Draw(string? text, Font font, Color color, int x, int y, int h) =>
                WinForms.TextRenderer.DrawText(g, text, font, new Rectangle(x, y, Width - x, h), color,
                    WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.SingleLine |
                    WinForms.TextFormatFlags.NoPadding | WinForms.TextFormatFlags.NoPrefix);
            if (Logo != null)
            {
                g.DrawIcon(Logo, new Rectangle(Px(15), (Height - Px(32)) / 2, Px(32), Px(32)));
                using var title = new Font(Font, FontStyle.Bold);
                using var small = new Font(Font.FontFamily, 8.5f);
                Draw(Text, title, ink, Px(55), Px(6), Height / 2 - Px(4));
                Draw(Caption, small, accent, Px(55), Height / 2, Height / 2 - Px(6));
            }
            else
            {
                using var symbol = new Font("Segoe MDL2 Assets", 11f);
                Draw(glyph, symbol, Enabled ? accent : ink, Px(15), 0, Height);
                Draw(Text, Font, Destructive ? accent : ink, Px(46), 0, Height);
            }
        }
    }

    private sealed class GlassRenderer : WinForms.ToolStripRenderer
    {
        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(72, 102, 131));
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(43, 62, 83));
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _font.Dispose();
        _trayIcon.Dispose();
    }
}