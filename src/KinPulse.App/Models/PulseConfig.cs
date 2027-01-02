using System.IO;
using System.Text;
using System.Text.Json;

namespace KinPulse.App.Models;

public enum PulseAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomRight,
    Custom
}

public enum PulseLayout
{
    CompactPill,
    CornerStack
}

public enum PulseTransparency
{
    Sheer,
    Light,
    Frosted
}

public sealed class PulseConfig
{
    public int SchemaVersion { get; set; } = 1;
    public bool IsVisible { get; set; } = true;
    public bool IsClickThrough { get; set; } = true;
    public bool AutoShowInGames { get; set; } = true;
    public PulseAnchor Anchor { get; set; } = PulseAnchor.TopRight;
    public PulseLayout Layout { get; set; } = PulseLayout.CompactPill;
    public PulseTransparency Transparency { get; set; } = PulseTransparency.Sheer;
    public double CustomLeft { get; set; } = 40;
    public double CustomTop { get; set; } = 40;
    public bool ShowCpu { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowRam { get; set; } = true;
    public bool ShowTemps { get; set; } = true;
    public bool ShowClock { get; set; } = true;
    public bool ShowSessionTimer { get; set; } = true;
    /// <summary>Minutes before the subtle partner-saver "Time check" amber highlight appears (0 = off).</summary>
    public int ReminderMinutes { get; set; } = 120;
    public List<string> IgnoredFullscreenProcesses { get; set; } =
    [
        "chrome", "msedge", "firefox", "brave", "opera", "vlc", "mpv", "mstsc"
    ];
    public bool HasAttemptedSensorSetup { get; set; }
}

public sealed class PulsePersistenceService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public string ConfigFilePath { get; }

    public PulsePersistenceService(string? configFilePath = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CoreKin",
                "KinPulse",
                "config.json")
            : configFilePath;
    }

    public PulseConfig Load()
    {
        try
        {
            if (!File.Exists(ConfigFilePath))
            {
                var seeded = new PulseConfig();
                Save(seeded);
                return seeded;
            }
            string json = File.ReadAllText(ConfigFilePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<PulseConfig>(json, JsonOptions) ?? new PulseConfig();
        }
        catch
        {
            return new PulseConfig();
        }
    }

    public void Save(PulseConfig config)
    {
        try
        {
            string? dir = Path.GetDirectoryName(ConfigFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = $"{ConfigFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions), Encoding.UTF8);
            File.Move(tmp, ConfigFilePath, overwrite: true);
        }
        catch { }
    }
}
