using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace KinDeck.App.Services;

public sealed class KinDeckTrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Font _font = new("Segoe UI", 10f);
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
        Action exitApp,
        Func<int>? getFenceCount = null,
        Func<bool>? getVisible = null,
        Func<bool>? getAllLocked = null,
        Func<bool>? getStartWithWindows = null,
        Action? toggleStartWithWindows = null,
        Func<IReadOnlyList<FenceSnapshotInfo>>? getSnapshots = null,
        Action<int>? restoreSnapshot = null)
    {
        _icon = BuildKinDeckIcon();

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

        var header = Add("KinDeck Fences", "", toggleVisible);
        header.Logo = _icon;
        Divide();
        Add("New fence", "\uE710", newFence);
        Add("New folder portal…", "\uE8B7", newPortalFence);
        Add("Auto-sort rules…", "\uE71C", openRules);
        var undoRow = Add("Undo layout change", "\uE7A7", () => restoreSnapshot?.Invoke(1));
        undoRow.Visible = restoreSnapshot != null;
        Divide();
        Add("Peek fences (Ctrl+Alt+Space)", "\uE7B3", peekFences);
        var visRow = Add("Hide fences", "\uED1A", toggleVisible);
        var lockRow = Add("Lock all fences", "\uE72E", toggleLockAll);
        var dblRow = Add("Double-click desktop hide/show", "\uE962", toggleDoubleClickDesktop);
        dblRow.IsCheckable = true;
        var startupRow = Add("Start with Windows", "\uE7F4", () => toggleStartWithWindows?.Invoke());
        startupRow.IsCheckable = true;
        startupRow.Visible = toggleStartWithWindows != null;
        Divide();
        Add("Sync theme from KinBar", "\uE790", syncThemeFromBridge);
        Divide();
        Add("Exit KinDeck", "\uE7E8", exitApp).Destructive = true;

        _menu.Opening += (_, _) =>
        {
            _menu.MinimumSize = new Size(header.GetPreferredSize(Size.Empty).Width + 8, 0);
            int count = getFenceCount?.Invoke() ?? 0;
            bool visible = getVisible?.Invoke() ?? true;
            bool locked = getAllLocked?.Invoke() ?? false;
            string noun = count == 1 ? "fence" : "fences";
            string state = !visible ? "Hidden" : locked ? "Locked" : "Visible";
            header.Caption = $"{count} {noun} · {state}";
            visRow.Text = visible ? "Hide fences" : "Show fences";
            visRow.Glyph = visible ? "\uED1A" : "\uE890";
            lockRow.Text = locked ? "Unlock all fences" : "Lock all fences";
            lockRow.Glyph = locked ? "\uE785" : "\uE72E";
            dblRow.IsChecked = getDoubleClickToggle();
            startupRow.IsChecked = getStartWithWindows?.Invoke() ?? false;
            if (undoRow.Visible)
            {
                int snapCount = getSnapshots?.Invoke().Count ?? 0;
                undoRow.Enabled = snapCount > 0;
                undoRow.Text = snapCount > 0 ? $"Undo layout change ({snapCount} saved)" : "Undo layout change";
            }
        };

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

    private static Icon BuildKinDeckIcon()
    {
        using var stream = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/KinDeck.App;component/Assets/KinDeck.ico")).Stream;
        using var icon = new Icon(stream, 32, 32);
        return (Icon)icon.Clone();
    }

    // Custom dark-glass menu row matching KinBar's CoreKin tray styling.
    private sealed class MenuRow(string label, string glyph) : WinForms.ToolStripMenuItem(label)
    {
        internal Icon? Logo;
        internal string Caption = "Desktop fences";
        internal string Glyph = glyph;
        internal bool Destructive;
        internal bool IsCheckable;
        internal bool IsChecked;

        private int Px(int n) => (int)Math.Round(n * (Owner?.DeviceDpi ?? 96) / 96d);

        public override Size GetPreferredSize(Size constraint) =>
            new(Math.Max(Px(276), WinForms.TextRenderer.MeasureText(Text, Font).Width + Px(82)),
                Math.Max(Px(Logo == null ? 36 : 62), Font.Height * (Logo == null ? 1 : 2) + Px(12)));

        protected override void OnPaint(WinForms.PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool active = Selected && Enabled;
            var accent = Destructive ? Color.FromArgb(255, 152, 165) : Color.FromArgb(168, 139, 255);
            var cyan = Color.FromArgb(128, 230, 255);
            var ink = Enabled ? Color.FromArgb(236, 244, 255) : Color.FromArgb(139, 156, 178);

            if (Logo != null || active)
            {
                var rect = new Rectangle(Px(5), Px(3), Width - Px(8), Height - Px(6));
                if (rect.Width > 0 && rect.Height > 0)
                {
                    using var fill = new LinearGradientBrush(
                        rect,
                        Destructive ? Color.FromArgb(101, 43, 60)
                            : active ? Color.FromArgb(52, 40, 96)
                            : Color.FromArgb(30, 38, 74),
                        active ? Color.FromArgb(28, 48, 78) : Color.FromArgb(20, 30, 56),
                        15f);
                    g.FillRoundedRectangle(fill, rect, new Size(Px(9), Px(9)));
                }
            }

            void Draw(string? text, Font font, Color color, int x, int y, int h, int rightPad = 0) =>
                WinForms.TextRenderer.DrawText(
                    g, text, font,
                    new Rectangle(x, y, Math.Max(1, Width - x - rightPad), h),
                    color,
                    WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.SingleLine |
                    WinForms.TextFormatFlags.NoPadding | WinForms.TextFormatFlags.NoPrefix);

            if (Logo != null)
            {
                g.DrawIcon(Logo, new Rectangle(Px(15), (Height - Px(32)) / 2, Px(32), Px(32)));
                using var title = new Font(Font, FontStyle.Bold);
                using var small = new Font(Font.FontFamily, 8.5f);
                Draw(Text, title, ink, Px(55), Px(6), Height / 2 - Px(4));
                Draw(Caption, small, cyan, Px(55), Height / 2, Height / 2 - Px(6));
            }
            else
            {
                using var symbol = new Font("Segoe MDL2 Assets", 10.5f);
                Draw(Glyph, symbol, Enabled ? accent : ink, Px(15), 0, Height);
                Draw(Text, Font, Destructive ? accent : ink, Px(46), 0, Height, IsCheckable ? Px(32) : Px(10));

                if (IsCheckable)
                {
                    int boxSize = Px(16);
                    var box = new Rectangle(Width - Px(28), (Height - boxSize) / 2, boxSize, boxSize);
                    using var pathBrush = new SolidBrush(IsChecked ? Color.FromArgb(168, 139, 255) : Color.FromArgb(30, 42, 66));
                    g.FillRoundedRectangle(pathBrush, box, new Size(Px(4), Px(4)));
                    using var borderPen = new Pen(IsChecked ? Color.FromArgb(196, 181, 253) : Color.FromArgb(84, 102, 132));
                    g.DrawRoundedRectangle(borderPen, box, new Size(Px(4), Px(4)));
                    if (IsChecked)
                    {
                        using var checkFont = new Font("Segoe MDL2 Assets", 8.5f, FontStyle.Bold);
                        WinForms.TextRenderer.DrawText(
                            g, "\uE73E", checkFont, box, Color.FromArgb(14, 18, 32),
                            WinForms.TextFormatFlags.HorizontalCenter | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.NoPadding);
                    }
                }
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
            using var pen = new Pen(Color.FromArgb(46, 62, 89));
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
        _icon.Dispose();
    }
}
