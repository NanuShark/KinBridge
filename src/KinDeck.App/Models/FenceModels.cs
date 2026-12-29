namespace KinDeck.App.Models;

public sealed class FenceItemEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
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
    public string? PortalFolderPath { get; set; }
    public string AccentHex { get; set; } = "#A88BFF";
    public List<FenceItemEntry> Items { get; set; } = [];
}

public sealed class KinDeckConfig
{
    public int SchemaVersion { get; set; } = 1;
    public bool FencesVisible { get; set; } = true;
    public bool SnapToGrid { get; set; } = true;
    public int GridSize { get; set; } = 12;
    public List<FenceConfig> Fences { get; set; } = [];
}
