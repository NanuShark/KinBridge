namespace KinBridge;

public static class KinBridgeAppIds
{
    public const string KinBar = "kinbar";
    public const string KinDeck = "kindeck";
    public const string KinPulse = "kinpulse";
}

public static class KinBridgeTopics
{
    public const string ThemeSync = "theme.sync";
    public const string PowerModeSync = "power.sync";
    public const string FencesToggle = "fences.toggle";
    public const string FencesShow = "fences.show";
    public const string FencesHide = "fences.hide";
    public const string FencesCreate = "fences.create";
    public const string FencesAddItem = "fences.addItem";
    public const string FencesState = "fences.state";
    public const string PulseToggle = "pulse.toggle";
    public const string RequestExit = "app.exit";
    public const string ShowWindow = "app.show";
    public const string Ping = "bridge.ping";
}

public sealed record KinBridgeMessage(
    int Version,
    string FromApp,
    string Topic,
    string? PayloadJson,
    DateTimeOffset TimestampUtc);

public sealed record KinBridgePeerInfo(
    string AppId,
    string DisplayName,
    string Version,
    int Pid,
    string PipeName,
    string ExecutablePath,
    List<string> Capabilities,
    DateTimeOffset UpdatedUtc);

public sealed record KinSharedThemeState(
    string ActiveTheme,
    int GlassOpacity,
    string GlassAccent,
    bool WallpaperEdges,
    bool ReactiveLight,
    bool CircadianGlass,
    string UpdatedByApp,
    DateTimeOffset UpdatedUtc,
    int? CornerRadius = null,
    string? ColorMatchMode = null,
    int? FenceRadius = null,
    bool CardTabs = false);

public sealed record KinPowerModeState(
    bool BatterySaverAuto,
    bool BatterySaverForced,
    bool GamingModeForced,
    bool LowRamMode,
    bool LowRamExplicit,
    DateTimeOffset UpdatedUtc);

public sealed record KinFencesStatePayload(
    int FenceCount,
    bool AreVisible,
    bool AreLocked);

public sealed record KinFenceAddItemPayload(
    string? TargetFenceId,
    string Label,
    string TargetPath,
    string? Arguments = null,
    string? NewFenceTitle = null);
