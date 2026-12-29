namespace KinBar.Core.Models;

/// <summary>
/// Persisted position & link state for a single modular KinBar capsule.
/// </summary>
public sealed class CapsuleLayoutState
{
    public string Id { get; set; } = string.Empty;
    public bool IsLinked { get; set; } = true;
    public int LinkedOrder { get; set; }
    public double? FreeformX { get; set; }
    public double? FreeformY { get; set; }
    public double UnlinkedX { get; set; } = 120;
    public double UnlinkedY { get; set; } = 120;
    public bool IsVisible { get; set; } = true;

    public CapsuleLayoutState Clone() => new()
    {
        Id = Id,
        IsLinked = IsLinked,
        LinkedOrder = LinkedOrder,
        FreeformX = FreeformX,
        FreeformY = FreeformY,
        UnlinkedX = UnlinkedX,
        UnlinkedY = UnlinkedY,
        IsVisible = IsVisible
    };
}
