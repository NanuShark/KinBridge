using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace KinBridge.Manager;

internal sealed class BridgeTrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Font _font = new("Segoe UI", 10f);
    private readonly Icon _icon;
    private bool _disposed;

    internal BridgeTrayService(
        Action openWindow,
        Action openDiagnostics,
        Action checkUpdates,
        Action launchEnabledApps,
        Action restoreTaskbar,
        Action exitApp,
        Func<string> getSubtitle)
    {
        _icon = BuildIcon();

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

        var header = Add("KinBridge", "", openWindow);
        header.Logo = _icon;
        Divide();
        Add("Open KinBridge", "\uE8A7", openWindow);
        Add("Check for updates", "\uE72C", checkUpdates);
        Add("Diagnostics", "\uE9D9", openDiagnostics);
        Divide();
        Add("Launch enabled apps", "\uE768", launchEnabledApps);
        Add("Restore Windows taskbar", "\uE777", restoreTaskbar);
        Divide();
        Add("Exit KinBridge", "\uE7E8", exitApp).Destructive = true;

        _menu.Opening += (_, _) =>
        {
            _menu.MinimumSize = new Size(header.GetPreferredSize(Size.Empty).Width + 8, 0);
            header.Caption = getSubtitle();
        };

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "KinBridge · CoreKin Suite",
            ContextMenuStrip = _menu,
            Visible = false
        };
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                openWindow();
        };
    }

    internal void Show()
    {
        if (!_disposed) _notifyIcon.Visible = true;
    }

    internal void Hide()
    {
        if (!_disposed) _notifyIcon.Visible = false;
    }

    private static Icon BuildIcon()
    {
        using var stream = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/KinBridge.App;component/Assets/KinBridge.ico")).Stream;
        using var icon = new Icon(stream, 32, 32);
        return (Icon)icon.Clone();
    }

    private sealed class MenuRow(string label, string glyph) : WinForms.ToolStripMenuItem(label)
    {
        internal Icon? Logo;
        internal string Caption = "Suite Hub";
        internal string Glyph = glyph;
        internal bool Destructive;

        private int Px(int n) => (int)Math.Round(n * (Owner?.DeviceDpi ?? 96) / 96d);

        public override Size GetPreferredSize(Size constraint) =>
            new(Math.Max(Px(264), WinForms.TextRenderer.MeasureText(Text, Font).Width + Px(78)),
                Math.Max(Px(Logo == null ? 36 : 62), Font.Height * (Logo == null ? 1 : 2) + Px(12)));

        protected override void OnPaint(WinForms.PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool active = Selected && Enabled;
            var accent = Destructive ? Color.FromArgb(255, 152, 165) : Color.FromArgb(120, 223, 255);
            var ink = Enabled ? Color.FromArgb(236, 244, 255) : Color.FromArgb(139, 156, 178);

            if (Logo != null || active)
            {
                var rect = new Rectangle(Px(5), Px(3), Width - Px(8), Height - Px(6));
                if (rect.Width > 0 && rect.Height > 0)
                {
                    using var fill = new LinearGradientBrush(
                        rect,
                        Destructive ? Color.FromArgb(101, 43, 60)
                            : active ? Color.FromArgb(30, 72, 110)
                            : Color.FromArgb(24, 42, 74),
                        active ? Color.FromArgb(24, 48, 82) : Color.FromArgb(16, 28, 52),
                        15f);
                    g.FillRoundedRectangle(fill, rect, new Size(Px(9), Px(9)));
                }
            }

            if (Logo != null)
            {
                g.DrawIcon(Logo, new Rectangle(Px(16), (Height - Px(30)) / 2, Px(30), Px(30)));
                using var titleFont = new Font(Font, FontStyle.Bold);
                using var smallFont = new Font("Segoe UI", 8.5f);
                WinForms.TextRenderer.DrawText(g, Text, titleFont,
                    new Rectangle(Px(56), Px(10), Width - Px(66), Px(22)), ink,
                    WinForms.TextFormatFlags.Left | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.NoPrefix);
                WinForms.TextRenderer.DrawText(g, Caption, smallFont,
                    new Rectangle(Px(56), Px(32), Width - Px(66), Px(18)),
                    Color.FromArgb(166, 183, 209),
                    WinForms.TextFormatFlags.Left | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.NoPrefix);
            }
            else
            {
                using var glyphFont = new Font("Segoe Fluent Icons", 11f);
                WinForms.TextRenderer.DrawText(g, Glyph, glyphFont,
                    new Rectangle(Px(12), 0, Px(24), Height), active ? accent : Color.FromArgb(166, 183, 209),
                    WinForms.TextFormatFlags.HorizontalCenter | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.NoPrefix);
                WinForms.TextRenderer.DrawText(g, Text, Font,
                    new Rectangle(Px(42), 0, Width - Px(52), Height), active && Destructive ? accent : ink,
                    WinForms.TextFormatFlags.Left | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.NoPrefix);
            }
        }
    }

    private sealed class GlassRenderer : WinForms.ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
        {
            using var bg = new SolidBrush(Color.FromArgb(14, 24, 41));
            e.Graphics.FillRectangle(bg, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(72, 166, 199, 255));
            e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(40, 166, 199, 255));
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _notifyIcon.Visible = false; } catch { }
        _notifyIcon.Dispose();
        _menu.Dispose();
        _font.Dispose();
        _icon.Dispose();
    }
}

internal static class GraphicsExtensions
{
    internal static void FillRoundedRectangle(this Graphics g, Brush brush, Rectangle rect, Size radius)
    {
        using var path = new GraphicsPath();
        int dW = Math.Max(1, radius.Width * 2);
        int dH = Math.Max(1, radius.Height * 2);
        path.AddArc(rect.Left, rect.Top, dW, dH, 180, 90);
        path.AddArc(rect.Right - dW, rect.Top, dW, dH, 270, 90);
        path.AddArc(rect.Right - dW, rect.Bottom - dH, dW, dH, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - dH, dW, dH, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
    }
}
