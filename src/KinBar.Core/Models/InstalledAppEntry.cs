using System.Windows.Media.Imaging;

namespace KinBar.Core.Models;

public sealed record InstalledAppEntry
{
    public required string DisplayName { get; init; }
    public required string ShortcutPath { get; init; }
    public string ExecutablePath { get; init; } = string.Empty;
    public string FolderName { get; init; } = string.Empty;
    public BitmapSource? Icon { get; init; }
}
