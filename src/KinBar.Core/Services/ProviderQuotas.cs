using System.Diagnostics;
using System.IO;
using System.Text.Json;
using GitHub.Copilot;

namespace KinBar.Core.Services;

public sealed record ProviderLimit(string Label, double Remaining, DateTimeOffset? Reset)
{
    public bool Current => !Reset.HasValue || Reset > DateTimeOffset.Now;
    public string ResetText => Reset is { } reset
        ? Current ? $"Resets {reset.LocalDateTime:ddd HH:mm} ({new UsageWindow(1, Remaining, reset).Countdown(DateTimeOffset.Now)})" : "Awaiting update"
        : "No reset reported";
}

public sealed record QuotaReport(string Status, ProviderLimit[] Limits);

public static class ProviderQuotas
{
    public static readonly string AgyPath = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ??
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "bin", "agy.exe");

    public static async Task<QuotaReport> ReadAsync(string provider, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            if (provider == "GitHub Copilot")
            {
                await using var client = new CopilotClient();
                await client.StartAsync(timeout.Token);
                var auth = await client.GetAuthStatusAsync(timeout.Token);
                if (!auth.IsAuthenticated) return new("Sign in to Copilot CLI", []);
                var response = await client.Rpc.Account.GetQuotaAsync(null, null, timeout.Token);
                var limits = new List<ProviderLimit>();
                bool unlimited = false;
                foreach (var (key, quota) in response.QuotaSnapshots)
                {
                    if (quota.IsUnlimitedEntitlement) { unlimited = true; continue; }
                    double percent = quota.RemainingPercentage;
                    if (!(percent >= 0 && percent <= 100)) continue;
                    limits.Add(new(key.Replace('_', ' '), percent,
                        quota.ResetDate));
                }
                return new(limits.Count > 0 ? "" : unlimited ? "Unlimited" : "No quota reported", limits.ToArray());
            }
            if (provider == "Antigravity")
            {
                if (!File.Exists(AgyPath)) return new("CLI not installed", []);
                using var process = Process.Start(new ProcessStartInfo(AgyPath, "usage --json")
                {
                    WorkingDirectory = Path.GetDirectoryName(AgyPath)!,
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
                })!;
                process.StandardInput.Close();
                try
                {
                    var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                    var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
                    await process.WaitForExitAsync(timeout.Token);
                    await errors;
                    return process.ExitCode == 0 ? ParseAgy(await output) : new("Check agy sign-in", []);
                }
                finally { if (!process.HasExited) process.Kill(); }
            }
            if (provider == "Claude Code")
            {
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CoreKin", "KinBar", "claude-limits.json");
                if (!File.Exists(file)) return new("Status line not linked", []);
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7)) return new("Awaiting Claude update", []);
                return ParseClaude(await File.ReadAllTextAsync(file, timeout.Token));
            }
        }
        catch (OperationCanceledException) { return new("Check timed out", []); }
        catch (Exception) { return new("Quota check failed", []); }
        return new("Limits unavailable", []);
    }

    internal static QuotaReport ParseAgy(string json)
    {
        using var doc = JsonDocument.Parse(json);
        List<ProviderLimit> limits = [];
        foreach (var group in doc.RootElement.GetProperty("command").GetProperty("data").GetProperty("groups").EnumerateArray())
        {
            string name = group.GetProperty("name").GetString() ?? "Models";
            foreach (var bucket in group.GetProperty("buckets").EnumerateArray())
            {
                if (!bucket.TryGetProperty("remaining_fraction", out var fraction) ||
                    !fraction.TryGetDouble(out var left) || left is < 0 or > 1) continue;
                string window = bucket.GetProperty("window").GetString() ?? "";
                string label = window.Contains("week", StringComparison.OrdinalIgnoreCase) ? "Weekly" :
                    window == "5h" ? "5-hour" : window;
                DateTimeOffset? reset = bucket.TryGetProperty("reset_time", out var time) &&
                    time.ValueKind == JsonValueKind.String && time.TryGetDateTimeOffset(out var date) ? date : null;
                limits.Add(new($"{name} / {label}", left * 100, reset));
            }
        }
        return new(limits.Count == 0 ? "No quota reported" : "", limits.ToArray());
    }

    internal static QuotaReport ParseClaude(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var limits = new List<ProviderLimit>();
        foreach (var (key, label) in new[] { ("five_hour", "5-hour"), ("seven_day", "Weekly") })
        {
            if (doc.RootElement.TryGetProperty(key, out var bucket) && bucket.ValueKind == JsonValueKind.Object &&
                bucket.TryGetProperty("used_percentage", out var used) && used.TryGetDouble(out var pct) && pct is >= 0 and <= 100 &&
                bucket.TryGetProperty("resets_at", out var reset) && reset.TryGetInt64(out var seconds))
                limits.Add(new(label, 100 - pct, DateTimeOffset.FromUnixTimeSeconds(seconds)));
        }
        return new(limits.Count == 0 ? "No quota reported" : "", limits.ToArray());
    }
}
