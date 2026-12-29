using System.Windows.Media.Imaging;

namespace KinBar.Core.Models;

public sealed record MediaState
{
    public static readonly MediaState Empty = new()
    {
        HasSession = false,
        IsPlaying = false,
        Title = "Nothing playing",
        Artist = "Media idle",
        SourceAppName = string.Empty
    };

    public bool HasSession { get; init; }
    public bool IsPlaying { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string AlbumTitle { get; init; } = string.Empty;
    public string AlbumArtist { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public int TrackNumber { get; init; }
    public int AlbumTrackCount { get; init; }
    public string Genres { get; init; } = string.Empty;
    public bool CanPrevious { get; init; } = true;
    public bool CanNext { get; init; } = true;
    public bool IsShuffleSupported { get; init; }
    public bool IsShuffleActive { get; init; }
    public bool IsRepeatSupported { get; init; }
    public string RepeatMode { get; init; } = "None";
    public string SourceAppName { get; init; } = string.Empty;
    public BitmapSource? Thumbnail { get; init; }
}
