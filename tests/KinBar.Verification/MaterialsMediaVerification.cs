using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using CoreKin.UI.Tokens;
using KinBar.App.HoverCards;
using KinBar.App.Services;
using KinBar.Core.Models;
using KinBar.Core.Services;
using MediaState = KinBar.Core.Models.MediaState;

namespace KinBar.Verification;

internal static partial class Program
{
    private static void VerifyFolioThemes()
    {
        var manager = new ThemeManager { WallpaperEdges = false, CircadianGlass = false };
        var resources = new ResourceDictionary();
        foreach (var (preset, surface, ink, opacity, light) in new[]
        {
            (ThemePreset.FolioPorcelain, Color.FromRgb(0xF8, 0xF1, 0xE7), Color.FromRgb(0x40, 0x34, 0x3E), 94, true),
            (ThemePreset.FolioSmokedGlass, Color.FromRgb(0x26, 0x1D, 0x2B), Color.FromRgb(0xF3, 0xEC, 0xE4), 84, false)
        })
        {
            manager.GlassOpacity = opacity;
            manager.GlassAccent = "#80E6FF";
            var tokens = manager.ApplyTheme(preset, resources);
            Assert(tokens.Preset == preset && ThemeManager.AllPresets.Contains(preset) &&
                ThemeManager.IsSignatureFinish(preset) && ThemeManager.IsLivingGlass(preset),
                $"{preset} is a selectable shared glass finish");
            Assert(tokens.SurfaceFallbackColor == surface && tokens.TextPrimaryColor == ink &&
                tokens.IsLightTheme == light, $"{preset} reproduces the mockup surface and ink");
            byte alpha = (byte)Math.Round(opacity * 2.55);
            Assert(tokens.SurfaceColor.A == alpha && tokens.SurfaceElevatedColor == tokens.SurfaceColor,
                $"{preset} keeps fence opacity aligned with the bar, including above 50%");
            Assert(resources["Kin.SurfaceElevatedBrush"] is SolidColorBrush brush &&
                brush.Color == tokens.SurfaceElevatedColor && brush.IsFrozen &&
                (bool)resources["Kin.IsLightTheme"] == light, $"{preset} publishes native resources");
            Assert(ThemeManager.ContrastRatio(ink, surface) >= 7 &&
                ThemeManager.ContrastRatio(tokens.TextSecondaryColor, surface) >= 4.5 &&
                ThemeManager.ContrastRatio(tokens.AccentColor, surface) >= 4.5,
                $"{preset} retains readable text and accent contrast");
            Assert(ThemeManager.TryParseThemeJson(manager.ExportThemeJson(preset), out var imported) &&
                imported?.BasePreset == preset && imported.GlassOpacity == opacity,
                $"{preset} survives JSON export and import");
            manager.GlassAccent = "#9273A6";
            manager.GlassOpacity = 25;
            tokens = manager.ApplyTheme(preset, resources);
            Assert(tokens.AccentColor == Color.FromRgb(0x92, 0x73, 0xA6) &&
                tokens.SurfaceColor.A == (byte)Math.Round(25 * 2.55) &&
                tokens.SurfaceFallbackColor == surface, $"{preset} respects user accent and opacity overrides");
        }
        manager.GlassAccent = "#80E6FF";
        var original = manager.ApplyTheme(ThemePreset.Porcelain, resources);
        Assert(original.DisplayName == "Porcelain" && original.TextPrimaryColor == Color.FromRgb(0x17, 0x1B, 0x27),
            "Existing Porcelain remains distinct from Folio Porcelain");
    }

    private static BitmapSource CreateSolidSwatch(Color c, int size = 16)
    {
        int stride = size * 4;
        byte[] pixels = new byte[stride * size];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = c.B;
            pixels[i + 1] = c.G;
            pixels[i + 2] = c.R;
            pixels[i + 3] = 255;
        }
        var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    private static void VerifyMaterialsAndMedia()
    {
        Console.WriteLine("[Phase 3 — Materials & Media Verification]");
        EnsureAppResources();

        var expected = new[]
        {
            ThemePreset.BlackPearl,
            ThemePreset.Champagne,
            ThemePreset.Glacier,
            ThemePreset.Graphite,
            ThemePreset.Porcelain,
            ThemePreset.Midnight
        };

        var manager = new ThemeManager
        {
            WallpaperEdges = false,
            GlassOpacity = 32,
            GlassAccent = "#80E6FF" // legacy default must NOT clobber curated finishes
        };
        var dict = new ResourceDictionary();

        foreach (var preset in expected)
        {
            Assert(ThemeManager.AllPresets.Contains(preset), $"{preset} is registered in ThemeManager.AllPresets");
            Assert(ThemeManager.IsLivingGlass(preset), $"{preset} reports IsLivingGlass == true");
            Assert(ThemeManager.IsSignatureFinish(preset), $"{preset} reports IsSignatureFinish == true");

            var tokens = manager.ApplyTheme(preset, dict);
            Assert(Math.Abs(tokens.CapsuleCornerRadius - 8.0) < 0.01, $"{preset} preserves CapsuleCornerRadius 8");
            Assert(Math.Abs(tokens.DockCornerRadius - 24.0) < 0.01, $"{preset} uses DockCornerRadius 24");

            bool expectedLight = preset == ThemePreset.Porcelain;
            Assert(tokens.IsLightTheme == expectedLight, $"{preset} IsLightTheme == {expectedLight}");
            Assert(dict["Kin.IsLightTheme"] is bool b && b == expectedLight, $"{preset} writes Kin.IsLightTheme");
            Assert(dict["Kin.PrimaryActionBrush"] is SolidColorBrush { IsFrozen: true }, $"{preset} writes Kin.PrimaryActionBrush");
            Assert(dict["Kin.PrimaryActionForegroundBrush"] is SolidColorBrush { IsFrozen: true }, $"{preset} writes Kin.PrimaryActionForegroundBrush");
            Assert(dict["Kin.AmbientWashColor"] is Color, $"{preset} writes Kin.AmbientWashColor");
            Assert(dict["Kin.MediaArtFrameBrush"] is SolidColorBrush { IsFrozen: true }, $"{preset} writes Kin.MediaArtFrameBrush");
            Assert(dict["Kin.DndBannerBgBrush"] is SolidColorBrush { IsFrozen: true }, $"{preset} writes Kin.DndBannerBgBrush");
            Assert(dict["Kin.ToggleThumbOffBrush"] is SolidColorBrush { IsFrozen: true }, $"{preset} writes Kin.ToggleThumbOffBrush");
            Assert(dict["Kin.ToggleThumbOnBrush"] is SolidColorBrush { IsFrozen: true }, $"{preset} writes Kin.ToggleThumbOnBrush");

            // WCAG contrast checks against SurfaceFallbackColor
            double cPrimary = ThemeManager.ContrastRatio(tokens.TextPrimaryColor, tokens.SurfaceFallbackColor);
            double cSecondary = ThemeManager.ContrastRatio(tokens.TextSecondaryColor, tokens.SurfaceFallbackColor);
            double cMuted = ThemeManager.ContrastRatio(tokens.TextMutedColor, tokens.SurfaceFallbackColor);
            double cAccent = ThemeManager.ContrastRatio(tokens.AccentColor, tokens.SurfaceFallbackColor);
            double cBtn = ThemeManager.ContrastRatio(tokens.PrimaryActionForegroundColor, tokens.PrimaryActionColor);

            Assert(cPrimary >= 7.0, $"{preset} primary text contrast {cPrimary:F2}:1 >= 7.0");
            Assert(cSecondary >= 4.5, $"{preset} secondary text contrast {cSecondary:F2}:1 >= 4.5");
            Assert(cMuted >= 3.5, $"{preset} muted text contrast {cMuted:F2}:1 >= 3.5");
            Assert(cAccent >= 4.5, $"{preset} accent contrast {cAccent:F2}:1 >= 4.5");
            Assert(cBtn >= 7.0, $"{preset} primary button contrast {cBtn:F2}:1 >= 7.0");

            // Verify legacy #80E6FF did not clobber curated non-Glacier accents
            var curatedHex = ThemeManager.DefaultAccentHex(preset);
            var actualHex = $"#{tokens.AccentColor.R:X2}{tokens.AccentColor.G:X2}{tokens.AccentColor.B:X2}";
            Assert(string.Equals(actualHex, curatedHex, StringComparison.OrdinalIgnoreCase),
                $"{preset} keeps curated accent {curatedHex} despite legacy default #80E6FF (got {actualHex})");
        }

        // Explicit custom accent still overrides
        manager.GlassAccent = "#7CF2C8";
        var overridden = manager.ApplyTheme(ThemePreset.BlackPearl, dict);
        Assert(overridden.AccentColor == Color.FromRgb(0x7C, 0xF2, 0xC8),
            "Explicit custom GlassAccent still overrides signature finish accent");

        // Artwork sampling for dark vs light glass + missing artwork
        var art = CreateSolidSwatch(Color.FromRgb(0xFF, 0x96, 0x5C));
        var darkTint = WallpaperAccentSampler.SampleBitmapAccent(art, forLightSurface: false);
        var lightTint = WallpaperAccentSampler.SampleBitmapAccent(art, forLightSurface: true);
        Assert(darkTint.HasValue && ThemeManager.ContrastRatio(darkTint.Value, Color.FromRgb(0x17, 0x19, 0x1E)) >= 4.5,
            "Artwork accent tuned for Black Pearl dark glass achieves >= 4.5:1 contrast");
        Assert(lightTint.HasValue && ThemeManager.ContrastRatio(lightTint.Value, Color.FromRgb(0xF7, 0xF5, 0xF1)) >= 4.5,
            "Artwork accent tuned for Porcelain light glass achieves >= 4.5:1 contrast");
        Assert(WallpaperAccentSampler.SampleBitmapAccent(null, forLightSurface: true) == null,
            "SampleBitmapAccent returns null when artwork is missing");

        // Config default + JSON round-trip for AdaptiveMediaColors
        var defaultCfg = new KinBarConfig();
        Assert(defaultCfg.AdaptiveMediaColors, "KinBarConfig.AdaptiveMediaColors defaults to true");
        var tempDir = Directory.CreateTempSubdirectory("KinBar-Phase3-");
        try
        {
            var store = new LayoutPersistenceService(System.IO.Path.Combine(tempDir.FullName, "config.json"));
            defaultCfg.AdaptiveMediaColors = false;
            store.Save(defaultCfg);
            var reloaded = store.Load();
            Assert(!reloaded.AdaptiveMediaColors, "AdaptiveMediaColors=false round-trips through persistence");
        }
        finally
        {
            try { tempDir.Delete(true); } catch { }
        }

        // CenterDeckCard Media artwork tinting across dark/light/disabled/missing artwork
        using var media = new SmtcMediaService();
        using var clips = new ClipboardHistoryService();
        var stateOn = new CenterState(new KinBarConfig { AdaptiveMediaColors = true, UserDisplayName = "Tony" });
        var stateOff = new CenterState(new KinBarConfig { AdaptiveMediaColors = false, UserDisplayName = "Tony" });
        var playingWithArt = new MediaState
        {
            HasSession = true, IsPlaying = true, Title = "Afterlight", Artist = "Mira Vale",
            SourceAppName = "Music", Thumbnail = art
        };
        var playingNoArt = playingWithArt with { Thumbnail = null };

        foreach (var preset in expected)
        {
            var tm = new ThemeManager { WallpaperEdges = false, GlassOpacity = 86 };
            var card = new CenterDeckCard(media, clips, stateOn, () => { }, () => { }, () => { }, initialTab: "Media");
            tm.ApplyTheme(preset, card.Resources);
            card.ApplyMedia(playingWithArt);
            card.Measure(new Size(424, double.PositiveInfinity));
            card.Arrange(new Rect(0, 0, 424, Math.Max(320, card.DesiredSize.Height)));
            card.UpdateLayout();

            var glow = (Ellipse)card.FindName("MediaAmbientGlow");
            var album = (Image)card.FindName("AlbumArt");
            var glyph = (System.Windows.Shapes.Path)card.FindName("MusicGlyph");

            if (preset is ThemePreset.BlackPearl or ThemePreset.Porcelain)
            {
                Assert(glow.Opacity > 0 && album.Visibility == Visibility.Visible && glyph.Visibility == Visibility.Collapsed,
                    $"{preset} shows artwork and ambient glow when AdaptiveMediaColors is enabled");
                card.ApplyMedia(playingNoArt);
                Assert(glow.Opacity == 0 && album.Visibility == Visibility.Collapsed && glyph.Visibility == Visibility.Visible,
                    $"{preset} clears glow and shows music glyph when artwork is missing");
            }
            else
            {
                Assert(album.Visibility == Visibility.Visible && card.ActualWidth > 0,
                    $"{preset} renders CenterDeckCard Media panel cleanly");
            }
        }

        var offCard = new CenterDeckCard(media, clips, stateOff, () => { }, () => { }, () => { }, initialTab: "Media");
        new ThemeManager().ApplyTheme(ThemePreset.BlackPearl, offCard.Resources);
        offCard.ApplyMedia(playingWithArt);
        Assert(((Ellipse)offCard.FindName("MediaAmbientGlow")).Opacity == 0,
            "Disabling AdaptiveMediaColors suppresses artwork ambient glow");

        stateOn.Dispose();
        stateOff.Dispose();
    }
}
