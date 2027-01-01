using KinBar.Core.Models;

namespace KinBar.Core.Widgets;

/// <summary>
/// Built-in widget IDs and modular widget-pack registry.
/// Business/IT Ops packs are deferred to ROADMAP.md while keeping IWidgetPack ready for future expansion.
/// </summary>
public sealed class WidgetPackRegistry
{
    public const string CapsuleDrawer = "drawer";
    public const string CapsuleApps = "apps";
    public const string CapsuleCenter = "center";
    public const string CapsuleAi = "ai";
    public const string CapsuleSystem = "system";
    public const string CapsuleNetwork = "network";
    public const string CapsuleWeather = "weather";
    public const string CapsuleDevices = "devices";
    public const string CapsuleClock = "clock";
    public const string CapsuleCorin = "corin";

    private readonly List<IWidgetPack> _packs = [];

    public IReadOnlyList<IWidgetPack> Packs => _packs;

    public WidgetPackRegistry()
    {
        RegisterBuiltInPacks();
    }

    public void RegisterPack(IWidgetPack pack)
    {
        if (_packs.Any(p => string.Equals(p.PackId, pack.PackId, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _packs.Add(pack);
    }

    public IReadOnlyList<ICapsuleDescriptor> ResolveActiveCapsules(WorkspaceProfile profile, bool corinEnabled)
    {
        return _packs
            .SelectMany(p => p.Capsules)
            .Where(c => c.SupportedProfiles.Contains(profile))
            .Where(c => !c.IsOptIn || (string.Equals(c.Id, CapsuleCorin, StringComparison.OrdinalIgnoreCase) && corinEnabled))
            .OrderBy(c => c.DefaultOrder)
            .ToList();
    }

    public IReadOnlyList<ICapsuleDescriptor> ResolveActiveWidgets(KinBarConfig config)
    {
        return _packs
            .SelectMany(p => p.Capsules)
            .Where(c => c.SupportedProfiles.Contains(config.ActiveProfile))
            .Where(c => config.IsWidgetEnabled(c.Id))
            .OrderBy(c => c.DefaultOrder)
            .ToList();
    }

    public IReadOnlyList<ICapsuleDescriptor> GetToggleableCoreWidgets()
    {
        return _packs
            .Where(p => string.Equals(p.PackId, "corekin.core", StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.Capsules)
            .OrderBy(c => c.DefaultOrder)
            .ToList();
    }

    private void RegisterBuiltInPacks()
    {
        WorkspaceProfile[] both = [WorkspaceProfile.Personal, WorkspaceProfile.Business];

        RegisterPack(new StaticWidgetPack(
            "corekin.core",
            "CoreKin Core Bar Pack",
            "1.1.0",
            null,
            [
                new CapsuleDescriptor(CapsuleDrawer, "App Drawer", "corekin.core", 0, false, both),
                new CapsuleDescriptor(CapsuleAi, "AI Monitor", "corekin.core", 1, false, both),
                new CapsuleDescriptor(CapsuleApps, "Taskbar Apps", "corekin.core", 2, false, both),
                new CapsuleDescriptor(CapsuleCenter, "Main Center", "corekin.core", 3, false, both),
                new CapsuleDescriptor(CapsuleSystem, "System Telemetry", "corekin.core", 4, false, both),
                new CapsuleDescriptor(CapsuleNetwork, "Network", "corekin.core", 5, false, both),
                new CapsuleDescriptor(CapsuleWeather, "Weather", "corekin.core", 6, false, both),
                new CapsuleDescriptor(CapsuleDevices, "Devices", "corekin.core", 7, false, both),
                new CapsuleDescriptor(CapsuleClock, "Clock & Show Desktop", "corekin.core", 8, false, both)
            ]));

        RegisterPack(new StaticWidgetPack(
            "corekin.corin.companion",
            "Corin Constellation Bridge Pack",
            "1.1.0",
            null,
            [
                new CapsuleDescriptor(CapsuleCorin, "Corin Companion", "corekin.corin.companion", 9, true, both)
            ]));
    }

    private sealed record StaticWidgetPack(
        string PackId,
        string Name,
        string Version,
        WorkspaceProfile? PrimaryProfile,
        IReadOnlyList<ICapsuleDescriptor> Capsules) : IWidgetPack;
}
