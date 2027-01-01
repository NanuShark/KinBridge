using System.IO;
using System.Text;
using System.Text.Json;
using KinDeck.App.Models;

namespace KinDeck.App.Services;

public sealed record FenceSnapshotInfo(int Index, DateTime SavedUtc, int FenceCount);

public sealed class KinDeckPersistenceService
{
    public const int MaxSnapshots = 3;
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

    private string SnapshotPath(int index)
    {
        string dir = Path.GetDirectoryName(ConfigFilePath) ?? string.Empty;
        return Path.Combine(dir, $"fences.snapshot.{index}.json");
    }

    public void Save(KinDeckConfig config, bool recordSnapshot = true)
    {
        try
        {
            string? dir = Path.GetDirectoryName(ConfigFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string newJson = JsonSerializer.Serialize(config, JsonOptions);

            if (recordSnapshot && File.Exists(ConfigFilePath))
            {
                try
                {
                    string existingJson = File.ReadAllText(ConfigFilePath, Encoding.UTF8);
                    if (!string.Equals(existingJson, newJson, StringComparison.Ordinal))
                    {
                        string oldest = SnapshotPath(MaxSnapshots);
                        if (File.Exists(oldest)) File.Delete(oldest);
                        for (int i = MaxSnapshots; i >= 2; i--)
                        {
                            string prev = SnapshotPath(i - 1);
                            string curr = SnapshotPath(i);
                            if (File.Exists(prev))
                                File.Move(prev, curr, overwrite: true);
                        }
                        File.Copy(ConfigFilePath, SnapshotPath(1), overwrite: true);
                    }
                }
                catch { }
            }

            string tmp = $"{ConfigFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, newJson, Encoding.UTF8);
            File.Move(tmp, ConfigFilePath, overwrite: true);
        }
        catch
        {
            // Keep UI responsive even if disk write fails transiently.
        }
    }

    public IReadOnlyList<FenceSnapshotInfo> ListSnapshots()
    {
        var result = new List<FenceSnapshotInfo>();
        for (int i = 1; i <= MaxSnapshots; i++)
        {
            string path = SnapshotPath(i);
            if (!File.Exists(path)) continue;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<KinDeckConfig>(json, JsonOptions);
                if (cfg is null) continue;
                result.Add(new FenceSnapshotInfo(i, File.GetLastWriteTimeUtc(path), cfg.Fences?.Count ?? 0));
            }
            catch { }
        }
        return result;
    }

    public KinDeckConfig? RestoreSnapshot(int index = 1)
    {
        if (index is < 1 or > MaxSnapshots) return null;
        string path = SnapshotPath(index);
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<KinDeckConfig>(json, JsonOptions);
            if (loaded is null) return null;
            loaded.Fences ??= [];
            Save(loaded, recordSnapshot: false);

            File.Delete(path);
            for (int i = index; i < MaxSnapshots; i++)
            {
                string next = SnapshotPath(i + 1);
                string curr = SnapshotPath(i);
                if (File.Exists(next))
                    File.Move(next, curr, overwrite: true);
            }

            return loaded;
        }
        catch
        {
            return null;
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
                    Top = 24,
                    Width = 320,
                    Height = 228,
                    AccentHex = FenceConfig.DefaultAccent,
                    Items = quickItems
                },
                new FenceConfig
                {
                    Title = "Desktop Portal",
                    Left = 388,
                    Top = 24,
                    Width = 340,
                    Height = 256,
                    AccentHex = FenceConfig.PortalAccent,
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
