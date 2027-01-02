using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CoreKin.Desktop;
using KinBar.App.Services;
using KinBar.App.Windows;
using KinBar.Core.Models;
using KinBar.Core.Services;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace KinBar.Verification;

internal static partial class Program
{
    // No shell icon, app startup, taskbar coordinator or settings persistence.
    private static int VerifyKinBarReview(bool render)
    {
        EnsureAppResources();
        static void Require(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("KinBar review failed for " + name);
        }

        bool preview = true, trial = false, deck = true;
        var actions = new List<string>();
        using var menu = new KinBarTrayMenu(
            () => actions.Add("drawer"), () => actions.Add("settings"), () => actions.Add("theme"),
            () => actions.Add("relink"), () => actions.Add("exit"), () => preview, value => preview = value,
            () => trial, () => actions.Add("overview"), () => actions.Add("folder"), () => actions.Add("restart"),
            () => actions.Add("fences"), () => deck, new KinBarConfig(), _ => actions.Add("finish"));

        var rows = menu.Items.OfType<Forms.ToolStripMenuItem>().ToArray();
        Forms.ToolStripMenuItem Find(string text) => rows.Single(row => row.Text == text);
        void Layout(string name)
        {
            menu.PrepareForDisplay();
            menu.Size = menu.GetPreferredSize(Drawing.Size.Empty);
            menu.PerformLayout();
            foreach (var row in rows.Where(row => row.Available))
            {
                Require(row.Width == rows[0].Width, row.Text + " header alignment");
                Require(menu.ClientSize.Width - row.Bounds.Right >= 0 &&
                    menu.ClientSize.Width - row.Bounds.Right <= menu.Padding.Horizontal, row.Text + " margin");
                Require(row.Width >= row.GetPreferredSize(Drawing.Size.Empty).Width, row.Text + " width");
            }
            if (!render) return;
            using var image = new Drawing.Bitmap(menu.Width, menu.Height);
            menu.DrawToBitmap(image, new Drawing.Rectangle(Drawing.Point.Empty, image.Size));
            image.Save(name + ".png", Drawing.Imaging.ImageFormat.Png);
        }

        Layout("Preview");
        foreach (var row in rows.Where(row => row.Text != "Replace Windows taskbar")) row.PerformClick();
        Require(actions.SequenceEqual(["settings", "drawer", "overview", "fences", "theme", "relink", "folder", "restart", "exit"]), "actions");
        Find("Replace Windows taskbar").PerformClick();
        Require(!preview, "replacement");
        Layout("Replacement");
        Find("Restore Windows taskbar").PerformClick();
        Require(preview, "restore");
        trial = true;
        deck = false;
        Layout("Trial");
        Require(!Find("Toggle KinDeck fences").Available, "standalone");
        var replace = Find("Replace Windows taskbar");
        Require(!replace.Enabled, "trial protection");
        replace.PerformClick();
        Require(preview, "trial stays in preview");

        foreach (int size in new[] { 16, 20, 24, 28, 32, 36, 40, 48, 64 })
        {
            using var dark = DesktopTrayIcon.LoadTrayIcon("KinBar", size, false);
            using var light = DesktopTrayIcon.LoadTrayIcon("KinBar", size, true);
            Require(dark.Width == size && light.Width == size, $"tray icon size {size}");
            using var a = dark.ToBitmap();
            using var b = light.ToBitmap();
            Require(a.GetPixel(size / 2, size / 2).R > b.GetPixel(size / 2, size / 2).R, "tray contrast " + size);
            if (!render || size != 48) continue;
            a.Save("TrayDark.png", Drawing.Imaging.ImageFormat.Png);
            b.Save("TrayLight.png", Drawing.Imaging.ImageFormat.Png);
        }

        void Capture(FrameworkElement view, string name, int width, int height)
        {
            var size = new Size(width, height);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
            if (!render) return;
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(name + ".png");
            png.Save(file);
        }

        var setup = new SetupWindow();
        var content = (FrameworkElement)setup.Content;
        Capture(content, "Welcome", 880, 610);
        var actionsPanel = (StackPanel)setup.FindName("Actions");
        ((Button)actionsPanel.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Capture(content, "Setup", 880, 610);
        Require(actionsPanel.Visibility == Visibility.Collapsed && ((StackPanel)setup.FindName("Choices")).Visibility == Visibility.Visible, "setup navigation");
        var rail = (StackPanel)setup.FindName("Rail");
        var choices = (StackPanel)setup.FindName("Choices");
        var footer = (StackPanel)((TextBlock)setup.FindName("Hint")).Parent;
        var grid = (Grid)rail.Parent;
        Rect Bounds(FrameworkElement part) => part.TransformToAncestor(grid).TransformBounds(new Rect(part.RenderSize));
        foreach (var layout in new[] { "Unified", "Floating", "Fusion" })
        {
            ((RadioButton)setup.FindName(layout)).IsChecked = true;
            content.UpdateLayout();
            Require(Bounds(rail).Top >= Bounds(choices).Bottom && Bounds(rail).Bottom <= Bounds(footer).Top &&
                Bounds(footer).Bottom <= grid.ActualHeight + 0.1 && Bounds(rail).Left >= 0 && Bounds(rail).Right <= grid.ActualWidth,
                layout + " setup spacing");
        }
        setup.Close();

        using var media = new SmtcMediaService();
        using var clip = new ClipboardHistoryService();
        using var state = new CenterState(new KinBarConfig());
        var hub = new KinBar.App.Capsules.CenterHubWidgetView(state, media, clip, _ => { }, () => { }, _ => { }, _ => { }, _ => { });
        var theme = new CoreKin.UI.Tokens.ThemeManager { GlassOpacity = 94, WallpaperEdges = false };
        theme.ApplyTheme(CoreKin.UI.Tokens.ThemePreset.FolioPorcelain, Application.Current.Resources);
        state.Config.ActiveTheme = CoreKin.UI.Tokens.ThemePreset.FolioPorcelain;
        var folioDock = new LinkedDockWindow();
        var clock = new KinBar.App.Capsules.ClockWidgetView(theme, true, _ => {}, () => {}, () => {}, _ => {}, () => {});
        var prism = new KinBar.App.Capsules.CenterHubWidgetView(state, media, clip, _ => {}, () => {}, _ => {}, _ => {}, _ => {});
        folioDock.SetLinkedWidgets([("clock", clock), ("drawer", new KinBar.App.Capsules.DrawerWidgetView(_ => {})),
            ("center", prism), ("apps", new TextBlock { Text = "Apps" }), ("network", new TextBlock { Text = "Network" })], true);
        var railPanel = (StackPanel)folioDock.FindName("FolioRail");
        Require(railPanel.Children.Count == 3 && railPanel.Children[0] == prism, "Prism precedes the launcher and status groups");
        Require(railPanel.Children.OfType<Border>().All(b => b.Height == 52 && b.CornerRadius.TopLeft == 26), "Folio pill geometry");
        Require(((StackPanel)((Border)railPanel.Children[2]).Child).Children.Contains((Button)prism.FindName("QuickStatus")), "quick controls join the clock");
        Capture(railPanel, "FolioRail", 650, 52);
        folioDock.SetLinkedWidgets([]);
        Require(railPanel.Children.Count == 0 && !folioDock.HasSlot("center"), "classic layout clears Folio controls");
        folioDock.Close();
        using var demoBridge = new CorinBridgeService("folio-review-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsFlyoutWindow(state.Config, theme, demoBridge,
            _ => {}, _ => {}, _ => {}, (_, _) => {}, () => {}, () => {}, _ => {}, _ => {}, _ => {}, () => {}, () => {}, () => {});
        Capture((FrameworkElement)settings.Content, "FolioSettings", 884, 650);
        settings.ForceClose();
        theme.ApplyTheme(CoreKin.UI.Tokens.ThemePreset.PremiumGlass);
        hub.SetFeatured(true);
        ((Button)hub.FindName("CenterPillButton")).BeginAnimation(FrameworkElement.WidthProperty, null);
        var backing = new Border
        {
            Child = hub, Background = new SolidColorBrush(Color.FromRgb(28, 34, 39)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(83, 96, 101)),
            CornerRadius = new CornerRadius(28), BorderThickness = new Thickness(1)
        };
        hub.Measure(new Size(600, 60));
        Capture(backing, "Center", (int)Math.Ceiling(hub.DesiredSize.Width) + 24, 58);
        state.Config.UserDisplayName = "Alex";
        var center = new KinBar.App.HoverCards.CenterDeckCard(media, clip, state, () => { }, () => { }, () => { });
        var frame = new Border
        {
            Padding = new Thickness(18), CornerRadius = new CornerRadius(26), BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush(Color.FromRgb(40, 49, 55), Color.FromRgb(20, 24, 29), 80),
            BorderBrush = new SolidColorBrush(Color.FromRgb(91, 106, 111)), Child = center
        };
        void ReviewActivity(string panel, string name)
        {
            // Flush the last activity's layout before measuring the new content at natural height.
            frame.UpdateLayout();
            frame.InvalidateMeasure();
            frame.Measure(new Size(462, double.PositiveInfinity));
            Capture(frame, name, 462, (int)Math.Ceiling(frame.DesiredSize.Height));
            var panels = ((Grid)center.FindName("Activity")).Children.OfType<FrameworkElement>();
            Require(panels.Single(child => child.Visibility == Visibility.Visible).Name == panel, name + " single activity");
            var bar = (FrameworkElement)center.FindName("TabBar");
            Require(bar.ActualWidth > 360 && bar.TranslatePoint(new Point(0, bar.ActualHeight), frame).Y <= frame.ActualHeight - 17,
                name + " persistent shortcuts");
            Require(frame.ActualHeight < 640, name + " fits a small desktop");
        }
        void Click(string name) => ((Button)center.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Select(string tag) => ((Panel)center.FindName("Tabs")).Children.OfType<Button>()
            .Single(button => button.Tag as string == tag).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        ReviewActivity("QuickActions", "Rest");
        Click("StartFocus");
        Require(state.IsFocusRunning, "start focus from home");
        clip.RecordText("Review the new KinBar shortcuts");
        clip.RecordText("#9EC5CE");
        clip.RecordImage(new BitmapImage(new Uri("pack://application:,,,/KinBar.App;component/Assets/KinBar.png")), "KinBar icon");
        var clipboardRows = (ItemsControl)center.FindName("ClipboardList");
        Require(clip.Entries.Count == 3 && clipboardRows.Items.Count == 0, "sample capture stays out of focus");
        ReviewActivity("FocusPanel", "Focus");
        Click("FocusButton");
        Require(state.IsFocusPaused, "pause focus");
        Click("FocusButton");
        Require(state.IsFocusRunning, "resume focus");
        Select("Media");
        center.ApplyMedia(new KinBar.Core.Models.MediaState
        {
            HasSession = true, IsPlaying = true, Title = "Afterlight", Artist = "Mira Vale", SourceAppName = "Music"
        });
        ReviewActivity("MediaPanel", "Music");
        state.Notify("KinBar", "Your focus session is in progress");
        Select("Clipboard");
        ReviewActivity("ClipboardPanel", "Clips");
        Require(clipboardRows.Items.Count == 3, "explicit access to clipboard history");
        Require(state.Unread == 1, "Clips leaves alerts unread");
        Select("Alerts");
        Require(clipboardRows.Items.Count == 0, "release clipboard rows after switching away");
        ReviewActivity("AlertsPanel", "Alerts");
        Require(state.Unread == 0, "explicit alerts selection marks read");
        Select("Focus");
        Click("FocusResetBtn");
        Require(state.Focus == null, "reset focus");
        Click("ControlsButton");
        ReviewActivity("ControlsPanel", "Controls");
        Click("CenterHome");
        Require(((FrameworkElement)center.FindName("QuickActions")).Visibility == Visibility.Visible &&
            ((Panel)center.FindName("Tabs")).Children.OfType<Button>().Count(b => b.Visibility == Visibility.Visible) == 4,
            "logo returns home with four shortcuts");
        Console.WriteLine("Passed KinBar tray, setup and Dynamic Center checks.");
        return 0;
    }
}
