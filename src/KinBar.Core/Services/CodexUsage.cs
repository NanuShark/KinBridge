using System.IO;
using System.Text.Json;

namespace KinBar.Core.Services;

public sealed record UsageWindow(int Minutes, double Remaining, DateTimeOffset Reset)
{
    public string Label => Minutes switch
    {
        10080 => "Weekly",
        _ when Minutes % 60 == 0 => $"{Minutes / 60}-hour",
        _ => $"{Minutes}-minute"
    };

    public string Countdown(DateTimeOffset now)
    {
        var left = Reset - now;
        if (left <= TimeSpan.Zero) return "Awaiting update";
        if (left.TotalDays >= 1) return $"{left.Days}d {left.Hours}h";
        if (left.TotalHours >= 1) return $"{left.Hours}h {left.Minutes}m";
        return $"{Math.Ceiling(left.TotalMinutes)}m";
    }
}

public sealed record CodexUsage(DateTimeOffset Recorded, UsageWindow? Primary, UsageWindow? Secondary)
{
    public UsageWindow? Lowest(DateTimeOffset now) =>
        new[] { Primary, Secondary }.OfType<UsageWindow>().Where(w => w.Reset > now)
            .MinBy(w => w.Remaining);

    internal static CodexUsage? Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.GetProperty("type").GetString() != "event_msg") return null;
            var payload = root.GetProperty("payload");
            if (payload.GetProperty("type").GetString() != "token_count") return null;
            var limits = payload.GetProperty("rate_limits");
            if (limits.ValueKind != JsonValueKind.Object ||
                (limits.TryGetProperty("limit_id", out var id) && id.GetString() is not (null or "codex"))) return null;
            var recorded = root.GetProperty("timestamp").GetDateTimeOffset();
            UsageWindow? Read(string name)
            {
                if (!limits.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object ||
                    !w.TryGetProperty("used_percent", out var used) || !used.TryGetDouble(out double percent) ||
                    !double.IsFinite(percent) || percent < 0 ||
                    !w.TryGetProperty("window_minutes", out var duration) || !duration.TryGetInt32(out int minutes) || minutes <= 0 ||
                    !w.TryGetProperty("resets_at", out var reset) || !reset.TryGetInt64(out long seconds) ||
                    seconds <= recorded.ToUnixTimeSeconds() || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) return null;
                return new(minutes, Math.Max(0, 100 - percent), DateTimeOffset.FromUnixTimeSeconds(seconds));
            }
            var primary = Read("primary");
            var secondary = Read("secondary");
            return primary == null && secondary == null ? null : new(recorded, primary, secondary);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }
}

public sealed class UsageForecast
{
    private readonly Queue<CodexUsage> _samples = new();

    public string Estimate(CodexUsage? sample, DateTimeOffset now)
    {
        if (sample == null || sample.Recorded < now.AddMinutes(-10) || sample.Recorded > now)
        {
            _samples.Clear();
            return "Waiting for recent usage";
        }
        while (_samples.TryPeek(out var oldest) && oldest.Recorded < now.AddMinutes(-30)) _samples.Dequeue();
        if (_samples.Count == 0 || sample.Recorded > _samples.Last().Recorded) _samples.Enqueue(sample);
        double soonest = double.PositiveInfinity;
        string label = "";
        bool measured = false;
        foreach (var w in new[] { sample.Primary, sample.Secondary }.OfType<UsageWindow>())
        {
            if (w.Reset <= now) continue;
            if (w.Remaining <= 0) return $"{w.Label} limit reached";
            foreach (var past in _samples)
            {
                var before = new[] { past.Primary, past.Secondary }.OfType<UsageWindow>()
                    .FirstOrDefault(p => p.Minutes == w.Minutes && p.Reset == w.Reset);
                double span = (sample.Recorded - past.Recorded).TotalMinutes;
                if (before == null || span < 5 || before.Remaining <= w.Remaining) continue;
                measured = true;
                double minutes = span * w.Remaining / (before.Remaining - w.Remaining);
                if (minutes < soonest && minutes < (w.Reset - now).TotalMinutes)
                    (soonest, label) = (minutes, w.Label);
                break;
            }
        }
        if (!measured) return "Estimating pace · needs 5+ minutes of recent usage";
        if (!double.IsFinite(soonest)) return "At this pace, measured limits should reset first";
        int m = (int)Math.Ceiling(soonest);
        string time = m < 60 ? $"{m} min" : $"{m / 60}h {m % 60}m";
        return $"At this pace, {label} limit in about {time}";
    }
}

// Only retain quota fields from recent local session events. No credentials or network calls.
public sealed class CodexUsageReader
{
    private readonly string _sessions;
    private readonly Dictionary<string, (long Size, DateTime Modified, CodexUsage? Usage)> _cache = new();

    public CodexUsageReader(string? home = null)
    {
        home ??= Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ??
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        _sessions = Path.Combine(home, "sessions");
    }

    public CodexUsage? ReadLatest()
    {
        CodexUsage? latest = null;
        for (int day = 0; day < 8; day++)
        {
            var folder = Path.Combine(_sessions, DateTime.UtcNow.AddDays(-day).ToString("yyyy/MM/dd",
                System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl")
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(4))
                {
                    try
                    {
                        if (!_cache.TryGetValue(file.FullName, out var entry) ||
                            entry.Size != file.Length || entry.Modified != file.LastWriteTimeUtc)
                        {
                            entry = (file.Length, file.LastWriteTimeUtc, ReadTail(file.FullName));
                            _cache[file.FullName] = entry;
                        }
                        if (entry.Usage is { } value && (latest == null || value.Recorded > latest.Recorded))
                            latest = value;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (_cache.Count > 64) _cache.Clear();
        return latest;
    }

    private static CodexUsage? ReadTail(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] bytes = new byte[(int)Math.Min(stream.Length, 512 * 1024)];
        stream.Seek(-bytes.Length, SeekOrigin.End);
        int end = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        while (end > 0)
        {
            int start = bytes.AsSpan(0, end).LastIndexOf((byte)'\n') + 1;
            var line = bytes.AsSpan(start, end - start);
            if (line.IndexOf("\"rate_limits\""u8) >= 0 && line.IndexOf("\"token_count\""u8) >= 0 &&
                CodexUsage.Parse(System.Text.Encoding.UTF8.GetString(line)) is { } usage) return usage;
            end = start - 1;
        }
        return null;
    }
}
