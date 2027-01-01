using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using KinBar.Core.Interop;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

/// <summary>
/// Atomic JSON layout & settings persistence stored at %LOCALAPPDATA%\CoreKin\KinBar\config.json.
/// Automatically imports real Windows pinned taskbar apps on first run.
/// </summary>
public sealed class LayoutPersistenceService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ConfigFilePath { get; }
    public bool IsTemporary { get; private set; }

    public void BeginTrial() => IsTemporary = true;

    public void CommitTrial(KinBarConfig config)
    {
        WriteConfig(config);
        IsTemporary = false;
    }

    public LayoutPersistenceService(string? customConfigPath = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(customConfigPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CoreKin",
                "KinBar",
                "config.json")
            : customConfigPath;
    }

    public KinBarConfig Load()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                string json = File.ReadAllText(ConfigFilePath);
                KinBarConfig? loaded = JsonSerializer.Deserialize<KinBarConfig>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.PinnedApps ??= [];
                    loaded.DrawerPinnedApps ??= [];
                    loaded.CenterUtility = string.IsNullOrWhiteSpace(loaded.CenterUtility)
                        ? "KinDesk"
                        : loaded.CenterUtility is "Notes" or "Snip"
                            ? "StickyNotes"
                            : loaded.CenterUtility;
                    loaded.CenterUtilityCustomCommand ??= string.Empty;
                    loaded.UserDisplayName ??= string.Empty;
                    loaded.AiLocalAmounts ??= [];
                    loaded.AiRatesUsdPerMillion ??= [];
                    loaded.AiDailySpendUsd ??= [];
                    loaded.AiIdleMinutes = Math.Clamp(loaded.AiIdleMinutes, 1, 30);
                    loaded.EnabledWidgets?.TryAdd("network", loaded.NetOnBar || loaded.NetOnHover);
                    loaded.EnabledWidgets ??= KinBarConfig.CreateDefaultEnabledWidgets();
                    loaded.ProfileLayouts ??= [];

                    // Ensure all v1.1 core widgets exist in EnabledWidgets dictionary
                    foreach (var (k, v) in KinBarConfig.CreateDefaultEnabledWidgets())
                    {
                        loaded.EnabledWidgets.TryAdd(k, v);
                    }

                    if (loaded.SchemaVersion < 3)
                    {
                        loaded.EnabledWidgets["ai"] = false;
                        loaded.SchemaVersion = 3;
                        Save(loaded);
                    }

                    // One-time upgrade/import from real Windows taskbar pins
                    if (!loaded.HasImportedWindowsTaskbar)
                    {
                        var imported = WindowsTaskbarImportService.ImportPinnedApps();
                        if (imported.Count > 0)
                        {
                            loaded.PinnedApps = imported;
                            loaded.HasImportedWindowsTaskbar = true;
                        }
                        else if (loaded.PinnedApps.Count == 0)
                        {
                            loaded.PinnedApps = CreateFallbackPinnedApps();
                        }

                        if (loaded.DrawerPinnedApps.Count == 0)
                        {
                            loaded.DrawerPinnedApps = loaded.PinnedApps.Select(p => new PinnedAppEntry
                            {
                                DisplayName = p.DisplayName,
                                ExecutablePath = p.ExecutablePath,
                                ShortcutPath = p.ShortcutPath,
                                Arguments = p.Arguments
                            }).ToList();
                        }

                        Save(loaded);
                    }

                    return loaded;
                }
            }
        }
        catch
        {
            // Fall through to clean defaults on corrupt JSON.
        }

        KinBarConfig defaults = CreateDefaultConfig();
        Save(defaults);
        return defaults;
    }

    public void Save(KinBarConfig config)
    {
        if (!IsTemporary) WriteConfig(config);
    }

    private readonly object _writeLock = new();

    private void WriteConfig(KinBarConfig config)
    {
        lock (_writeLock)
        {
            string? directory = Path.GetDirectoryName(ConfigFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = $"{ConfigFilePath}.{Guid.NewGuid():N}.tmp";
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
        }
    }

    public static KinBarConfig CreateDefaultConfig()
    {
        var imported = WindowsTaskbarImportService.ImportPinnedApps();
        var pins = imported.Count > 0 ? imported : CreateFallbackPinnedApps();

        return new KinBarConfig
        {
            SchemaVersion = 3,
            SafePreviewMode = true,
            DockEdge = DockEdge.Bottom,
            ActiveTheme = CoreKin.UI.Tokens.ThemePreset.PremiumGlass,
            ActiveProfile = WorkspaceProfile.Personal,
            CorinIntegrationEnabled = false,
            FullscreenAutoHide = true,
            HasImportedWindowsTaskbar = imported.Count > 0,
            PinnedApps = pins,
            DrawerPinnedApps = pins.Select(p => new PinnedAppEntry
            {
                DisplayName = p.DisplayName,
                ExecutablePath = p.ExecutablePath,
                ShortcutPath = p.ShortcutPath,
                Arguments = p.Arguments
            }).ToList(),
            EnabledWidgets = KinBarConfig.CreateDefaultEnabledWidgets(),
            ProfileLayouts = []
        };
    }

    public static List<PinnedAppEntry> CreateFallbackPinnedApps()
    {
        var pinned = new List<PinnedAppEntry>();
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        TryAdd(pinned, "File Explorer", Path.Combine(windowsDir, "explorer.exe"));
        TryAdd(pinned, "Windows Terminal", Path.Combine(localAppData, "Microsoft", "WindowsApps", "wt.exe"));
        TryAdd(pinned, "Notepad", Path.Combine(systemDir, "notepad.exe"));
        TryAdd(pinned, "Settings", Path.Combine(systemDir, "control.exe"));

        return pinned;
    }

    private static void TryAdd(List<PinnedAppEntry> list, string name, string exePath)
    {
        if (File.Exists(exePath))
        {
            list.Add(new PinnedAppEntry
            {
                DisplayName = name,
                ExecutablePath = exePath
            });
        }
    }

    public static (double X, double Y) ClampToAvailableMonitors(
        double x,
        double y,
        double width,
        double height,
        IReadOnlyList<MonitorBounds> monitors)
    {
        if (monitors.Count == 0)
        {
            return (Math.Max(0, x), Math.Max(0, y));
        }

        double centerX = x + width * 0.5;
        double centerY = y + height * 0.5;

        MonitorBounds target = monitors.FirstOrDefault(m =>
            centerX >= m.MonitorRect.Left && centerX < m.MonitorRect.Right &&
            centerY >= m.MonitorRect.Top && centerY < m.MonitorRect.Bottom);

        if (target.MonitorRect.Width <= 0 || target.MonitorRect.Height <= 0)
        {
            target = monitors.FirstOrDefault(m => m.IsPrimary);
            if (target.MonitorRect.Width <= 0 || target.MonitorRect.Height <= 0)
            {
                target = monitors[0];
            }
        }

        double minX = target.WorkRect.Left;
        double minY = target.WorkRect.Top;
        double maxX = Math.Max(minX, target.WorkRect.Right - width);
        double maxY = Math.Max(minY, target.WorkRect.Bottom - height);

        return (Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY));
    }
}
