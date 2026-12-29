using System.IO;
using System.Text;
using System.Text.Json;
using KinDeck.App.Models;

namespace KinDeck.App.Services;

public sealed class KinDeckPersistenceService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public string ConfigFilePath { get; }

    public KinDeckPersistenceService(string? configFilePath = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CoreKin",
                "KinDeck",
                "fences.json")
            : configFilePath;
    }

    public KinDeckConfig Load()
    {
        try
        {
            if (!File.Exists(ConfigFilePath))
            {
                var seeded = CreateDefaultConfig();
                Save(seeded);
                return seeded;
            }

            string json = File.ReadAllText(ConfigFilePath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<KinDeckConfig>(json, JsonOptions);
            if (loaded is null) return CreateDefaultConfig();
            loaded.Fences ??= [];
            return loaded;
        }
        catch
        {
            return CreateDefaultConfig();
        }
    }

    public void Save(KinDeckConfig config)
    {
        try
        {
            string? dir = Path.GetDirectoryName(ConfigFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = $"{ConfigFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions), Encoding.UTF8);
            File.Move(tmp, ConfigFilePath, overwrite: true);
        }
        catch
        {
            // Keep UI responsive even if disk write fails transiently.
        }
    }

    public static KinDeckConfig CreateDefaultConfig()
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        var quickItems = new List<FenceItemEntry>();
        TryAddApp(quickItems, "Explorer", Path.Combine(winDir, "explorer.exe"));
        TryAddApp(quickItems, "Notepad", Path.Combine(sysDir, "notepad.exe"));
        TryAddApp(quickItems, "Calculator", Path.Combine(sysDir, "calc.exe"));

        return new KinDeckConfig
        {
            SchemaVersion = 1,
            FencesVisible = true,
            SnapToGrid = true,
            GridSize = 12,
            Fences =
            [
                new FenceConfig
                {
                    Title = "Quick Launch",
                    Left = 48,
                    Top = 48,
                    Width = 320,
                    Height = 228,
                    AccentHex = "#A88BFF",
                    Items = quickItems
                },
                new FenceConfig
                {
                    Title = "Desktop Portal",
                    Left = 388,
                    Top = 48,
                    Width = 340,
                    Height = 256,
                    AccentHex = "#80E6FF",
                    PortalFolderPath = Directory.Exists(desktop) ? desktop : null
                }
            ]
        };
    }

    private static void TryAddApp(List<FenceItemEntry> items, string label, string path)
    {
        if (File.Exists(path))
        {
            items.Add(new FenceItemEntry { Label = label, TargetPath = path });
        }
    }
}
