using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using KinPulse.App.Models;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace KinPulse.App.Services;

public sealed class PulseTrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Font _font = new("Segoe UI", 10f);
    private readonly Icon _logoIcon;
    private Icon _trayIcon;
    private bool _lightTaskbar;
    private readonly System.Windows.Threading.Dispatcher _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    private bool _disposed;

    public PulseTrayService(
        PulseConfig config,
        Action toggleVisible,
        Action toggleLock,
        Action toggleAutoShowInGames,
        Action<PulseLayout> setLayout,
        Action<PulseAnchor> setAnchor,
        Action<PulseTransparency> setTransparency,
        Action<int> setReminderMinutes,
        Action<string> toggleReadout,
        Action resetSession,
        Action syncTheme,
        Action setupSensors,
        Action removeSensors,
        Func<bool> getStartWithWindows,
        Action toggleStartWithWindows,
        Action exitApp)
    {
        _logoIcon = LoadIcon("KinPulse", 32);
        _lightTaskbar = UsesLightTaskbar();
        _trayIcon = BuildTrayIcon(WinForms.SystemInformation.SmallIconSize.Width, _lightTaskbar);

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

        var header = Add("KinPulse HUD", "", toggleVisible);
        header.Logo = _logoIcon;
        Divide();
        var visRow = Add("Hide HUD (Ctrl+Alt+G)", "\uED1A", toggleVisible);
        var lockRow = Add("Lock click-through (Ctrl+Alt+L)", "\uE72E", toggleLock);
        lockRow.IsCheckable = true;
        var autoGameRow = Add("Auto-show in games", "\uE7FC", toggleAutoShowInGames);
        autoGameRow.IsCheckable = true;
        Divide();
        var pillRow = Add("Compact pill layout", "\uE8A9", () => setLayout(PulseLayout.CompactPill));
        pillRow.IsCheckable = true;
        var stackRow = Add("Corner stack layout", "\uF0E2", () => setLayout(PulseLayout.CornerStack));
        stackRow.IsCheckable = true;

        var posRow = new MenuRow("Position", "\uE707");
        posRow.DropDown = BuildSubmenu();
        var posItems = new (string Label, PulseAnchor Anchor)[]
        {
            ("Top-Left", PulseAnchor.TopLeft),
            ("Top-Center", PulseAnchor.TopCenter),
            ("Top-Right", PulseAnchor.TopRight),
            ("Bottom-Left", PulseAnchor.BottomLeft),
            ("Bottom-Right", PulseAnchor.BottomRight)
        };
        var posMap = new List<(MenuRow Row, PulseAnchor Anchor)>();
        foreach (var (lbl, anc) in posItems)
        {
            var r = new MenuRow(lbl, "\uE707") { IsCheckable = true };
            r.Click += (_, _) => setAnchor(anc);
            posRow.DropDown.Items.Add(r);
            posMap.Add((r, anc));
        }
        _menu.Items.Add(posRow);

        var transRow = new MenuRow("Transparency", "\uE793");
        transRow.DropDown = BuildSubmenu();
        var transItems = new (string Label, PulseTransparency Level)[]
        {
            ("Sheer", PulseTransparency.Sheer),
            ("Light", PulseTransparency.Light),
            ("Frosted", PulseTransparency.Frosted)
        };
        var transMap = new List<(MenuRow Row, PulseTransparency Level)>();
        foreach (var (lbl, lvl) in transItems)
        {
            var r = new MenuRow(lbl, "\uE793") { IsCheckable = true };
            r.Click += (_, _) => setTransparency(lvl);
            transRow.DropDown.Items.Add(r);
            transMap.Add((r, lvl));
        }
        _menu.Items.Add(transRow);

        var readoutsRow = new MenuRow("Readouts", "\uE9D9");
        readoutsRow.DropDown = BuildSubmenu();
        var readoutItems = new (string Label, string Key)[]
        {
            ("CPU", "cpu"),
            ("GPU", "gpu"),
            ("RAM", "ram"),
            ("Temperatures", "temps"),
            ("Clock", "clock"),
            ("Session timer", "session")
        };
        var readoutMap = new List<(MenuRow Row, string Key)>();
        foreach (var (lbl, key) in readoutItems)
        {
            var r = new MenuRow(lbl, "\uE9D9") { IsCheckable = true };
            r.Click += (_, _) => toggleReadout(key);
            readoutsRow.DropDown.Items.Add(r);
            readoutMap.Add((r, key));
        }
        _menu.Items.Add(readoutsRow);

        var remRow = new MenuRow("Playtime reminder", "\uE823");
        remRow.DropDown = BuildSubmenu();
        var remItems = new (string Label, int Mins)[]
        {
            ("Off", 0),
            ("1 hour", 60),
            ("2 hours", 120),
            ("3 hours", 180)
        };
        var remMap = new List<(MenuRow Row, int Mins)>();
        foreach (var (lbl, mins) in remItems)
        {
            var r = new MenuRow(lbl, "\uE823") { IsCheckable = true };
            r.Click += (_, _) => setReminderMinutes(mins);
            remRow.DropDown.Items.Add(r);
            remMap.Add((r, mins));
        }
        remRow.DropDown.Items.Add(new WinForms.ToolStripSeparator());
        var resetRow = new MenuRow("Reset session timer", "\uE72C");
        resetRow.Click += (_, _) => resetSession();
        remRow.DropDown.Items.Add(resetRow);
        _menu.Items.Add(remRow);

        Add("KinPulse settings", "\uE713", () => CoreKin.UI.Tokens.FolioPreferences.Open("KinPulse",
            ("Overlay", page =>
            {
                page.Toggle("Show HUD", config.IsVisible, toggleVisible);
                page.Toggle("Lock click-through", config.IsClickThrough, toggleLock);
                page.Toggle("Auto-show in games", config.AutoShowInGames, toggleAutoShowInGames);
                page.Row("Layout", config.Layout == PulseLayout.CompactPill ? "Compact pill" : "Corner stack",
                    () => setLayout(config.Layout == PulseLayout.CompactPill ? PulseLayout.CornerStack : PulseLayout.CompactPill));
                page.Row("Position", config.Anchor.ToString(), () => setAnchor(posItems[(Array.FindIndex(posItems, item => item.Anchor == config.Anchor) + 1) % posItems.Length].Anchor));
                page.Row("Transparency", config.Transparency.ToString(), () => setTransparency(transItems[(Array.FindIndex(transItems, item => item.Level == config.Transparency) + 1) % transItems.Length].Level));
            }),
            ("Metrics", page =>
            {
                foreach (var (label, key) in readoutItems)
                    page.Toggle(label, key switch
                    {
                        "cpu" => config.ShowCpu, "gpu" => config.ShowGpu, "ram" => config.ShowRam,
                        "temps" => config.ShowTemps, "clock" => config.ShowClock, _ => config.ShowSessionTimer
                    }, () => toggleReadout(key));
            }),
            ("Reminders", page =>
            {
                foreach (var (label, minutes) in remItems)
                    page.Row(label, config.ReminderMinutes == minutes ? "Selected" : "Select", () => setReminderMinutes(minutes));
                page.Row("Session timer", "Reset", resetSession);
            }),
            ("System", page =>
            {
                page.Row("Shared KinStudio finish", "Refresh", syncTheme);
                page.Toggle("Start with Windows", getStartWithWindows(), toggleStartWithWindows);
            })));

        var sensorRow = new MenuRow("CPU temp sensor", "\uE9CA");
        sensorRow.DropDown = BuildSubmenu();
        var repairSensorRow = new MenuRow("Setup / repair sensor bridge", "\uE90F");
        repairSensorRow.Click += (_, _) => setupSensors();
        var removeSensorRow = new MenuRow("Remove sensor task", "\uE74D");
        removeSensorRow.Click += (_, _) => removeSensors();
        sensorRow.DropDown.Items.Add(repairSensorRow);
        sensorRow.DropDown.Items.Add(removeSensorRow);
        _menu.Items.Add(sensorRow);

        Divide();
        Add("Sync theme from KinStudio", "\uE790", syncTheme);
        var startupRow = Add("Start with Windows", "\uE7F4", toggleStartWithWindows);
        startupRow.IsCheckable = true;
        Divide();
        Add("Exit KinPulse", "\uE7E8", exitApp).Destructive = true;

        _menu.Opening += (_, _) =>
        {
            _menu.MinimumSize = new Size(header.GetPreferredSize(Size.Empty).Width + 8, 0);
            string state = !config.IsVisible ? "Hidden" : config.IsClickThrough ? "Visible · Locked" : "Move mode";
            header.Caption = state;
            visRow.Text = config.IsVisible ? "Hide HUD (Ctrl+Alt+G)" : "Show HUD (Ctrl+Alt+G)";
            visRow.Glyph = config.IsVisible ? "\uED1A" : "\uE890";
            lockRow.IsChecked = config.IsClickThrough;
            autoGameRow.IsChecked = config.AutoShowInGames;
            pillRow.IsChecked = config.Layout == PulseLayout.CompactPill;
            stackRow.IsChecked = config.Layout == PulseLayout.CornerStack;
            startupRow.IsChecked = getStartWithWindows();
            foreach (var (r, anc) in posMap) r.IsChecked = config.Anchor == anc;
            foreach (var (r, lvl) in transMap) r.IsChecked = config.Transparency == lvl;
            foreach (var (r, mins) in remMap) r.IsChecked = config.ReminderMinutes == mins;
            foreach (var (r, key) in readoutMap)
            {
                r.IsChecked = key switch
                {
                    "cpu" => config.ShowCpu,
                    "gpu" => config.ShowGpu,
                    "ram" => config.ShowRam,
                    "temps" => config.ShowTemps,
                    "clock" => config.ShowClock,
                    "session" => config.ShowSessionTimer,
                    _ => true
                };
            }
        };

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "KinPulse Gaming HUD (CoreKin Technologies)",
            ContextMenuStrip = _menu,
            Visible = true
        };
        SystemEvents.UserPreferenceChanged += OnAppearanceChanged;
        SystemEvents.DisplaySettingsChanged += OnAppearanceChanged;
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                SetForegroundWindow(_menu.Handle);
                _menu.Show(WinForms.Cursor.Position);
            }
        };
    }

    private WinForms.ContextMenuStrip BuildSubmenu() => new()
    {
        ShowImageMargin = false,
        Padding = new WinForms.Padding(5),
        Renderer = new GlassRenderer(),
        BackColor = Color.FromArgb(14, 24, 41),
        ForeColor = Color.White,
        Font = _font
    };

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

    private void OnAppearanceChanged(object? sender, EventArgs e) =>
        _dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            bool light = UsesLightTaskbar();
            int size = WinForms.SystemInformation.SmallIconSize.Width;
            if (_lightTaskbar == light && _trayIcon.Width == size) return;
            var previous = _trayIcon;
            _trayIcon = BuildTrayIcon(size, light);
            _notifyIcon.Icon = _trayIcon;
            _lightTaskbar = light;
            previous.Dispose();
        });

    private static Icon BuildTrayIcon(int size, bool light) =>
        LoadIcon(light ? "KinPulse.TrayLight" : "KinPulse.TrayDark", size);

    private static Icon LoadIcon(string resource, int size)
    {
        using var stream = System.Windows.Application.GetResourceStream(
            new Uri($"pack://application:,,,/KinPulse.App;component/Assets/{resource}.ico")).Stream;
        using var icon = new Icon(stream, size, size);
        return (Icon)icon.Clone();
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private sealed class MenuRow(string label, string glyph) : WinForms.ToolStripMenuItem(label)
    {
        internal Icon? Logo;
        internal string Caption = "Gaming HUD";
        internal string Glyph = glyph;
        internal bool Destructive;
        internal bool IsCheckable;
        internal bool IsChecked;

        private int Px(int n) => (int)Math.Round(n * (Owner?.DeviceDpi ?? 96) / 96d);

        public override Size GetPreferredSize(Size constraint) =>
            new(Math.Max(Px(256), WinForms.TextRenderer.MeasureText(Text, Font).Width + Px(82)),
                Math.Max(Px(Logo == null ? 34 : 58), Font.Height * (Logo == null ? 1 : 2) + Px(12)));

        protected override void OnPaint(WinForms.PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool active = Selected && Enabled;
            var accent = Destructive ? Color.FromArgb(255, 152, 165) : Color.FromArgb(128, 230, 255);
            var ink = Enabled ? Color.FromArgb(236, 244, 255) : Color.FromArgb(139, 156, 178);

            if (Logo != null || active)
            {
                var rect = new Rectangle(Px(4), Px(2), Width - Px(8), Height - Px(4));
                if (rect.Width > 0 && rect.Height > 0)
                {
                    using var fill = new LinearGradientBrush(
                        rect,
                        Destructive ? Color.FromArgb(101, 43, 60)
                            : active ? Color.FromArgb(30, 56, 92)
                            : Color.FromArgb(22, 36, 62),
                        active ? Color.FromArgb(44, 38, 86) : Color.FromArgb(18, 28, 52),
                        15f);
                    g.FillRoundedRectangle(fill, rect, new Size(Px(8), Px(8)));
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
                g.DrawIcon(Logo, new Rectangle(Px(14), (Height - Px(30)) / 2, Px(30), Px(30)));
                using var title = new Font(Font, FontStyle.Bold);
                using var small = new Font(Font.FontFamily, 8.5f);
                Draw(Text, title, ink, Px(52), Px(5), Height / 2 - Px(3));
                Draw(Caption, small, accent, Px(52), Height / 2, Height / 2 - Px(5));
            }
            else
            {
                using var symbol = new Font("Segoe MDL2 Assets", 10f);
                Draw(Glyph, symbol, Enabled ? accent : ink, Px(14), 0, Height);
                Draw(Text, Font, Destructive ? accent : ink, Px(44), 0, Height, (IsCheckable || HasDropDownItems) ? Px(32) : Px(10));

                if (IsCheckable)
                {
                    int boxSize = Px(16);
                    var box = new Rectangle(Width - Px(26), (Height - boxSize) / 2, boxSize, boxSize);
                    using var fill = new SolidBrush(IsChecked ? Color.FromArgb(128, 230, 255) : Color.FromArgb(30, 42, 66));
                    g.FillRoundedRectangle(fill, box, new Size(Px(4), Px(4)));
                    using var border = new Pen(IsChecked ? Color.FromArgb(180, 240, 255) : Color.FromArgb(84, 102, 132));
                    g.DrawRoundedRectangle(border, box, new Size(Px(4), Px(4)));
                    if (IsChecked)
                    {
                        using var checkFont = new Font("Segoe MDL2 Assets", 8.5f, FontStyle.Bold);
                        WinForms.TextRenderer.DrawText(
                            g, "\uE73E", checkFont, box, Color.FromArgb(10, 20, 36),
                            WinForms.TextFormatFlags.HorizontalCenter | WinForms.TextFormatFlags.VerticalCenter | WinForms.TextFormatFlags.NoPadding);
                    }
                }
                else if (HasDropDownItems)
                {
                    using var chev = new Font("Segoe MDL2 Assets", 8.5f);
                    Draw("\uE76C", chev, Color.FromArgb(160, 180, 205), Width - Px(22), 0, Height);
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
        SystemEvents.UserPreferenceChanged -= OnAppearanceChanged;
        SystemEvents.DisplaySettingsChanged -= OnAppearanceChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _font.Dispose();
        _trayIcon.Dispose();
        _logoIcon.Dispose();
    }
}
