using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

public sealed record WeatherDay(
    string Label,
    int Code,
    double HighC,
    double LowC,
    int RainChancePercent);

public sealed record WeatherCityMatch(
    string Name,
    string Region,
    string Country,
    double Latitude,
    double Longitude)
{
    public string Display => string.IsNullOrWhiteSpace(Region)
        ? $"{Name}, {Country}"
        : $"{Name}, {Region}, {Country}";
}

public sealed record WeatherSnapshot(
    string LocationName,
    double TempC,
    double FeelsLikeC,
    double HighC,
    double LowC,
    int HumidityPercent,
    double WindKmh,
    int RainChancePercent,
    int WeatherCode,
    bool IsDay,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<WeatherDay> Daily);

/// <summary>
/// Lightweight, keyless weather service using Open-Meteo and IP-based fallback city lookup.
/// Never throws, refreshes every 20 minutes while active, and requires zero API keys or accounts.
/// </summary>
public sealed class WeatherService : IDisposable
{
    private static readonly HttpClient Http = CreateHttpClient();

    private readonly KinBarConfig _config;
    private readonly Action _saveConfig;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _disposed;

    public WeatherSnapshot? LatestSnapshot { get; private set; }
    public bool IsLoading { get; private set; }
    public string? LastError { get; private set; }
    public event Action<WeatherSnapshot?>? WeatherUpdated;

    public WeatherService(KinBarConfig config, Action saveConfig)
    {
        _config = config;
        _saveConfig = saveConfig;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"KinBar/{typeof(WeatherService).Assembly.GetName().Version!.ToString(3)}");
        return client;
    }

    public void Start()
    {
        if (_disposed || _cts is not null) return;
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;
        _loopTask = Task.Run(async () =>
        {
            await RefreshAsync(force: true, ct).ConfigureAwait(false);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(20));
            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    await RefreshAsync(force: false, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    public void Pause()
    {
        if (_cts is null) return;
        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
        _cts = null;
        _loopTask = null;
    }

    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    public async Task RefreshAsync(bool force = false, CancellationToken ct = default)
    {
        if (_disposed) return;
        if (!force && LatestSnapshot is { } snap && DateTimeOffset.UtcNow - snap.UpdatedAt < TimeSpan.FromMinutes(5))
            return;
        if (!force && !await _fetchLock.WaitAsync(0, ct).ConfigureAwait(false))
            return;
        if (force)
            await _fetchLock.WaitAsync(ct).ConfigureAwait(false);

        IsLoading = true;
        LastError = null;
        try
        {
            if (_config.WeatherLatitude is null || _config.WeatherLongitude is null)
            {
                var auto = await ResolveApproxLocationAsync(ct).ConfigureAwait(false);
                if (auto is not null)
                {
                    _config.WeatherLocation = auto.Value.Name;
                    _config.WeatherLatitude = auto.Value.Lat;
                    _config.WeatherLongitude = auto.Value.Lon;
                    _saveConfig();
                }
                else
                {
                    LastError = "Set a city to load weather";
                    WeatherUpdated?.Invoke(LatestSnapshot);
                    return;
                }
            }

            string lat = _config.WeatherLatitude!.Value.ToString("0.####", CultureInfo.InvariantCulture);
            string lon = _config.WeatherLongitude!.Value.ToString("0.####", CultureInfo.InvariantCulture);
            string url = $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}" +
                         "&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,weather_code,wind_speed_10m" +
                         "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset" +
                         "&timezone=auto&forecast_days=5";

            string json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("current", out var cur))
            {
                LastError = "Weather data unavailable";
                WeatherUpdated?.Invoke(LatestSnapshot);
                return;
            }

            double tempC = ReadDouble(cur, "temperature_2m");
            double feelsC = ReadDouble(cur, "apparent_temperature", tempC);
            int humidity = (int)Math.Round(ReadDouble(cur, "relative_humidity_2m"));
            double wind = ReadDouble(cur, "wind_speed_10m");
            int code = (int)ReadDouble(cur, "weather_code");
            bool isDay = ReadDouble(cur, "is_day", 1) >= 0.5;
            string currentTimeStr = cur.TryGetProperty("time", out var tEl) ? tEl.GetString() ?? string.Empty : string.Empty;

            double highC = tempC;
            double lowC = tempC;
            int rainChance = 0;
            var dailyList = new List<WeatherDay>();

            if (root.TryGetProperty("daily", out var daily))
            {
                // Cross-check day/night against today's local sunrise & sunset.
                if (daily.TryGetProperty("sunrise", out var srArr) && srArr.ValueKind == JsonValueKind.Array && srArr.GetArrayLength() > 0 &&
                    daily.TryGetProperty("sunset", out var ssArr) && ssArr.ValueKind == JsonValueKind.Array && ssArr.GetArrayLength() > 0 &&
                    DateTime.TryParse(srArr[0].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var sunrise) &&
                    DateTime.TryParse(ssArr[0].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var sunset))
                {
                    DateTime nowLocal = DateTime.TryParse(currentTimeStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                        ? parsed
                        : DateTime.Now;
                    isDay = nowLocal >= sunrise && nowLocal < sunset;
                }

                if (daily.TryGetProperty("time", out var dt) && dt.ValueKind == JsonValueKind.Array &&
                    daily.TryGetProperty("temperature_2m_max", out var hiArr) && hiArr.ValueKind == JsonValueKind.Array &&
                    daily.TryGetProperty("temperature_2m_min", out var loArr) && loArr.ValueKind == JsonValueKind.Array)
                {
                    JsonElement codeArr = default;
                    bool hasCodes = daily.TryGetProperty("weather_code", out codeArr) && codeArr.ValueKind == JsonValueKind.Array;
                    JsonElement probArr = default;
                    bool hasProb = daily.TryGetProperty("precipitation_probability_max", out probArr) && probArr.ValueKind == JsonValueKind.Array;

                    int count = Math.Min(dt.GetArrayLength(), Math.Min(hiArr.GetArrayLength(), loArr.GetArrayLength()));
                    for (int i = 0; i < count && dailyList.Count < 5; i++)
                    {
                        string rawDate = dt[i].GetString() ?? string.Empty;
                        string label = i == 0
                            ? "Today"
                            : DateTime.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                                ? d.ToString("ddd", CultureInfo.InvariantCulture)
                                : rawDate;
                        double hi = hiArr[i].ValueKind == JsonValueKind.Number ? hiArr[i].GetDouble() : tempC;
                        double lo = loArr[i].ValueKind == JsonValueKind.Number ? loArr[i].GetDouble() : tempC;
                        int dCode = hasCodes && i < codeArr.GetArrayLength() && codeArr[i].ValueKind == JsonValueKind.Number
                            ? (int)codeArr[i].GetDouble()
                            : code;
                        int dRain = hasProb && i < probArr.GetArrayLength() && probArr[i].ValueKind == JsonValueKind.Number
                            ? Math.Clamp((int)Math.Round(probArr[i].GetDouble()), 0, 100)
                            : 0;
                        dailyList.Add(new WeatherDay(label, dCode, hi, lo, dRain));
                    }

                    if (dailyList.Count > 0)
                    {
                        highC = dailyList[0].HighC;
                        lowC = dailyList[0].LowC;
                        rainChance = dailyList[0].RainChancePercent;
                    }
                }
            }

            string city = string.IsNullOrWhiteSpace(_config.WeatherLocation) ? "Local Weather" : _config.WeatherLocation;
            LatestSnapshot = new WeatherSnapshot(
                city, tempC, feelsC, highC, lowC, humidity, wind, rainChance, code, isDay, DateTimeOffset.UtcNow, dailyList);
            LastError = null;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            LastError = "Offline · retry shortly";
        }
        finally
        {
            IsLoading = false;
            _fetchLock.Release();
            if (!_disposed) WeatherUpdated?.Invoke(LatestSnapshot);
        }
    }

    public static async Task<List<WeatherCityMatch>> SearchCitiesAsync(string query, CancellationToken ct = default)
    {
        var list = new List<WeatherCityMatch>();
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2) return list;
        try
        {
            string url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query.Trim())}&count=5&language=en&format=json";
            string json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var r in results.EnumerateArray())
            {
                string name = r.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                string region = r.TryGetProperty("admin1", out var a) ? a.GetString() ?? string.Empty : string.Empty;
                string country = r.TryGetProperty("country", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                double lat = ReadDouble(r, "latitude", double.NaN);
                double lon = ReadDouble(r, "longitude", double.NaN);
                if (!string.IsNullOrWhiteSpace(name) && double.IsFinite(lat) && double.IsFinite(lon))
                    list.Add(new WeatherCityMatch(name, region, country, lat, lon));
            }
        }
        catch { }
        return list;
    }

    public async Task SetLocationAsync(WeatherCityMatch city)
    {
        _config.WeatherLocation = city.Name;
        _config.WeatherLatitude = city.Latitude;
        _config.WeatherLongitude = city.Longitude;
        _saveConfig();
        await RefreshAsync(force: true).ConfigureAwait(false);
    }

    public void ToggleUnits()
    {
        _config.WeatherUseFahrenheit = !_config.WeatherUseFahrenheit;
        _saveConfig();
        WeatherUpdated?.Invoke(LatestSnapshot);
    }

    private static async Task<(string Name, double Lat, double Lon)?> ResolveApproxLocationAsync(CancellationToken ct)
    {
        try
        {
            string json = await Http.GetStringAsync("https://ipwho.is/", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            bool ok = !root.TryGetProperty("success", out var sEl) || sEl.ValueKind != JsonValueKind.False;
            if (ok &&
                root.TryGetProperty("latitude", out var latEl) && latEl.ValueKind == JsonValueKind.Number &&
                root.TryGetProperty("longitude", out var lonEl) && lonEl.ValueKind == JsonValueKind.Number)
            {
                string city = root.TryGetProperty("city", out var cEl) ? cEl.GetString() ?? "Local" : "Local";
                return (city, latEl.GetDouble(), lonEl.GetDouble());
            }
        }
        catch { }

        try
        {
            string json = await Http.GetStringAsync("https://ipapi.co/json/", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("latitude", out var latEl) && latEl.ValueKind == JsonValueKind.Number &&
                root.TryGetProperty("longitude", out var lonEl) && lonEl.ValueKind == JsonValueKind.Number)
            {
                string city = root.TryGetProperty("city", out var cEl) ? cEl.GetString() ?? "Local" : "Local";
                return (city, latEl.GetDouble(), lonEl.GetDouble());
            }
        }
        catch { }

        return null;
    }

    private static double ReadDouble(JsonElement el, string name, double fallback = 0) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number ? prop.GetDouble() : fallback;

    public static string DescribeCode(int code, bool isDay = true) => code switch
    {
        0 => isDay ? "Clear" : "Clear night",
        1 => "Mostly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        56 or 57 => "Freezing drizzle",
        61 or 63 or 65 => "Rain",
        66 or 67 => "Freezing rain",
        71 or 73 or 75 or 77 => "Snow",
        80 or 81 or 82 => "Showers",
        85 or 86 => "Snow showers",
        95 or 96 or 99 => "Thunderstorm",
        _ => "Cloudy"
    };

    public static string SymbolForCode(int code, bool isDay) => code switch
    {
        0 or 1 => isDay ? "\u2600" : "\u263E",
        2 => isDay ? "\u26C5" : "\u263E",
        3 or 45 or 48 => "\u2601",
        51 or 53 or 55 or 56 or 57 or 61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => "\u2614",
        71 or 73 or 75 or 77 or 85 or 86 => "\u2744",
        95 or 96 or 99 => "\u26A1",
        _ => "\u2601"
    };

    public static string ColorHexForCode(int code, bool isDay) => code switch
    {
        0 or 1 => isDay ? "#FBBF24" : "#C4B5FD",
        2 => isDay ? "#FDE047" : "#A5B4FC",
        3 or 45 or 48 => "#CBD5E1",
        51 or 53 or 55 or 56 or 57 or 61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => "#7DD3FC",
        71 or 73 or 75 or 77 or 85 or 86 => "#E0F2FE",
        95 or 96 or 99 => "#FDE047",
        _ => "#CBD5E1"
    };

    public static string FormatTemp(double tempC, bool fahrenheit, bool includeUnit = true)
    {
        double val = fahrenheit ? tempC * 9.0 / 5.0 + 32.0 : tempC;
        return includeUnit ? $"{Math.Round(val):0}°{(fahrenheit ? "F" : "C")}" : $"{Math.Round(val):0}°";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Pause();
    }
}
