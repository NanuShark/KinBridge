using CoreKin.UI.Tokens;

namespace KinBar.Core.Models;

/// <summary>
/// Root JSON configuration persisted at %LOCALAPPDATA%\CoreKin\KinBar\config.json.
/// SafePreviewMode is ON by default; CorinIntegrationEnabled is OFF by default.
/// Clipboard history is strictly in-memory and never persisted here.
/// </summary>
public sealed class KinBarConfig
{
    public int ClipboardRetentionMinutes { get; set; }
    public bool? ShowClockSeconds { get; set; }
    public bool? ShowLiveStatusDots { get; set; }
    // Null follows the shared finish. Explicit choices also support other palettes.
    public bool? FolioLayout { get; set; }
    public bool AutoResources { get; set; }
    public bool AutoWeather { get; set; }
    public bool CompactFolio { get; set; }
    public bool TrayColour { get; set; }
    public string TrayAction { get; set; } = "Menu";
    public bool TrayDrawer { get; set; } = true;
    public bool TrayOverview { get; set; } = true;
    public bool TrayFences { get; set; } = true;
    public bool TrayLayout { get; set; } = true;
    public bool Clock12Hour { get; set; }
    public bool ClockDate { get; set; } = true;
    public int? StudioRadius { get; set; }
    public int GlassOpacity { get; set; } = 8;
    public bool WallpaperEdges { get; set; } = true;
    public bool ReactiveLight { get; set; } = true;
    public bool AdaptiveMediaColors { get; set; } = true;
    public bool FollowWindows { get; set; }
    public string ColorMatchMode { get; set; } = "custom";
    public bool CircadianGlass { get; set; }
    public bool PanelTilt { get; set; }
    public bool DynamicGlass { get; set; } = true;
    public bool ShowVolumeHud { get; set; } = true;
    public bool ShowFullscreenVolumeHud { get; set; } = true;
    public bool HideWindowsVolumeOsd { get; set; } = true;
    public bool ShowWindowsNotifications { get; set; } = false;
    public int BarHeight { get; set; } = 52;
    public string GlassAccent { get; set; } = "#80E6FF";
    public string LaunchMotion { get; set; } = "Spin";
    public string CenterUtility { get; set; } = "KinDesk";
    public string CenterUtilityCustomCommand { get; set; } = string.Empty;
    public bool HoverPreviews { get; set; } = true;
    public string UserDisplayName { get; set; } = string.Empty;
    public Dictionary<string, int> AppLaunchCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<KinDeskWorkspacePreset> KinDeskPresets { get; set; } = [];

    public void ApplyGlassOptions(ThemeManager manager)
    {
        manager.ClockSecondsOverride = ShowClockSeconds;
        manager.LiveStatusDotsOverride = ShowLiveStatusDots;
        manager.StudioRadius = StudioRadius;
        manager.GlassOpacity = GlassOpacity;
        manager.WallpaperEdges = WallpaperEdges;
        manager.ReactiveLight = ReactiveLight;
        manager.GlassAccent = GlassAccent;
        manager.FollowWindows = FollowWindows;
        manager.ColorMatchMode = ColorMatchMode;
        manager.CircadianGlass = CircadianGlass;
    }

    // Native amounts retain their currency. Earlier releases stored untagged USD values.
    public Dictionary<string, decimal> AiLocalAmounts { get; set; } = [];
    public Dictionary<string, decimal> AiRatesUsdPerMillion { get; set; } = [];
    public decimal AiMonthlyBudgetUsd { get; set; }
    public Dictionary<string, decimal> AiDailySpendUsd { get; set; } = [];
    public int AiIdleMinutes { get; set; } = 5;
    public bool QuietAlerts { get; set; }
    public bool HideAlertDetails { get; set; }
    public int CodexWarningPercent { get; set; } = 20;
    public string WeatherLocation { get; set; } = string.Empty;
    public double? WeatherLatitude { get; set; }
    public double? WeatherLongitude { get; set; }
    public bool WeatherUseFahrenheit { get; set; }

    public bool CpuOnBar { get; set; } = true;
    public bool CpuOnHover { get; set; } = true;
    public bool RamOnBar { get; set; } = true;
    public bool RamOnHover { get; set; } = true;
    public bool GpuOnBar { get; set; } = true;
    public bool GpuOnHover { get; set; } = true;
    public bool VramOnBar { get; set; }
    public bool VramOnHover { get; set; } = true;
    public bool ReadOnBar { get; set; }
    public bool ReadOnHover { get; set; } = true;
    public bool WriteOnBar { get; set; }
    public bool WriteOnHover { get; set; } = true;
    public bool NetOnBar { get; set; } = true;
    public bool NetOnHover { get; set; } = true;
    public bool DiskOnBar { get; set; } = true;
    public bool DiskOnHover { get; set; }
    public bool StorageOnBar { get; set; }
    public bool StorageOnHover { get; set; } = true;

    public int SchemaVersion { get; set; } = 3;
    // Replacement is session-only. Never interpret a legacy AppBar setting as consent to hide Explorer.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SafePreviewMode { get; set; } = true;
    public bool? ReplaceTaskbarOnStartup { get; set; }
    public bool ShouldReplaceTaskbarOnStartup(bool isWindowsInstall) => ReplaceTaskbarOnStartup ?? isWindowsInstall;
    public string? DockDisplay { get; set; }
    public bool FloatingLayout { get; set; } = true;
    public bool FreeformLayout { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesIslands => FreeformLayout || FloatingLayout;
    public bool SignatureLayout { get; set; } = true;
    public bool EmphasizeCenter { get; set; } = true;
    public int IslandSpacing { get; set; } = 10;
    public bool LayoutLocked { get; set; }
    public DockEdge DockEdge { get; set; } = DockEdge.Bottom;
    public ThemePreset ActiveTheme { get; set; } = ThemePreset.PremiumGlass;
    public WorkspaceProfile ActiveProfile { get; set; } = WorkspaceProfile.Personal;
    public bool CorinIntegrationEnabled { get; set; } = false;
    public bool FullscreenAutoHide { get; set; } = true;
    public List<string>? WindowsPinOrder { get; set; }
    public bool HasImportedWindowsTaskbar { get; set; } = false;

    public List<PinnedAppEntry> PinnedApps { get; set; } = [];
    public List<PinnedAppEntry> DrawerPinnedApps { get; set; } = [];
    public List<AppDrawerFolder> DrawerFolders { get; set; } = [];
    public Dictionary<string, bool> EnabledWidgets { get; set; } = CreateDefaultEnabledWidgets();
    public Dictionary<WorkspaceProfile, Dictionary<string, CapsuleLayoutState>> ProfileLayouts { get; set; } = [];

    public static Dictionary<string, bool> CreateDefaultEnabledWidgets() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["drawer"] = true,
        ["apps"] = true,
        ["center"] = true,
        ["ai"] = false,
        ["system"] = true,
        ["network"] = true,
        ["weather"] = false,
        ["devices"] = false,
        ["clock"] = true
    };

    public bool IsWidgetEnabled(string widgetId)
    {
        if (string.Equals(widgetId, "corin", StringComparison.OrdinalIgnoreCase))
        {
            return CorinIntegrationEnabled;
        }

        if (string.Equals(widgetId, "ai", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(widgetId, "weather", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(widgetId, "devices", StringComparison.OrdinalIgnoreCase))
        {
            return EnabledWidgets.TryGetValue(widgetId, out bool optIn) && optIn;
        }

        return !EnabledWidgets.TryGetValue(widgetId, out bool enabled) || enabled;
    }

    public void SetWidgetEnabled(string widgetId, bool enabled)
    {
        if (string.Equals(widgetId, "corin", StringComparison.OrdinalIgnoreCase))
        {
            CorinIntegrationEnabled = enabled;
            return;
        }

        EnabledWidgets[widgetId] = enabled;
    }

    public CapsuleLayoutState GetOrCreateLayoutState(WorkspaceProfile profile, string capsuleId, int defaultOrder)
    {
        if (!ProfileLayouts.TryGetValue(profile, out var map))
        {
            map = [];
            ProfileLayouts[profile] = map;
        }

        if (!map.TryGetValue(capsuleId, out var state))
        {
            // Insert new pills after their neighbours without reordering existing custom layouts.
            if (capsuleId is "ai" or "network" && map.TryGetValue(capsuleId == "ai" ? "drawer" : "system", out var neighbor))
            {
                defaultOrder = neighbor.LinkedOrder + 1;
                foreach (var existing in map.Values.Where(item => item.LinkedOrder >= defaultOrder))
                    existing.LinkedOrder++;
            }
            state = new CapsuleLayoutState
            {
                Id = capsuleId,
                IsLinked = true,
                LinkedOrder = defaultOrder,
                IsVisible = true
            };
            map[capsuleId] = state;
        }

        return state;
    }
}

public sealed class KinDeskWorkspacePreset
{
    public string Name { get; set; } = string.Empty;
    public List<string> Targets { get; set; } = [];
    public bool EnableFocus { get; set; }
}

public sealed class AppDrawerFolder
{
    public string Name { get; set; } = string.Empty;
    public List<PinnedAppEntry> Apps { get; set; } = [];
}
