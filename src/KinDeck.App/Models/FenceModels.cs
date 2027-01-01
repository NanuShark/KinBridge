namespace KinDeck.App.Models;

public enum FenceDockSide
{
    None = 0,
    Left = 1,
    Right = 2
}

public sealed class FenceItemEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
}

public sealed class FenceTabConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Tab";
    public string? PortalFolderPath { get; set; }
    public List<FenceItemEntry> Items { get; set; } = [];
}

public sealed class FenceSortRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New Rule";
    public bool Enabled { get; set; } = true;
    public string Extensions { get; set; } = string.Empty;
    public string NameContains { get; set; } = string.Empty;
    public string SourceFolder { get; set; } = "Desktop";
    public string TargetFenceId { get; set; } = string.Empty;
    public string? TargetTabTitle { get; set; }
    public bool MoveIntoPortal { get; set; }
}

public sealed class FenceConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "New Fence";
    public double Left { get; set; } = 60;
    public double Top { get; set; } = 60;
    public double Width { get; set; } = 316;
    public double Height { get; set; } = 236;
    public bool IsRolledUp { get; set; }
    public bool IsLocked { get; set; }
    public FenceDockSide DockedSide { get; set; } = FenceDockSide.None;
    public string? PortalFolderPath { get; set; }
    public int? RadiusOverride { get; set; }
    public bool? CardTabsOverride { get; set; }
    public bool ShowLabels { get; set; } = true;
    public bool CompactIcons { get; set; }
    public const string DefaultAccent = "#A4D6B5";
    public const string PortalAccent = "#E7C591";
    public string AccentHex { get; set; } = DefaultAccent;
    public List<FenceItemEntry> Items { get; set; } = [];
    public List<FenceTabConfig> Tabs { get; set; } = [];
    public int ActiveTabIndex { get; set; }
}

public sealed class KinDeckConfig
{
    public int SchemaVersion { get; set; } = 1;
    public bool FencesVisible { get; set; } = true;
    public bool SnapToGrid { get; set; } = true;
    public int GridSize { get; set; } = 12;
    public bool SingleClickToOpen { get; set; } = true;
    public bool HoverExpandRolledUp { get; set; } = true;
    public bool DoubleClickDesktopToToggle { get; set; } = true;
    public List<FenceSortRule> SortRules { get; set; } = [];
    public List<FenceConfig> Fences { get; set; } = [];
}
