using System.Diagnostics;
using System.IO;
using System.Text.Json;
using KinBridge;

namespace KinBar.App.Services;

internal static class KinDeckAccess
{
    internal enum SendResult { Sent, Unavailable, Unsupported, Failed }

    private sealed record Layout(Fence?[]? Fences);
    private sealed record Fence(string? Id, string? Title, string? PortalFolderPath, Tab?[]? Tabs, int ActiveTabIndex);
    private sealed record Tab(string? PortalFolderPath);
    private static readonly JsonSerializerOptions LayoutOptions = new() { PropertyNameCaseInsensitive = true };

    internal static List<(string Id, string Title)> ReadDestinations(string path)
    {
        var destinations = new List<(string, string)>();
        try
        {
            if (!File.Exists(path)) return destinations;
            var layout = JsonSerializer.Deserialize<Layout>(File.ReadAllText(path), LayoutOptions);
            foreach (var fence in layout?.Fences ?? [])
            {
                if (fence == null || string.IsNullOrWhiteSpace(fence.Id) || string.IsNullOrWhiteSpace(fence.Title))
                    continue;

                // Folder portals display disk contents, so a shortcut added to Items would be invisible.
                string? portal = fence.PortalFolderPath;
                if (fence.Tabs is { Length: > 0 } tabs)
                {
                    var active = tabs[Math.Clamp(fence.ActiveTabIndex, 0, tabs.Length - 1)];
                    if (active == null) continue;
                    portal = active.PortalFolderPath;
                }
                if (string.IsNullOrWhiteSpace(portal)) destinations.Add((fence.Id, fence.Title));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        return destinations;
    }

    internal static string? FindExecutable() => FindExecutable(AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static string? FindExecutable(string appDirectory, string localAppData)
    {
        const string exe = "KinDeck.App.exe";
        string installed = Path.Combine(localAppData, "Programs", "KinDeck");
        string[] candidates =
        [
            Path.Combine(appDirectory, exe),
            Path.Combine(installed, exe),
            Path.Combine(installed, "KinBridge", exe),
            Path.Combine(installed, "Standalone", exe)
        ];
        string? found = candidates.FirstOrDefault(File.Exists);
        if (found != null) return found;

        // Only look for sibling builds when running from KinBar's own build tree.
        var project = new DirectoryInfo(appDirectory).Parent?.Parent?.Parent;
        if (project?.Parent is null || !File.Exists(Path.Combine(project.FullName, "KinBar.App.csproj")))
            return null;
        string bin = Path.Combine(project.Parent.FullName, "KinDeck.App", "bin");
        return new[] { "Release", "Debug" }
            .Select(configuration => Path.Combine(bin, configuration, "net11.0-windows", exe))
            .FirstOrDefault(File.Exists);
    }

    internal static KinBridgePeerInfo? Running(KinBridgeNode? bridge)
    {
        try
        {
            return bridge?.DiscoverPeers().FirstOrDefault(p =>
                string.Equals(p.AppId, KinBridgeAppIds.KinDeck, StringComparison.OrdinalIgnoreCase));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool SupportsAdd(KinBridgePeerInfo peer) =>
        peer.Capabilities?.Contains("fences.add-item", StringComparer.OrdinalIgnoreCase) == true;

    internal static bool CanSend(KinBridgeNode? bridge) => bridge != null &&
        (Running(bridge) is { } peer ? SupportsAdd(peer) : FindExecutable() != null);

    internal static bool TryLaunch()
    {
        if (FindExecutable() is not { } exe) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            return process != null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    internal static async Task<SendResult> SendShortcutAsync(KinBridgeNode bridge,
        KinFenceAddItemPayload payload, Func<bool> launch)
    {
        // KinDeck owns the active tab, layout snapshots and writes to fences.json.
        var peer = Running(bridge);
        if (peer == null)
        {
            if (!launch()) return SendResult.Unavailable;
            var startup = Stopwatch.StartNew();
            while (peer == null && startup.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(100).ConfigureAwait(false);
                peer = Running(bridge);
            }
            if (peer == null) return SendResult.Failed;
        }
        if (!SupportsAdd(peer)) return SendResult.Unsupported;
        return await bridge.SendAsync(KinBridgeAppIds.KinDeck, KinBridgeTopics.FencesAddItem, payload)
            .ConfigureAwait(false) ? SendResult.Sent : SendResult.Failed;
    }
}
