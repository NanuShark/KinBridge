using System.Windows.Media;

namespace CoreKin.UI.Tokens;

/// <summary>
/// Immutable visual token snapshot defining surface, lighting, typography, and behavioral cues.
/// Designed for reuse across KinBar capsules and future KinDeck desktop fences.
/// </summary>
public sealed record ThemeTokens
{
    public required ThemePreset Preset { get; init; }
    public required string DisplayName { get; init; }
    public required string ShortLabel { get; init; }
    public required string Description { get; init; }

    public required Color SurfaceColor { get; init; }
    public required Color SurfaceFallbackColor { get; init; }
    public required Color SurfaceElevatedColor { get; init; }
    public required Color SurfaceHoverColor { get; init; }
    public required Color SurfaceActiveColor { get; init; }

    public required Color RimLightTopStart { get; init; }
    public required Color RimLightTopEnd { get; init; }
    public required Color BorderColor { get; init; }

    public required Color AccentColor { get; init; }
    public required Color AccentGlowColor { get; init; }

    public required Color TextPrimaryColor { get; init; }
    public required Color TextSecondaryColor { get; init; }
    public required Color TextMutedColor { get; init; }

    public required Color StatusGoodColor { get; init; }
    public required Color StatusWarnColor { get; init; }
    public required Color StatusAlertColor { get; init; }

    public required Color CorinPulsePrimaryColor { get; init; }
    public required Color CorinPulseSecondaryColor { get; init; }

    public required FontFamily PrimaryFontFamily { get; init; }
    public required FontFamily ReadoutFontFamily { get; init; }

    public Color SurfaceDisabledColor { get; init; } = Color.FromArgb(18, 255, 255, 255);
    public Color TextDisabledColor => Color.FromArgb(150, TextPrimaryColor.R, TextPrimaryColor.G, TextPrimaryColor.B);
    public Color FocusRingColor => TextPrimaryColor;
    public Color DividerColor { get; init; } = Color.FromArgb(34, 255, 255, 255);
    public Color ShadowColor { get; init; } = Colors.Black;

    public double FontSizeSmall { get; init; } = 9;
    public double FontSizeBody { get; init; } = 12;
    public double FontSizeHeading { get; init; } = 16;
    public double FontSizeReadout { get; init; } = 12;

    public double DockCornerRadius { get; init; } = 8;
    public double CapsuleInnerCornerRadius { get; init; } = 6;
    public double BorderThickness { get; init; } = 1;
    public double ControlSpacing { get; init; } = 6;

    public TimeSpan FadeInDuration { get; init; } = TimeSpan.FromMilliseconds(140);
    public TimeSpan FadeOutDuration { get; init; } = TimeSpan.FromMilliseconds(180);

    // Preset defaults used when the user has no explicit preference.
    public required bool ShowLiveStatusDots { get; init; }
    public required bool ShowClockSeconds { get; init; }
    public required double CapsuleCornerRadius { get; init; }

    public bool IsLightTheme { get; init; }
    public Color PrimaryActionColor { get; init; } = Color.FromRgb(0xFA, 0xF9, 0xF6);
    public Color PrimaryActionForegroundColor { get; init; } = Color.FromRgb(0x17, 0x19, 0x1E);
    public Color AmbientWashColor { get; init; } = Color.FromRgb(0x60, 0xA5, 0xFA);
}
