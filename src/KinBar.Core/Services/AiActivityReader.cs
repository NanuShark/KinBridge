using System.IO;
using System.Text.Json;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

public sealed record AiActivity(string Provider, DateOnly Day, long Tokens, DateTimeOffset Last, string Session);

public static class AiSpending
{
    public static string Key(string provider, DateOnly day) => provider + "/" + day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static KinBarConfig InCurrency(KinBarConfig config, string code, decimal? perDollar)
    {
        var amounts = new KinBarConfig();
        if (perDollar is > 0)
        {
            amounts.AiMonthlyBudgetUsd = config.AiMonthlyBudgetUsd * perDollar.Value;
            foreach (var (key, value) in config.AiDailySpendUsd) amounts.AiDailySpendUsd[key] = value * perDollar.Value;
            foreach (var (key, value) in config.AiRatesUsdPerMillion) amounts.AiRatesUsdPerMillion[key] = value * perDollar.Value;
        }
        foreach (var (key, amount) in config.AiLocalAmounts)
        {
            if (!key.StartsWith(code + "/", StringComparison.Ordinal)) continue;
            var name = key[(code.Length + 1)..];
            if (name == "budget") amounts.AiMonthlyBudgetUsd = amount;
            else if (name.StartsWith("rate/", StringComparison.Ordinal)) amounts.AiRatesUsdPerMillion[name[5..]] = amount;
            else amounts.AiDailySpendUsd[name] = amount;
        }
        return amounts;
    }

    public static decimal? Estimate(KinBarConfig config, IEnumerable<AiActivity> activity, DateOnly day, string? provider = null)
    {
        decimal? estimate = null;
        foreach (var item in activity)
        {
            if (item.Day != day || (provider != null && item.Provider != provider) ||
                !config.AiRatesUsdPerMillion.TryGetValue(item.Provider, out var rate) || rate <= 0 ||
                config.AiDailySpendUsd.ContainsKey(Key(item.Provider, day))) continue;
            estimate = (estimate ?? 0) + item.Tokens * rate / 1_000_000m;
        }
        return estimate;
    }

    public static decimal? Total(KinBarConfig config, DateOnly start, DateOnly end, string? provider = null)
    {
        decimal? sum = null;
        foreach (var (key, cost) in config.AiDailySpendUsd)
        {
            int slash = key.LastIndexOf('/');
            if (slash < 0 || (provider != null && key[..slash] != provider) ||
                !DateOnly.TryParseExact(key[(slash + 1)..], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var day) || day < start || day > end) continue;
            sum = (sum ?? 0) + cost;
        }
        return sum;
    }
}

// One background reader per bar. Keep counters and offsets only, never prompt or response text.
public sealed class AiActivityReader
{
    private readonly Dictionary<string, long> _offsets = new();
    private readonly Dictionary<string, AiActivity> _events = new();
    private readonly string _codex;
    private readonly string _claude;

    public AiActivityReader(string? codex = null, string? claude = null)
    {
        var home = Environment.GetEnvironmentVariable("USERPROFILE") ??
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _codex = Path.Combine(codex ?? Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(home, ".codex"), "sessions");
        _claude = Path.Combine(claude ?? Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Path.Combine(home, ".claude"), "projects");
    }

    public AiActivity[] Read()
    {
        var since = DateTime.Today.AddDays(-31);
        foreach (var root in new[] { _codex, _claude })
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in new DirectoryInfo(root).EnumerateFiles("*.jsonl", options))
                {
                    if (file.LastWriteTime < since) continue;
                    try { ReadNewLines(file.FullName, root == _codex); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var cutoffDay = DateOnly.FromDateTime(since);
        foreach (string staleKey in _events.Where(kv => kv.Value.Day < cutoffDay).Select(kv => kv.Key).ToList())
            _events.Remove(staleKey);
        foreach (string missingPath in _offsets.Keys.Where(p => !File.Exists(p)).ToList())
            _offsets.Remove(missingPath);
        return _events.Values.Where(x => x.Day >= cutoffDay)
            .GroupBy(x => (x.Provider, x.Day, x.Session))
            .Select(g => new AiActivity(g.Key.Provider, g.Key.Day, g.Sum(x => x.Tokens), g.Max(x => x.Last), g.Key.Session)).ToArray();
    }

    private void ReadNewLines(string path, bool codex)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long offset = _offsets.GetValueOrDefault(path);
        if (file.Length == offset) return;
        if (file.Length < offset) offset = 0;
        file.Position = offset;
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } line)
        {
            if (!line.Contains(codex ? "\"token_count\"" : "\"usage\"", StringComparison.Ordinal)) continue;
            try { ParseEvent(line, codex, Path.GetFileNameWithoutExtension(path)); }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
        }
        // Retry an incomplete trailing record on the next pass.
        if (file.Position > 0)
        {
            file.Position--;
            if (file.ReadByte() == '\n') _offsets[path] = file.Position;
        }
    }

    private void ParseEvent(string line, bool codex, string session)
    {
        using var doc = JsonDocument.Parse(line);
        var item = doc.RootElement;
        var timestamp = item.GetProperty("timestamp").GetDateTimeOffset();
        var day = DateOnly.FromDateTime(timestamp.LocalDateTime);
        if (codex)
        {
            var payload = item.GetProperty("payload");
            if (payload.GetProperty("type").GetString() != "token_count") return;
            var info = payload.GetProperty("info");
            var total = info.GetProperty("total_token_usage").GetProperty("total_tokens").GetInt64();
            var count = info.GetProperty("last_token_usage").GetProperty("total_tokens").GetInt64();
            if (count > 0) _events.TryAdd($"codex/{session}/{total}", new("Codex", day, count, timestamp, session));
        }
        else
        {
            if (item.GetProperty("type").GetString() != "assistant") return;
            var message = item.GetProperty("message");
            var usage = message.GetProperty("usage");
            long Tokens(string key) => usage.TryGetProperty(key, out var n) && n.TryGetInt64(out long v) ? v : 0;
            var count = Tokens("input_tokens") + Tokens("output_tokens") + Tokens("cache_read_input_tokens") + Tokens("cache_creation_input_tokens");
            if (count > 0 && message.GetProperty("id").GetString() is { Length: > 0 } id)
                _events["claude/" + id] = new("Claude Code", day, count, timestamp, session);
        }
    }
}
