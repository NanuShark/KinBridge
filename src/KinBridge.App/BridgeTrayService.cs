using System.Drawing;
using System.Drawing.Drawing2D;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace KinBridge.Manager;

internal sealed class BridgeTrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Font _font = new("Segoe UI", 10f);
    private Icon _icon;
    private bool _lightTaskbar;
    private readonly Icon _headerIcon;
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
        _lightTaskbar = UsesLightTaskbar();
        _icon = BuildTrayIcon(WinForms.SystemInformation.SmallIconSize.Width, _lightTaskbar);
        _headerIcon = BuildIcon(64);

        _menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            Padding = new WinForms.Padding(6),
            Renderer = new GlassRenderer(),
            BackColor = MenuBackground,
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
        header.Logo = _headerIcon;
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
        if (_disposed) return;
        RefreshAppearance();
        _notifyIcon.Visible = true;
    }

    internal void Hide()
    {
        if (!_disposed) _notifyIcon.Visible = false;
    }

    private static readonly Color MenuBackground = Color.FromArgb(22, 23, 27);
    private static readonly Color SecondaryText = Color.FromArgb(192, 191, 196);

    // Windows lets the taskbar and app windows use different colours.
    private static bool UsesLightTaskbar()
    {
        if (WinForms.SystemInformation.HighContrast)
            return SystemColors.Window.GetBrightness() > .5f;
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0) is 1;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return false;
        }
    }

    internal void RefreshAppearance()
    {
        if (_disposed) return;
        bool light = UsesLightTaskbar();
        int size = WinForms.SystemInformation.SmallIconSize.Width;
        if (_lightTaskbar == light && _icon.Width == size) return;
        var previous = _icon;
        _icon = BuildTrayIcon(size, light);
        _notifyIcon.Icon = _icon;
        _lightTaskbar = light;
        previous.Dispose();
    }

    internal static Icon BuildIcon(int size) => LoadIcon("KinBridge", size);

    internal static Icon BuildTrayIcon(int size, bool lightTaskbar) =>
        LoadIcon(lightTaskbar ? "KinBridge.TrayLight" : "KinBridge.TrayDark", size);

    private static Icon LoadIcon(string resource, int size)
    {
        var res = System.Windows.Application.GetResourceStream(
            new Uri($"pack://application:,,,/KinBridge.App;component/Assets/{resource}.ico"))
            ?? throw new InvalidOperationException($"Missing icon resource: {resource}.ico");
        using var stream = res.Stream;
        using var icon = new Icon(stream, size, size);
        return (Icon)icon.Clone();
    }

    private sealed class MenuRow(string label, string glyph) : WinForms.ToolStripMenuItem(label)
    {
        private static readonly string GlyphFontFamily = ResolveGlyphFontFamily();
        private static readonly Font SharedTitleFont = new("Segoe UI", 10f, FontStyle.Bold);
        private static readonly Font SharedSmallFont = new("Segoe UI", 8.5f);
        private static readonly Font SharedGlyphFont = new(GlyphFontFamily, 11f);

        private static string ResolveGlyphFontFamily()
        {
            try
            {
                using var fonts = new System.Drawing.Text.InstalledFontCollection();
                foreach (var family in fonts.Families)
                {
                    if (string.Equals(family.Name, "Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase))
                        return "Segoe Fluent Icons";
                }
            }
            catch { }
            return "Segoe MDL2 Assets";
        }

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
            var accent = Destructive ? Color.FromArgb(255, 152, 165) : Color.FromArgb(250, 211, 153);
            var ink = Enabled ? Color.FromArgb(248, 246, 239) : SecondaryText;

            if (Logo != null || active)
            {
                var rect = new Rectangle(Px(5), Px(3), Width - Px(8), Height - Px(6));
                if (rect.Width > 0 && rect.Height > 0)
                {
                    using var fill = new LinearGradientBrush(
                        rect,
                        Destructive ? Color.FromArgb(101, 43, 60)
                            : active ? Color.FromArgb(73, 62, 47)
                            : Color.FromArgb(47, 46, 49),
                        active ? Color.FromArgb(44, 43, 39) : MenuBackground,
                        15f);
                    g.FillRoundedRectangle(fill, rect, new Size(Px(9), Px(9)));
                }
            }

            if (Logo != null)
            {
                g.DrawIcon(Logo, new Rectangle(Px(16), (Height - Px(30)) / 2, Px(30), Px(30)));
                WinForms.TextRenderer.DrawText(g, Text, SharedTitleFont,
                    new Rectangle(Px(56), Px(10), Width - Px(66), Px(22)), ink,
                    WinForms.TextFormatFlags.Left | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.NoPrefix);
                WinForms.TextRenderer.DrawText(g, Caption, SharedSmallFont,
                    new Rectangle(Px(56), Px(32), Width - Px(66), Px(18)),
                    SecondaryText,
                    WinForms.TextFormatFlags.Left | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.NoPrefix);
            }
            else
            {
                WinForms.TextRenderer.DrawText(g, Glyph, SharedGlyphFont,
                    new Rectangle(Px(12), 0, Px(24), Height), active ? accent : SecondaryText,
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
            using var bg = new SolidBrush(MenuBackground);
            e.Graphics.FillRectangle(bg, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(72, 246, 220, 183));
            e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(40, 246, 220, 183));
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
        _headerIcon.Dispose();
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
