using System.IO;
using System.Windows;
using CoreKin.UI.Tokens;
using KinBridge;
using KinDeck.App.Models;
using KinDeck.App.Services;
using KinDeck.App.Windows;
using WinForms = System.Windows.Forms;

namespace KinDeck.App.Coordination;

public sealed class FenceCoordinator : IDisposable
{
    private readonly KinDeckPersistenceService _persistence;
    private readonly ThemeManager _themeManager;
    private readonly KinBridgeNode _bridge;
    private readonly List<FenceWindow> _windows = [];
    private KinDeckConfig _config = new();
    private bool _disposed;

    public KinDeckConfig Config => _config;

    public FenceCoordinator(KinDeckPersistenceService persistence, ThemeManager themeManager, KinBridgeNode bridge)
    {
        _persistence = persistence;
        _themeManager = themeManager;
        _bridge = bridge;
        _bridge.MessageReceived += OnBridgeMessageReceived;
    }

    public void Initialize()
    {
        _config = _persistence.Load();
        ApplySharedThemeOrDefault();

        foreach (var fence in _config.Fences)
        {
            var win = CreateFenceWindow(fence);
            if (_config.FencesVisible) win.Show();
        }

        _bridge.Start();
        _ = PublishStateAsync();
    }

    public void SyncThemeFromBridge() => ApplySharedThemeOrDefault();

    public void CreateNewFence(string? portalFolderPath = null)
    {
        double offset = (_config.Fences.Count % 6) * 28;
        var fence = new FenceConfig
        {
            Title = string.IsNullOrWhiteSpace(portalFolderPath) ? $"Fence {_config.Fences.Count + 1}" : Path.GetFileName(portalFolderPath),
            Left = 72 + offset,
            Top = 72 + offset,
            Width = 316,
            Height = 236,
            AccentHex = string.IsNullOrWhiteSpace(portalFolderPath) ? "#A88BFF" : "#80E6FF",
            PortalFolderPath = portalFolderPath
        };
        _config.Fences.Add(fence);
        _config.FencesVisible = true;
        var win = CreateFenceWindow(fence);
        win.Show();
        Save();
        _ = PublishStateAsync();
    }

    public void CreateNewPortalFence()
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Choose a folder to open as a live desktop portal fence"
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
        {
            CreateNewFence(dlg.SelectedPath);
        }
    }

    public void ToggleVisibility() => SetVisibility(!_config.FencesVisible);

    public void SetVisibility(bool visible)
    {
        _config.FencesVisible = visible;
        foreach (var win in _windows)
        {
            if (visible) win.Show();
            else win.Hide();
        }
        Save();
        _ = PublishStateAsync();
    }

    public void ToggleLockAll()
    {
        bool targetLock = _config.Fences.Any(f => !f.IsLocked);
        foreach (var fence in _config.Fences)
            fence.IsLocked = targetLock;
        foreach (var win in _windows)
            win.ApplyRollUpState();
        Save();
        _ = PublishStateAsync();
    }

    private FenceWindow CreateFenceWindow(FenceConfig fence)
    {
        var win = new FenceWindow(
            fence,
            () => _config.SnapToGrid,
            () => _config.GridSize,
            Save,
            () => CreateNewFence(),
            DeleteFence);
        _windows.Add(win);
        return win;
    }

    private void DeleteFence(FenceWindow win)
    {
        _windows.Remove(win);
        _config.Fences.Remove(win.Config);
        win.ForceClose();
        Save();
        _ = PublishStateAsync();
    }

    private void ApplySharedThemeOrDefault()
    {
        var shared = _bridge.LoadSharedTheme();
        if (shared is not null)
        {
            ApplySharedTheme(shared);
            return;
        }

        _themeManager.GlassOpacity = 14;
        _themeManager.GlassAccent = "#A88BFF";
        _themeManager.ApplyTheme(ThemePreset.PremiumGlass, Application.Current.Resources);
        UpdateWindowTints(0x0A101B2Bu);
    }

    private void ApplySharedTheme(KinSharedThemeState state)
    {
        if (!Enum.TryParse<ThemePreset>(state.ActiveTheme, ignoreCase: true, out var preset))
            preset = ThemePreset.PremiumGlass;

        _themeManager.GlassOpacity = Math.Clamp(state.GlassOpacity, 4, 95);
        _themeManager.GlassAccent = string.IsNullOrWhiteSpace(state.GlassAccent) ? "#A88BFF" : state.GlassAccent;
        _themeManager.WallpaperEdges = state.WallpaperEdges;
        _themeManager.ReactiveLight = state.ReactiveLight;
        _themeManager.CircadianGlass = state.CircadianGlass;
        _themeManager.ApplyTheme(preset, Application.Current.Resources);

        uint tint = state.GlassOpacity <= 12 ? 0x06101B2Bu : 0x10101B2Bu;
        UpdateWindowTints(tint);
    }

    private void UpdateWindowTints(uint tint)
    {
        foreach (var win in _windows)
            win.UpdateGlassTint(tint);
    }

    private void OnBridgeMessageReceived(object? sender, KinBridgeMessage message)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            switch (message.Topic)
            {
                case KinBridgeTopics.ThemeSync:
                    var theme = KinBridgeNode.DeserializePayload<KinSharedThemeState>(message);
                    if (theme is not null) ApplySharedTheme(theme);
                    break;
                case KinBridgeTopics.FencesToggle:
                    ToggleVisibility();
                    break;
                case KinBridgeTopics.FencesShow:
                    SetVisibility(true);
                    break;
                case KinBridgeTopics.FencesHide:
                    SetVisibility(false);
                    break;
                case KinBridgeTopics.FencesCreate:
                    CreateNewFence();
                    break;
                case KinBridgeTopics.Ping:
                    _ = PublishStateAsync();
                    break;
            }
        });
    }

    private Task PublishStateAsync()
    {
        bool allLocked = _config.Fences.Count > 0 && _config.Fences.All(f => f.IsLocked);
        return _bridge.BroadcastAsync(KinBridgeTopics.FencesState, new KinFencesStatePayload(_config.Fences.Count, _config.FencesVisible, allLocked));
    }

    private void Save() => _persistence.Save(_config);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bridge.MessageReceived -= OnBridgeMessageReceived;
        foreach (var win in _windows.ToList())
            win.ForceClose();
        _windows.Clear();
    }
}
