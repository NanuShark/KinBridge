#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CoreKin.UI.Tokens;
using KinDeck.App.Models;
using KinDeck.App.Services;

namespace KinDeck.App.Windows;

public partial class FenceWindow
{
    // Measure real WPF content without showing a desktop window, registering
    // a tray icon, starting the coordinator or loading the user's fences.
    internal static int VerifyLayout(bool render)
    {
        static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
            {
                var element = VisualTreeHelper.GetChild(parent, i);
                if (element is T match) yield return match;
                foreach (var descendant in Find<T>(element)) yield return descendant;
            }
        }
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
        }
        void Layout(Window window, string name)
        {
            var content = (FrameworkElement)window.Content;
            var size = new Size(window.Width, window.Height);
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            if (!render) return;
            var image = new RenderTargetBitmap((int)size.Width * 2, (int)size.Height * 2, 192, 192, PixelFormats.Pbgra32);
            image.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(name + ".png");
            encoder.Save(output);
        }
        try
        {
            KinDeckTrayMenu.Verify(render);
            foreach (int size in new[] { 16, 20, 24, 28, 32, 36, 40, 48, 64 })
            {
                using var dark = CoreKin.Desktop.DesktopTrayIcon.LoadTrayIcon("KinDeck", size, false);
                using var light = CoreKin.Desktop.DesktopTrayIcon.LoadTrayIcon("KinDeck", size, true);
                using var a = dark.ToBitmap();
                using var b = light.ToBitmap();
                Check(a.Width == size && b.Width == size && a.GetPixel(size/2, size/4).R > b.GetPixel(size/2, size/4).R, "Tray " + size);
                if (render && size == 48)
                {
                    a.Save("TrayDark.png", System.Drawing.Imaging.ImageFormat.Png);
                    b.Save("TrayLight.png", System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            var theme = new ThemeManager { GlassAccent = FenceConfig.DefaultAccent, GlassOpacity = 38, WallpaperEdges = false };
            theme.ApplyTheme(ThemePreset.PremiumGlass, Application.Current.Resources);
            var config = JsonSerializer.Deserialize<FenceConfig>("""{"Title":"Workspace","Height":260}""")!;
            Check(config.ShowLabels && !config.CompactIcons, "Existing layout defaults");
            foreach (var (label, path) in new[] {
                ("Explorer", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")),
                ("Notepad", Path.Combine(Environment.SystemDirectory, "notepad.exe")),
                ("Calculator", Path.Combine(Environment.SystemDirectory, "calc.exe")),
                ("KinDeck", Environment.ProcessPath!) })
            {
                DesktopLayerHelper.ExtractIcon(path);
                config.Items.Add(new FenceItemEntry { Label = label, TargetPath = path });
            }
            var w = new FenceWindow(config, () => false, () => 12, () => {}, () => {}, () => {},
                () => true, () => {}, () => true, () => {}, _ => [], _ => {});
            w._hasGlass = true;
            w.ApplyRollUpState();
            Layout(w, "Expanded");
            Check(w.ItemsList.Items.Count == 4 && w.BodyHost.Visibility == Visibility.Visible, "Expanded items");
            Check(Find<TextBlock>(w.ItemsList).Any(t => t.Text == "Explorer" && t.Visibility == Visibility.Visible), "Visible labels");
            config.IsRolledUp = true;
            w.ApplyRollUpState();
            Layout(w, "Rolled");
            Check(w.Height == 38 && w.BodyHost.Visibility == Visibility.Collapsed, "Roll-up");
            foreach (var side in new[] { FenceDockSide.Left, FenceDockSide.Right })
            {
                config.DockedSide = side;
                w.ApplyRollUpState();
                Layout(w, side.ToString());
                Check(w.Width == 36 && w.SideTabHost.Visibility == Visibility.Visible, "Closed dock");
                w.SetPeekMode(true);
                Check(w.Width == config.Width && w.BodyHost.Visibility == Visibility.Visible, "Peek");
                w.SetPeekMode(false);
                Check(w.Width == 36 && config.IsRolledUp, "Restore dock");
                w._isHoverExpanded = true;
                w.ApplyRollUpState();
                w.ToggleRollUp();
                Check(!config.IsRolledUp && !w._isHoverExpanded && w.Width == config.Width, "Pin open");
                w.ToggleRollUp();
                Check(config.IsRolledUp && w.Width == 36, "Return to dock");
            }
            config.DockedSide = FenceDockSide.None;
            config.IsRolledUp = false;
            config.IsLocked = true;
            w.EnsureTabsInitialized();
            config.Tabs.Add(new FenceTabConfig { Title = "Projects" });
            w.SetAppearance(18, true, false);
            w.ApplyRollUpState();
            Layout(w, "Cards");
            Check(w.Cards.Visibility == Visibility.Visible && w.ResizeLeft.Visibility != Visibility.Visible, "Locked cards");
            config.CompactIcons = true;
            config.ShowLabels = false;
            w.ApplyTileLayout();
            w.SetAppearance(8, false, false);
            Layout(w, "Compact");
            Check(Find<TextBlock>(w.ItemsList).Any(t => t.Text == "Explorer" && t.Visibility == Visibility.Collapsed), "Hidden labels");
            Check(Find<Border>(w.ItemsList).Any(b => b.Name == "TileRoot" && b.ActualWidth == 54), "Compact spacing");
            var saved = JsonSerializer.Deserialize<FenceConfig>(JsonSerializer.Serialize(config))!;
            Check(saved.CompactIcons && !saved.ShowLabels && saved.Tabs.Count == 2, "Layout persistence");
            w.SelectTab(1);
            var empty = Directory.CreateTempSubdirectory("KinDeck-empty-");
            string target = Path.Combine(empty.FullName, "Projects");
            try
            {
                w.ActivePortalFolderPath = target;
                w.ApplyRollUpState();
                w.RefreshItems();
                Layout(w, "Unavailable");
                Check(w.EmptyHint.Text.Contains("unavailable") && w.CountText.Text == "!", "Missing portal");
                Check(w.PortalNeedsRetry, "Portal retry action");
                Directory.CreateDirectory(target);
                w.AddItemBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!w.PortalNeedsRetry && w.EmptyHint.Text.Contains("empty") && w.CountText.Text == "0", "Empty portal");
                Check(w._portalWatcher?.EnableRaisingEvents == true, "Reconnected folder");
                Layout(w, "Reconnected");
            }
            finally
            {
                w.DisposeWatcher();
                if (Directory.Exists(target)) Directory.Delete(target);
                empty.Delete();
            }
            w.ForceClose();
            var suite = new KinDeckConfig { Fences = [config], SortRules = [
                new() { Name = "Design files", Extensions = ".svg, .png", TargetFenceId = config.Id },
                new() { Name = "Documents", Extensions = ".pdf", SourceFolder = "Downloads", TargetFenceId = config.Id }
            ]};
            using var service = new AutoSortRulesService(() => suite, (_, _, _, _) => false, () => {});
            var rules = new RulesWindow(suite, service, () => {}, () => config);
            Layout(rules, "Rules");
            Check(Find<TextBlock>(rules.TargetFenceCombo).Any(t => t.Text == config.Title), "Selected fence name");
            rules.Close();
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "KinDeck-ui-error.txt"), ex.ToString());
            return 1;
        }
    }
}
#endif
