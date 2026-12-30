using System.Windows.Media.Imaging;

namespace KinBar.Core.Models;

public enum ClipboardItemKind
{
    Text = 0,
    Image = 1,
    File = 2,
    Link = 3
}

/// <summary>
/// Strictly in-memory clipboard history item (never serialized to disk).
/// </summary>
public sealed record ClipboardEntry
{
    public required Guid Id { get; init; }
    public required ClipboardItemKind Kind { get; init; }
    public required DateTime CapturedAt { get; init; }
    public string? FullText { get; init; }
    public string PreviewText { get; init; } = string.Empty;
    public BitmapSource? ImageThumbnail { get; init; }
    public BitmapSource? FullImage { get; init; }
    public IReadOnlyList<string>? FilePaths { get; init; }
    public string? ColorHex { get; init; }
    public string MetaLabel { get; init; } = string.Empty;
}
