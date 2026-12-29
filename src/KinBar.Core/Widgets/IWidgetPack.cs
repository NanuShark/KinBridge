using KinBar.Core.Models;

namespace KinBar.Core.Widgets;

/// <summary>
/// A modular widget pack that contributes capsules to Personal, Business, or opt-in companion workspaces.
/// </summary>
public interface IWidgetPack
{
    string PackId { get; }
    string Name { get; }
    string Version { get; }
    WorkspaceProfile? PrimaryProfile { get; }
    IReadOnlyList<ICapsuleDescriptor> Capsules { get; }
}
