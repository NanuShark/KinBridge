namespace KinBridge.Manager;

internal static class StaggeredStartup
{
    internal static readonly (string AppName, int DelayMs)[] LaunchOrder =
    [
        ("KinBar", 0),
        ("KinDeck", 2200),
        ("KinPulse", 4400)
    ];

    internal static IReadOnlyList<(string AppName, int DelayMs)> BuildPlan(IEnumerable<string> enabledApps)
    {
        var requested = new HashSet<string>(
            enabledApps.Where(n => !string.IsNullOrWhiteSpace(n)),
            StringComparer.OrdinalIgnoreCase);

        var plan = new List<(string AppName, int DelayMs)>();
        int idx = 0;
        foreach (var (appName, _) in LaunchOrder)
        {
            if (!requested.Contains(appName)) continue;
            plan.Add((appName, idx * 2200));
            idx++;
        }
        return plan;
    }

    internal static async Task<int> RunAsync(
        IReadOnlyList<(string AppName, int DelayMs)> plan,
        Func<string, bool> isRunning,
        Action<string> launch,
        CancellationToken token)
    {
        int previousDelay = 0;
        int launched = 0;

        foreach (var (appName, delayMs) in plan)
        {
            int waitMs = Math.Max(0, delayMs - previousDelay);
            if (waitMs > 0)
                await Task.Delay(waitMs, token);
            previousDelay = delayMs;

            if (token.IsCancellationRequested) break;
            if (isRunning(appName)) continue;

            try
            {
                launch(appName);
                launched++;
            }
            catch
            {
                // Keep launching remaining apps even if one fails.
            }
        }

        return launched;
    }
}
