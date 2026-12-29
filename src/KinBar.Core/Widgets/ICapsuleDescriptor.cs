using KinBar.Core.Models;

namespace KinBar.Core.Widgets;

/// <summary>
/// Contract describing a modular KinBar capsule (designed to accommodate future IT Business packs and KinDeck patterns).
/// </summary>
public interface ICapsuleDescriptor
{
    string Id { get; }
    string DisplayName { get; }
    string PackId { get; }
    int DefaultOrder { get; }
    bool IsOptIn { get; }
    IReadOnlyCollection<WorkspaceProfile> SupportedProfiles { get; }
}

public sealed record CapsuleDescriptor(
    string Id,
    string DisplayName,
    string PackId,
    int DefaultOrder,
    bool IsOptIn,
    IReadOnlyCollection<WorkspaceProfile> SupportedProfiles) : ICapsuleDescriptor;
