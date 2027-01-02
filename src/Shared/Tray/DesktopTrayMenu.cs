using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace CoreKin.Desktop;

// Both apps compile these controls locally. Each supplies its own actions and palette.
internal abstract class DesktopTrayMenu : Forms.ContextMenuStrip
{
    private static readonly Color Paper = Color.FromArgb(35, 29, 41);
    private static readonly Color Ink = Color.FromArgb(244, 244, 240);
    private Color Accent { get; }
    private Color HeaderColor { get; }
    private Color HeaderHover { get; }
    private static readonly Color Muted = Color.FromArgb(198, 182, 201);
    private static readonly Color Line = Color.FromArgb(74, 61, 80);
    private static bool Contrast => Forms.SystemInformation.HighContrast;
    private readonly Icon _logo;
    private readonly Font _font = new("Segoe UI", 10f);
    private readonly Forms.Timer _motion = new() { Interval = 16 };
    protected Action RefreshState { get; set; } = () => { };
    private bool _switchClick;

    protected DesktopTrayMenu(string product, Color accent, Color header, Color hover)
    {
        _logo = DesktopTrayIcon.LoadIcon(product, product, 64);
        Accent = accent;
        HeaderColor = header;
        HeaderHover = hover;
        Font = _font;
        AccessibleName = product;
        ShowImageMargin = false;
        ShowCheckMargin = false;
        Renderer = new MenuRenderer();
        _motion.Tick += (_, _) =>
        {
            bool moving = false;
            foreach (var row in Items.OfType<Row>()) moving |= row.Advance();
            if (!moving) _motion.Stop();
        };
        Padding = new Forms.Padding(ScalePixels(6));
        BackColor = Contrast ? SystemColors.Menu : Paper;
        ForeColor = Contrast ? SystemColors.MenuText : Ink;
    }

    protected Row Add(string label, string glyph, Action action)
    {
        var item = new Row(this, label, glyph);
        item.Click += (_, _) => action();
        Items.Add(item);
        return item;
    }

    protected Row Switch(string label, string glyph, Action change)
    {
        var item = new Row(this, label, glyph) { IsSwitch = true };
        item.Click += (_, _) => Toggle(item, change);
        Items.Add(item);
        return item;
    }

    protected Row Header(Action action)
    {
        var row = Add(AccessibleName!, "", action);
        row.Logo = _logo;
        return row;
    }

    protected void Group(string name) => Items.Add(new Section(name, Accent));

    private void Toggle(Row item, Action change)
    {
        bool before = item.Checked;
        float start = item.Position;
        change();
        // Saving a preference can also change the available undo history.
        // Read the actual settings again in case Windows declined the change.
        RefreshState();
        if (!Visible) return;
        if (before != item.Checked && !Contrast && System.Windows.SystemParameters.ClientAreaAnimation)
        {
            item.BeginSlide(start);
            _motion.Start();
        }
        Invalidate();
    }

    private int ScalePixels(int value) => (int)Math.Round(value * DeviceDpi / 96d);

    protected override void OnOpening(CancelEventArgs e)
    {
        PrepareForDisplay();
        base.OnOpening(e);
    }

    internal void PrepareForDisplay()
    {
        _switchClick = false;
        foreach (var row in Items.OfType<Row>()) row.EndSlide();
        BackColor = Contrast ? SystemColors.Menu : Paper;
        ForeColor = Contrast ? SystemColors.MenuText : Ink;
        RefreshState();
        // ContextMenuStrip's built-in size calculation measures only the main
        // text of an owner-drawn item. Reserve space for switches and hints.
        var rows = Items.OfType<Row>().Where(row => row.Available).ToArray();
        int rowWidth = Math.Max(ScalePixels(286), rows.Max(row => row.MeasureContent().Width));
        foreach (var host in Items.OfType<Forms.ToolStripControlHost>()) host.Width = rowWidth;
        foreach (var row in rows) row.RowWidth = rowWidth;
        // Clear the previous opening's constraint before shrinking or growing.
        MaximumSize = Size.Empty;
        // Clear the previous opening's constraint before shrinking or growing.
        MaximumSize = Size.Empty;
        MinimumSize = new Size(rowWidth + Padding.Horizontal, 0);
        MaximumSize = MinimumSize;
        MaximumSize = MinimumSize;
        foreach (var section in Items.OfType<Section>()) section.RowWidth = rowWidth;
    }

    protected override void OnItemClicked(Forms.ToolStripItemClickedEventArgs e)
    {
        _switchClick = e.ClickedItem is Row { IsSwitch: true };
        base.OnItemClicked(e);
    }

    protected override void OnClosing(Forms.ToolStripDropDownClosingEventArgs e)
    {
        if (_switchClick && e.CloseReason == Forms.ToolStripDropDownCloseReason.ItemClicked)
            e.Cancel = true;
        _switchClick = false;
        base.OnClosing(e);
    }

    protected override void OnClosed(Forms.ToolStripDropDownClosedEventArgs e)
    {
        _motion.Stop();
        base.OnClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _motion.Dispose();
        base.Dispose(disposing);
        if (disposing)
        {
            _logo.Dispose();
            _font.Dispose();
        }
    }

    private sealed class Section(string label, Color accent) : Forms.ToolStripLabel(label)
    {
        private int Px(int n) => (int)Math.Round(n * (Owner?.DeviceDpi ?? 96) / 96d);
        internal int RowWidth;
        public override Size GetPreferredSize(Size constraint) => new(RowWidth, Math.Max(Px(25), Font.Height + Px(5)));
        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            using var small = new Font("Segoe UI Semibold", Font.SizeInPoints * .77f);
            var title = Text!.ToUpperInvariant();
            var flags = Forms.TextFormatFlags.NoPadding | Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.VerticalCenter;
            int w = Forms.TextRenderer.MeasureText(e.Graphics, title, small, Size.Empty, flags).Width;
            Forms.TextRenderer.DrawText(e.Graphics, title, small, new Rectangle(Px(12), Px(1), Width, Height),
                Contrast ? SystemColors.MenuText : accent, flags);
            using var rule = new Pen(Contrast ? SystemColors.MenuText : Line);
            e.Graphics.DrawLine(rule, Px(23) + w, Height / 2 + Px(1), Width - Px(12), Height / 2 + Px(1));
        }
    }

    protected sealed class Row(DesktopTrayMenu menu, string label, string glyph) : Forms.ToolStripMenuItem(label)
    {
        internal Icon? Logo;
        internal string Caption = "";
        internal string Hint = "";
        internal bool Destructive;
        internal bool IsSwitch;
        private long? _started;
        private float _from;
        private const float SlideMs = 145;
        internal float Position
        {
            get
            {
                float end = Checked ? 1 : 0;
                if (_started is not long start) return end;
                float remaining = Math.Max(0f, 1 - (Environment.TickCount64 - start) / SlideMs);
                return end + (_from - end) * remaining * remaining * remaining;
            }
        }

        internal void BeginSlide(float from)
        {
            _from = from;
            _started = Environment.TickCount64;
        }
        internal void EndSlide() => _started = null;
        internal bool Advance()
        {
            if (_started is not long start) return false;
            if (Environment.TickCount64 - start >= SlideMs) EndSlide();
            Invalidate();
            return _started != null;
        }

        private int Px(int n) => (int)Math.Round(n * (Owner?.DeviceDpi ?? 96) / 96d);

        internal int RowWidth;
        public override Size GetPreferredSize(Size constraint)
        {
            var size = MeasureContent();
            return new Size(Math.Max(RowWidth, size.Width), size.Height);
        }

        internal Size MeasureContent()
        {
            int width = Forms.TextRenderer.MeasureText(Text, Font).Width + Px(IsSwitch ? 107 : 64);
            if (!IsSwitch && Hint.Length > 0) width += Forms.TextRenderer.MeasureText(Hint, Font).Width;
            int height = Logo == null ? Math.Max(Px(35), Font.Height + Px(10)) : Math.Max(Px(66), 2 * Font.Height + Px(20));
            return new Size(Math.Max(Px(310), width), height);
        }

        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool active = Selected && Enabled;
            var ink = Contrast ? active ? SystemColors.HighlightText : Enabled ? SystemColors.MenuText : SystemColors.GrayText :
                !Enabled ? Color.FromArgb(134, 139, 143) : Destructive ? Color.FromArgb(245, 162, 158) : Ink;
            var secondary = Contrast || !Enabled ? ink : Muted;
            var rect = new Rectangle(Px(7), Px(2), Width - Px(9), Height - Px(4));
            if (rect.Width <= 0 || rect.Height <= 0) return;
            if (Contrast)
            {
                g.Clear(active ? SystemColors.Highlight : SystemColors.Menu);
            }
            else if (Logo != null)
            {
                using var fill = new LinearGradientBrush(rect, active ? menu.HeaderHover : menu.HeaderColor,
                    Color.FromArgb(33, 36, 38), 18f);
                g.FillRoundedRectangle(fill, rect, new Size(Px(20), Px(20)));
            }
            else if (active)
            {
                using var fill = new SolidBrush(Destructive ? Color.FromArgb(59, 38, 40) : Color.FromArgb(44, 49, 48));
                g.FillRoundedRectangle(fill, rect, new Size(Px(14), Px(14)));
            }

            void Draw(string? text, Font font, Color color, Rectangle bounds, Forms.TextFormatFlags alignment = Forms.TextFormatFlags.Left) =>
                Forms.TextRenderer.DrawText(g, text, font, bounds, color, alignment | Forms.TextFormatFlags.NoPadding |
                    Forms.TextFormatFlags.NoPrefix | Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.VerticalCenter |
                    Forms.TextFormatFlags.EndEllipsis);

            if (Logo != null)
            {
                g.DrawIcon(Logo, new Rectangle(Px(17), (Height - Px(40)) / 2, Px(40), Px(40)));
                using var title = new Font("Segoe UI Semibold", Font.SizeInPoints * 1.24f);
                using var caption = new Font(Font.FontFamily, Font.SizeInPoints * .90f);
                Draw(Text, title, ink, new Rectangle(Px(68), Px(4), Width - Px(157), Height/2));
                Draw(Caption, caption, Contrast ? ink : menu.Accent, new Rectangle(Px(68), Height/2 - Px(2), Width - Px(157), Height/2 - Px(5)));
                var pill = new Rectangle(Width - Px(83), (Height - Px(28))/2, Px(70), Px(28));
                if (!Contrast)
                {
                    using var fill = new SolidBrush(Color.FromArgb(active ? 48 : 22, Color.White));
                    g.FillRoundedRectangle(fill, pill, new Size(pill.Height, pill.Height));
                }
                Draw(Hint, caption, ink, pill, Forms.TextFormatFlags.HorizontalCenter);
                return;
            }

            using var symbol = new Font(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
                ? "Segoe Fluent Icons" : "Segoe MDL2 Assets", Font.SizeInPoints * 1.11f);
            Draw(glyph, symbol, Destructive || Contrast || !Enabled ? ink : active ? menu.Accent : Color.FromArgb(201, 214, 208),
                new Rectangle(Px(15), 0, Px(20), Height), Forms.TextFormatFlags.HorizontalCenter);
            int tail = IsSwitch ? Px(58) : Px(13);
            if (Hint.Length > 0)
            {
                using var hint = new Font(Font.FontFamily, Font.SizeInPoints * .86f);
                int width = Forms.TextRenderer.MeasureText(g, Hint, hint).Width;
                Draw(Hint, hint, secondary, new Rectangle(Width - Px(13) - width, 0, width, Height), Forms.TextFormatFlags.Right);
                tail += width + Px(8);
            }
            Draw(Text, Font, ink, new Rectangle(Px(46), 0, Width - Px(46) - tail, Height));
            if (!IsSwitch) return;

            var track = new Rectangle(Width - Px(47), (Height - Px(18)) / 2, Px(34), Px(18));
            var paint = Contrast ? ink : !Enabled ? Color.FromArgb(52, 54, 56) : Checked ? menu.Accent : Color.FromArgb(88, 94, 97);
            using var trackFill = new SolidBrush(paint);
            g.FillRoundedRectangle(trackFill, track, new Size(track.Height, track.Height));
            using var thumb = new SolidBrush(Contrast ? active ? SystemColors.Highlight : SystemColors.Menu :
                !Enabled ? Muted : Checked ? Color.FromArgb(21, 45, 31) : Ink);
            int dot = track.Height - 2 * Px(3);
            g.FillEllipse(thumb, track.Left + Px(3) + Position * (track.Width - track.Height), track.Top + Px(3), dot, dot);
        }
    }

    private sealed class MenuRenderer : Forms.ToolStripRenderer
    {
        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Contrast ? SystemColors.MenuText : Color.FromArgb(64, 68, 69));
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            int inset = (int)Math.Round(16 * (e.Item.Owner?.DeviceDpi ?? 96) / 96d);
            using var pen = new Pen(Contrast ? SystemColors.MenuText : Line);
            e.Graphics.DrawLine(pen, inset, e.Item.Height/2, e.Item.Width - inset, e.Item.Height/2);
        }
    }
}
