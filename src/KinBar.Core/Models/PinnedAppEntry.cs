namespace KinBar.Core.Models;

public sealed class PinnedAppEntry
{
    public string DisplayName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string? ShortcutPath { get; set; }
    public string? Arguments { get; set; }

    public string LaunchTarget => !string.IsNullOrWhiteSpace(ShortcutPath) ? ShortcutPath : ExecutablePath;
}
