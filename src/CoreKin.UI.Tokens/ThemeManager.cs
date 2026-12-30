using System.Windows;
using System.Windows.Media;

namespace CoreKin.UI.Tokens;

/// <summary>
/// Central switchable theme token manager applying dynamic Kin.* resources for live preset changes.
/// </summary>
public sealed class ThemeManager
{
    public static readonly IReadOnlyList<ThemePreset> AllPresets =
    [
        ThemePreset.FrostedObsidian,
        ThemePreset.StudioMissionControl,
        ThemePreset.AdaptiveGlass,
        ThemePreset.PremiumGlass,
        ThemePreset.MidnightEmber,
        ThemePreset.EmeraldCanopy,
        ThemePreset.RoseQuartz,
        ThemePreset.SolarDaylight,
        ThemePreset.ClearGlass
    ];

    public static bool IsLivingGlass(ThemePreset preset) => preset is
        ThemePreset.PremiumGlass or
        ThemePreset.MidnightEmber or
        ThemePreset.EmeraldCanopy or
        ThemePreset.RoseQuartz or
        ThemePreset.SolarDaylight or ThemePreset.ClearGlass;

    public ThemePreset CurrentPreset { get; private set; } = ThemePreset.FrostedObsidian;
    public ThemeTokens CurrentTokens { get; private set; } = BuildFrostedObsidian();
    public bool IsCorinPulseActive { get; private set; }
    public string LastAdaptiveSource { get; private set; } = string.Empty;

    public event EventHandler<ThemeTokens>? ThemeChanged;

    private ResourceDictionary? _attachedResources;

    public bool? ClockSecondsOverride { get; set; }
    public bool? LiveStatusDotsOverride { get; set; }

    public bool CardTabs { get; set; }
    public int? StudioRadius { get; set; }
    public int GlassOpacity { get; set; } = 8;
    public bool WallpaperEdges { get; set; } = true;
    public bool ReactiveLight { get; set; } = true;
    public bool FollowWindows { get; set; }
    public string ColorMatchMode { get; set; } = "custom";
    public bool CircadianGlass { get; set; }
    public string GlassAccent { get; set; } = "#80E6FF";
    /// <summary>Transient opacity shift applied by Dynamic Glass (never persisted).</summary>
    public int DynamicOpacityOffset { get; set; }

    public sealed record ThemePresetDto(
        string Name,
        ThemePreset BasePreset,
        int GlassOpacity,
        string GlassAccent,
        bool WallpaperEdges,
        bool ReactiveLight,
        bool CircadianGlass);

    public string ExportThemeJson(ThemePreset preset)
    {
        var dto = new ThemePresetDto(
            CurrentTokens.DisplayName,
            preset,
            GlassOpacity,
            GlassAccent,
            WallpaperEdges,
            ReactiveLight,
            CircadianGlass);
        return System.Text.Json.JsonSerializer.Serialize(dto, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    public static bool TryParseThemeJson(string json, out ThemePresetDto? dto)
    {
        dto = null;
        try
        {
            dto = System.Text.Json.JsonSerializer.Deserialize<ThemePresetDto>(json);
            return dto is not null && !string.IsNullOrWhiteSpace(dto.Name);
        }
        catch
        {
            return false;
        }
    }

    public static (Color Accent, Color SurfaceTint, string PhaseName) ComputeCircadianPalette(DateTime localTime)
    {
        int hour = localTime.Hour;
        if (hour is >= 6 and < 12)
        {
            return (Color.FromRgb(0x8E, 0xE8, 0xFF), Color.FromRgb(0x0E, 0x27, 0x44), "Morning");
        }
        if (hour is >= 12 and < 17)
        {
            return (Color.FromRgb(0x75, 0xDD, 0xFC), Color.FromRgb(0x0A, 0x22, 0x3E), "Day");
        }
        if (hour is >= 17 and < 21)
        {
            return (Color.FromRgb(0xFF, 0xBE, 0x98), Color.FromRgb(0x17, 0x22, 0x3B), "Dusk");
        }
        return (Color.FromRgb(0x8C, 0xA8, 0xFF), Color.FromRgb(0x09, 0x14, 0x2B), "Midnight");
    }

    public ThemeTokens BuildTokens(ThemePreset preset) => preset switch
    {
        ThemePreset.ClearGlass => BuildCuratedGlass(
            ThemePreset.ClearGlass, "Clear Glass", "Clear", "Smoked glass with silver edges.",
            Color.FromRgb(202, 231, 255), Color.FromRgb(15, 33, 52),
            Color.FromArgb(234, 255, 255, 255), Color.FromArgb(110, 212, 235, 255), false),
        ThemePreset.PremiumGlass => BuildPremiumGlass(),
        ThemePreset.MidnightEmber => BuildCuratedGlass(
            ThemePreset.MidnightEmber,
            "Midnight Ember",
            "Ember",
            "Warm obsidian glass lit with amber-ember highlights.",
            defaultAccent: Color.FromRgb(0xFF, 0x8A, 0x5B),
            baseSurface: Color.FromRgb(28, 15, 16),
            rimStart: Color.FromArgb(182, 255, 224, 206),
            rimEnd: Color.FromArgb(72, 255, 138, 91),
            forceLight: false),
        ThemePreset.EmeraldCanopy => BuildCuratedGlass(
            ThemePreset.EmeraldCanopy,
            "Emerald Canopy",
            "Emerald",
            "Deep botanical glass with crisp jade reflections.",
            defaultAccent: Color.FromRgb(0x34, 0xD3, 0x99),
            baseSurface: Color.FromRgb(9, 34, 28),
            rimStart: Color.FromArgb(182, 209, 255, 236),
            rimEnd: Color.FromArgb(72, 52, 211, 153),
            forceLight: false),
        ThemePreset.RoseQuartz => BuildCuratedGlass(
            ThemePreset.RoseQuartz,
            "Rose Quartz",
            "Rose",
            "Velvet plum glass softened with rose-quartz shimmer.",
            defaultAccent: Color.FromRgb(0xF4, 0x72, 0xB6),
            baseSurface: Color.FromRgb(32, 14, 34),
            rimStart: Color.FromArgb(182, 255, 221, 240),
            rimEnd: Color.FromArgb(72, 244, 114, 182),
            forceLight: false),
        ThemePreset.SolarDaylight => BuildCuratedGlass(
            ThemePreset.SolarDaylight,
            "Solar Daylight",
            "Daylight",
            "Crisp frosted daylight glass with high-contrast slate ink.",
            defaultAccent: Color.FromRgb(0x02, 0x84, 0xC7),
            baseSurface: Color.FromRgb(238, 246, 255),
            rimStart: Color.FromArgb(204, 255, 255, 255),
            rimEnd: Color.FromArgb(88, 125, 195, 240),
            forceLight: true),
        ThemePreset.StudioMissionControl => BuildStudioMissionControl(),
        ThemePreset.AdaptiveGlass => BuildAdaptiveGlass(out _),
        _ => BuildFrostedObsidian()
    };

    public ThemeTokens ApplyTheme(ThemePreset preset, ResourceDictionary? targetResources = null)
    {
        if (targetResources is not null)
        {
            _attachedResources = targetResources;
        }

        ThemeTokens tokens;
        bool matchOverride = IsColorMatchOverride();
        if (matchOverride && preset != ThemePreset.AdaptiveGlass && !IsLivingGlass(preset))
        {
            tokens = BuildCuratedGlass(
                preset,
                preset == ThemePreset.StudioMissionControl ? "Studio / Mission Control" : "Frosted Obsidian",
                preset == ThemePreset.StudioMissionControl ? "Studio" : "Obsidian",
                "Matches your Windows theme or desktop wallpaper automatically.",
                defaultAccent: Color.FromRgb(128, 230, 255),
                baseSurface: Color.FromRgb(12, 18, 28),
                rimStart: Color.FromArgb(182, 245, 253, 255),
                rimEnd: Color.FromArgb(72, 158, 226, 255),
                forceLight: false);
            LastAdaptiveSource = ColorMatchMode;
        }
        else if (preset == ThemePreset.AdaptiveGlass)
        {
            tokens = BuildAdaptiveGlass(out string source);
            LastAdaptiveSource = source;
        }
        else
        {
            tokens = BuildTokens(preset);
            LastAdaptiveSource = string.Empty;
        }

        tokens = tokens with
        {
            ShowClockSeconds = ClockSecondsOverride ?? tokens.ShowClockSeconds,
            ShowLiveStatusDots = LiveStatusDotsOverride ?? tokens.ShowLiveStatusDots
        };
        CurrentPreset = preset;
        CurrentTokens = tokens;

        if (_attachedResources is not null)
        {
            WriteResources(_attachedResources, tokens);
        }

        ThemeChanged?.Invoke(this, tokens);
        return tokens;
    }

    private bool IsColorMatchOverride() =>
        string.Equals(ColorMatchMode, "windows", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ColorMatchMode, "wallpaper", StringComparison.OrdinalIgnoreCase);

    public ThemeTokens RefreshAdaptiveTheme(bool invalidateWallpaperCache = true)
    {
        if (invalidateWallpaperCache)
        {
            WallpaperAccentSampler.InvalidateCache();
        }

        if (CurrentPreset == ThemePreset.AdaptiveGlass || IsLivingGlass(CurrentPreset) || IsColorMatchOverride())
        {
            return ApplyTheme(CurrentPreset);
        }

        return CurrentTokens;
    }

    public ThemePreset CycleNextPreset()
    {
        int index = ((int)CurrentPreset + 1) % AllPresets.Count;
        ThemePreset next = AllPresets[index];
        ApplyTheme(next);
        return next;
    }

    public void SetCorinPulseActive(bool active)
    {
        IsCorinPulseActive = active;
    }

    private void WriteResources(ResourceDictionary target, ThemeTokens tokens)
    {
        bool glass = IsLivingGlass(tokens.Preset);
        target["Kin.LivingGlass"] = glass;
        target["Kin.CardTabs"] = CardTabs;
        target["Kin.ClearGlass"] = tokens.Preset == ThemePreset.ClearGlass;
        target["Kin.WallpaperEdges"] = glass && WallpaperEdges;
        target["Kin.ReactiveLight"] = glass && ReactiveLight;
        target["Kin.DockRadius"] = new CornerRadius(tokens.DockCornerRadius);
        target["Kin.SurfaceColor"] = tokens.SurfaceColor;
        target["Kin.SurfaceFallbackColor"] = tokens.SurfaceFallbackColor;
        target["Kin.SurfaceBrush"] = Freeze(new SolidColorBrush(tokens.SurfaceColor));
        target["Kin.SurfaceFallbackBrush"] = Freeze(new SolidColorBrush(tokens.SurfaceFallbackColor));
        target["Kin.SurfaceElevatedBrush"] = Freeze(new SolidColorBrush(tokens.SurfaceElevatedColor));
        target["Kin.SurfaceHoverBrush"] = Freeze(new SolidColorBrush(tokens.SurfaceHoverColor));
        target["Kin.SurfaceActiveBrush"] = Freeze(new SolidColorBrush(tokens.SurfaceActiveColor));

        var rimBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 0.0));
        rimBrush.GradientStops.Add(new GradientStop(tokens.RimLightTopStart, 0.25));
        rimBrush.GradientStops.Add(new GradientStop(tokens.RimLightTopStart, 0.75));
        rimBrush.GradientStops.Add(new GradientStop(tokens.RimLightTopEnd, 1.0));
        target["Kin.RimLightBrush"] = Freeze(rimBrush);

        bool light = tokens.TextPrimaryColor.R < 100;
        var dirRim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        if (light)
        {
            dirRim.GradientStops.Add(new GradientStop(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF), 0.0));
            dirRim.GradientStops.Add(new GradientStop(Color.FromArgb(0x26, 0x0A, 0x26, 0x48), 0.4));
            dirRim.GradientStops.Add(new GradientStop(Color.FromArgb(0x38, tokens.AccentColor.R, tokens.AccentColor.G, tokens.AccentColor.B), 1.0));
        }
        else
        {
            dirRim.GradientStops.Add(new GradientStop(glass ? Color.FromArgb(0x70, 0xEB, 0xF9, 0xFF) : Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF), 0.0));
            dirRim.GradientStops.Add(new GradientStop(Color.FromArgb(0x1B, 0xFF, 0xFF, 0xFF), 0.35));
            dirRim.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), 0.85));
            dirRim.GradientStops.Add(new GradientStop(Color.FromArgb(0x30, tokens.AccentColor.R, tokens.AccentColor.G, tokens.AccentColor.B), 1.0));
        }
        target["Kin.DirectionalRimBrush"] = Freeze(dirRim);
        target["Kin.BarRimBrush"] = tokens.Preset == ThemePreset.ClearGlass
            ? Brushes.Transparent : target["Kin.DirectionalRimBrush"];

        var tileFill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        if (light)
        {
            tileFill.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF), 0.0));
            tileFill.GradientStops.Add(new GradientStop(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), 1.0));
        }
        else
        {
            tileFill.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), 0.0));
            tileFill.GradientStops.Add(new GradientStop(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF), 1.0));
        }
        target["Kin.TileFillBrush"] = Freeze(tileFill);

        target["Kin.WellFillBrush"] = Freeze(new SolidColorBrush(
            light ? Color.FromArgb(0x16, 0x0A, 0x22, 0x42) : Color.FromArgb(0x1E, 0x05, 0x0D, 0x1C)));
        target["Kin.SubtleBorderBrush"] = Freeze(new SolidColorBrush(
            light ? Color.FromArgb(0x24, 0x0A, 0x24, 0x44) : Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)));
        target["Kin.PillIdleBrush"] = Freeze(new SolidColorBrush(
            light ? Color.FromArgb(0x14, 0x0A, 0x24, 0x44) : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)));
        target["Kin.TileCornerRadius"] = new CornerRadius(12);
        target["Kin.ControlCornerRadius"] = new CornerRadius(9);

        target["Kin.BorderBrush"] = Freeze(new SolidColorBrush(tokens.BorderColor));
        target["Kin.DividerBrush"] = Freeze(new SolidColorBrush(tokens.DividerColor));
        target["Kin.FocusRingBrush"] = Freeze(new SolidColorBrush(tokens.FocusRingColor));
        target["Kin.TextDisabledBrush"] = Freeze(new SolidColorBrush(tokens.TextDisabledColor));
        target["Kin.SurfaceDisabledBrush"] = Freeze(new SolidColorBrush(tokens.SurfaceDisabledColor));
        target["Kin.ShadowColor"] = tokens.ShadowColor;
        target["Kin.FadeInDuration"] = tokens.FadeInDuration;
        target["Kin.FadeOutDuration"] = tokens.FadeOutDuration;
        target["Kin.FontSizeSmall"] = tokens.FontSizeSmall;
        target["Kin.FontSizeBody"] = tokens.FontSizeBody;
        target["Kin.FontSizeHeading"] = tokens.FontSizeHeading;
        target["Kin.FontSizeReadout"] = tokens.FontSizeReadout;
        target["Kin.BorderThickness"] = new Thickness(tokens.BorderThickness);
        target["Kin.ControlSpacing"] = new Thickness(tokens.ControlSpacing);
        target["Kin.AccentColor"] = tokens.AccentColor;
        target["Kin.AccentBrush"] = Freeze(new SolidColorBrush(tokens.AccentColor));
        target["Kin.AccentGlowColor"] = tokens.AccentGlowColor;
        target["Kin.AccentGlowBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(0x36, tokens.AccentColor.R, tokens.AccentColor.G, tokens.AccentColor.B)));

        target["Kin.TextPrimaryBrush"] = Freeze(new SolidColorBrush(tokens.TextPrimaryColor));
        target["Kin.TextSecondaryBrush"] = Freeze(new SolidColorBrush(tokens.TextSecondaryColor));
        target["Kin.TextMutedBrush"] = Freeze(new SolidColorBrush(tokens.TextMutedColor));

        target["Kin.StatusGoodBrush"] = Freeze(new SolidColorBrush(tokens.StatusGoodColor));
        target["Kin.StatusWarnBrush"] = Freeze(new SolidColorBrush(tokens.StatusWarnColor));
        target["Kin.StatusAlertBrush"] = Freeze(new SolidColorBrush(tokens.StatusAlertColor));

        var corinBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5)
        };
        corinBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, tokens.CorinPulsePrimaryColor.R, tokens.CorinPulsePrimaryColor.G, tokens.CorinPulsePrimaryColor.B), 0.0));
        corinBrush.GradientStops.Add(new GradientStop(tokens.CorinPulsePrimaryColor, 0.30));
        corinBrush.GradientStops.Add(new GradientStop(tokens.CorinPulseSecondaryColor, 0.70));
        corinBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, tokens.CorinPulseSecondaryColor.R, tokens.CorinPulseSecondaryColor.G, tokens.CorinPulseSecondaryColor.B), 1.0));
        target["Kin.CorinPulseBrush"] = Freeze(corinBrush);
        target["Kin.CorinPrimaryBrush"] = Freeze(new SolidColorBrush(tokens.CorinPulsePrimaryColor));
        target["Kin.CorinSecondaryBrush"] = Freeze(new SolidColorBrush(tokens.CorinPulseSecondaryColor));

        target["Kin.PrimaryFont"] = tokens.PrimaryFontFamily;
        target["Kin.ReadoutFont"] = tokens.ReadoutFontFamily;
        target["Kin.CapsuleCornerRadius"] = new CornerRadius(StudioRadius ?? tokens.CapsuleCornerRadius);
        target["Kin.CapsuleInnerCornerRadius"] = new CornerRadius(tokens.CapsuleInnerCornerRadius);
    }

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Freeze(LinearGradientBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private ThemeTokens BuildPremiumGlass() => BuildCuratedGlass(
        ThemePreset.PremiumGlass,
        "Premium Glass",
        "Glass",
        "Real frosted crystal with wallpaper reflections and a moving highlight.",
        defaultAccent: Color.FromRgb(128, 230, 255),
        baseSurface: Color.FromRgb(9, 32, 59),
        rimStart: Color.FromArgb(182, 245, 253, 255),
        rimEnd: Color.FromArgb(72, 158, 226, 255),
        forceLight: false);

    private ThemeTokens BuildCuratedGlass(
        ThemePreset preset,
        string displayName,
        string shortLabel,
        string description,
        Color defaultAccent,
        Color baseSurface,
        Color rimStart,
        Color rimEnd,
        bool forceLight)
    {
        var ice = defaultAccent;
        if (GlassAccent is { Length: 7 } && GlassAccent[0] == '#' &&
            int.TryParse(GlassAccent.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out int rgb))
            ice = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        bool matchWindows = string.Equals(ColorMatchMode, "windows", StringComparison.OrdinalIgnoreCase);
        bool matchWallpaper = string.Equals(ColorMatchMode, "wallpaper", StringComparison.OrdinalIgnoreCase);
        bool light = forceLight;
        Color effectiveBase = baseSurface;
        Color tint;
        if (matchWindows)
        {
            light = WallpaperAccentSampler.IsWindowsLightTheme();
            if (WallpaperAccentSampler.TryGetWindowsAccentColor(out var winAccent))
                ice = winAccent;
            effectiveBase = light
                ? Color.FromRgb(234, 242, 252)
                : WallpaperAccentSampler.MixColors(Color.FromRgb(12, 18, 28), ice, 0.24);
            tint = WallpaperEdges ? WallpaperAccentSampler.Sample().AccentColor : ice;
        }
        else if (matchWallpaper)
        {
            var sampled = WallpaperAccentSampler.Sample();
            light = false;
            ice = sampled.AccentColor;
            tint = sampled.AccentColor;
            effectiveBase = sampled.TintedSurfaceBase;
        }
        else
        {
            if (!forceLight && FollowWindows)
                light = WallpaperAccentSampler.IsWindowsLightTheme();
            tint = WallpaperEdges ? WallpaperAccentSampler.Sample().AccentColor : ice;
            effectiveBase = light && !forceLight ? Color.FromRgb(230, 243, 255) : baseSurface;
        }
        if (CircadianGlass)
        {
            var (circAccent, circSurface, _) = ComputeCircadianPalette(DateTime.Now);
            ice = WallpaperAccentSampler.MixColors(ice, circAccent, 0.40);
            tint = WallpaperAccentSampler.MixColors(tint, circAccent, 0.40);
            if (!light)
            {
                effectiveBase = WallpaperAccentSampler.MixColors(effectiveBase, circSurface, 0.55);
            }
        }
        Color surface = WallpaperAccentSampler.MixColors(effectiveBase, tint, light ? .07 : .12);
        int effectiveOpacity = Math.Clamp(GlassOpacity + DynamicOpacityOffset, 0, 100);
        byte alpha = effectiveOpacity == 0 ? (byte)1 : (byte)Math.Round(effectiveOpacity * 2.55);
        byte elevatedAlpha = (byte)Math.Clamp(alpha + (light ? 12 : 8), 10, 110);
        var accent = light ? WallpaperAccentSampler.MixColors(ice, Color.FromRgb(0, 27, 65), .67) :
            WallpaperAccentSampler.MixColors(ice, Colors.White, .14);
        return BuildFrostedObsidian() with
        {
            DockCornerRadius = 24,
            Preset = preset, DisplayName = displayName, ShortLabel = shortLabel,
            Description = description,
            SurfaceColor = Color.FromArgb(alpha, surface.R, surface.G, surface.B),
            SurfaceFallbackColor = surface,
            SurfaceElevatedColor = Color.FromArgb(elevatedAlpha, surface.R, surface.G, surface.B),
            SurfaceActiveColor = Color.FromArgb(58, accent.R, accent.G, accent.B),
            SurfaceHoverColor = light ? Color.FromArgb(20, 15, 50, 90) : Color.FromArgb(30, 215, 245, 255),
            BorderColor = light ? Color.FromArgb(58, 22, 56, 98) : Color.FromArgb(54, 210, 238, 255),
            DividerColor = light ? Color.FromArgb(28, 15, 45, 80) : Color.FromArgb(28, 214, 240, 255),
            RimLightTopStart = rimStart, RimLightTopEnd = rimEnd,
            AccentColor = accent, AccentGlowColor = Color.FromArgb(100, ice.R, ice.G, ice.B),
            TextPrimaryColor = light ? Color.FromRgb(10, 29, 52) : Color.FromRgb(247, 252, 255),
            TextSecondaryColor = light ? Color.FromRgb(29, 55, 79) : Color.FromRgb(218, 236, 251),
            TextMutedColor = light ? Color.FromRgb(49, 78, 103) : Color.FromRgb(175, 204, 229)
        };
    }

    private static ThemeTokens BuildFrostedObsidian() => new()
    {
        Preset = ThemePreset.FrostedObsidian,
        DisplayName = "Frosted Obsidian",
        ShortLabel = "Obsidian",
        Description = "Smoked dark acrylic glass, crisp 1px top rim light, soft sky-ice active glow.",
        SurfaceColor = Color.FromArgb(0x18, 0x0F, 0x12, 0x19),
        SurfaceFallbackColor = Color.FromArgb(0xE8, 0x11, 0x15, 0x1E),
        SurfaceElevatedColor = Color.FromArgb(0x22, 0x14, 0x19, 0x24),
        SurfaceHoverColor = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
        SurfaceActiveColor = Color.FromArgb(0x36, 0x60, 0xA5, 0xFA),
        RimLightTopStart = Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF),
        RimLightTopEnd = Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
        BorderColor = Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF),
        AccentColor = Color.FromRgb(0x60, 0xA5, 0xFA),
        AccentGlowColor = Color.FromArgb(0x99, 0x60, 0xA5, 0xFA),
        TextPrimaryColor = Color.FromRgb(0xF1, 0xF5, 0xF9),
        TextSecondaryColor = Color.FromRgb(0xB8, 0xC4, 0xD6),
        TextMutedColor = Color.FromRgb(0x7C, 0x8A, 0x9E),
        StatusGoodColor = Color.FromRgb(0x34, 0xD3, 0x99),
        StatusWarnColor = Color.FromRgb(0xFB, 0xBF, 0x24),
        StatusAlertColor = Color.FromRgb(0xFB, 0x71, 0x85),
        CorinPulsePrimaryColor = Color.FromRgb(0x81, 0x8C, 0xF8),
        CorinPulseSecondaryColor = Color.FromRgb(0x38, 0xBD, 0xF8),
        PrimaryFontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        ReadoutFontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        ShowLiveStatusDots = false,
        ShowClockSeconds = false,
        CapsuleCornerRadius = 8
    };

    private static ThemeTokens BuildStudioMissionControl() => new()
    {
        Preset = ThemePreset.StudioMissionControl,
        DisplayName = "Studio / Mission Control",
        ShortLabel = "Studio",
        Description = "Precision dark tactical glass, monospace readouts, and live status dots.",
        SurfaceColor = Color.FromArgb(0xD4, 0x0A, 0x0E, 0x14),
        SurfaceFallbackColor = Color.FromArgb(0xF2, 0x0A, 0x0E, 0x14),
        SurfaceElevatedColor = Color.FromArgb(0xE8, 0x0F, 0x16, 0x20),
        SurfaceHoverColor = Color.FromArgb(0x28, 0x22, 0xD3, 0xEE),
        SurfaceActiveColor = Color.FromArgb(0x36, 0x22, 0xD3, 0xEE),
        RimLightTopStart = Color.FromArgb(0x88, 0x67, 0xE8, 0xF9),
        RimLightTopEnd = Color.FromArgb(0x18, 0x22, 0xD3, 0xEE),
        BorderColor = Color.FromArgb(0x66, 0x3A, 0x55, 0x6E),
        AccentColor = Color.FromRgb(0x22, 0xD3, 0xEE),
        AccentGlowColor = Color.FromArgb(0xAA, 0x22, 0xD3, 0xEE),
        TextPrimaryColor = Color.FromRgb(0xEC, 0xFE, 0xFF),
        TextSecondaryColor = Color.FromRgb(0x94, 0xB8, 0xC8),
        TextMutedColor = Color.FromRgb(0x5E, 0x7A, 0x8A),
        StatusGoodColor = Color.FromRgb(0x2E, 0xE5, 0x9D),
        StatusWarnColor = Color.FromRgb(0xFA, 0xCC, 0x15),
        StatusAlertColor = Color.FromRgb(0xF4, 0x3F, 0x5E),
        CorinPulsePrimaryColor = Color.FromRgb(0x81, 0x8C, 0xF8),
        CorinPulseSecondaryColor = Color.FromRgb(0x22, 0xD3, 0xEE),
        PrimaryFontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        ReadoutFontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
        ShowLiveStatusDots = true,
        ShowClockSeconds = true,
        CapsuleCornerRadius = 8
    };

    private static ThemeTokens BuildAdaptiveGlass(out string source)
    {
        WallpaperAccentSampler.WallpaperAccentResult sampled = WallpaperAccentSampler.Sample();
        source = sampled.Source;

        Color accent = sampled.AccentColor;
        Color baseTint = sampled.TintedSurfaceBase;
        Color elevated = WallpaperAccentSampler.MixColors(baseTint, Colors.White, 0.06);
        Color rimBright = WallpaperAccentSampler.MixColors(Colors.White, accent, 0.42);
        Color border = WallpaperAccentSampler.MixColors(Color.FromRgb(0x50, 0x58, 0x68), accent, 0.45);

        return new ThemeTokens
        {
            Preset = ThemePreset.AdaptiveGlass,
            DisplayName = "Adaptive Glass",
            ShortLabel = "Adaptive",
            Description = "Samples your active desktop wallpaper to softly tint the frosted glass.",
            SurfaceColor = Color.FromArgb(0x1A, baseTint.R, baseTint.G, baseTint.B),
            SurfaceFallbackColor = Color.FromArgb(0xEC, baseTint.R, baseTint.G, baseTint.B),
            SurfaceElevatedColor = Color.FromArgb(0x24, elevated.R, elevated.G, elevated.B),
            SurfaceHoverColor = Color.FromArgb(0x2B, accent.R, accent.G, accent.B),
            SurfaceActiveColor = Color.FromArgb(0x40, accent.R, accent.G, accent.B),
            RimLightTopStart = Color.FromArgb(0x70, rimBright.R, rimBright.G, rimBright.B),
            RimLightTopEnd = Color.FromArgb(0x18, rimBright.R, rimBright.G, rimBright.B),
            BorderColor = Color.FromArgb(0x52, border.R, border.G, border.B),
            AccentColor = accent,
            AccentGlowColor = Color.FromArgb(0x9A, accent.R, accent.G, accent.B),
            TextPrimaryColor = Color.FromRgb(0xF5, 0xF7, 0xFB),
            TextSecondaryColor = Color.FromRgb(0xC2, 0xCC, 0xDC),
            TextMutedColor = Color.FromRgb(0x88, 0x94, 0xA8),
            StatusGoodColor = Color.FromRgb(0x34, 0xD3, 0x99),
            StatusWarnColor = Color.FromRgb(0xFB, 0xBF, 0x24),
            StatusAlertColor = Color.FromRgb(0xFB, 0x71, 0x85),
            CorinPulsePrimaryColor = Color.FromRgb(0x81, 0x8C, 0xF8),
            CorinPulseSecondaryColor = Color.FromRgb(0x38, 0xBD, 0xF8),
            PrimaryFontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            ReadoutFontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            ShowLiveStatusDots = false,
            ShowClockSeconds = false,
            CapsuleCornerRadius = 8
        };
    }
}
