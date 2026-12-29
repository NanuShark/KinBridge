using System.Windows.Media.Imaging;

namespace KinBar.Core.Models;

public sealed record RunningAppItem
{
    public IReadOnlyList<RunningAppItem> Windows { get; init; } = [];
    public required string Key { get; init; }
    public IntPtr Hwnd { get; init; }
    public uint ProcessId { get; init; }
    public required string Title { get; init; }
    public required string ExecutablePath { get; init; }
    public string? ShortcutPath { get; init; }
    public string? Arguments { get; init; }
    public bool IsActive { get; init; }
    public bool IsMinimized { get; init; }
    public bool IsPinned { get; init; }
    public bool IsRunning { get; init; }
    public BitmapSource? Icon { get; init; }

    public string LaunchTarget => !string.IsNullOrWhiteSpace(ShortcutPath) ? ShortcutPath : ExecutablePath;
}
