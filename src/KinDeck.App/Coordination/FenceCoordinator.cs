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
    private readonly DesktopGestureService _gestures = new();
    private readonly AutoSortRulesService _rulesService;
    private RulesWindow? _rulesWindow;
    private KinDeckConfig _config = new();
    private uint _currentTint = 0x0A101B2Bu;
    private bool _isPeeking;
    private bool _wasHiddenBeforePeek;
    private bool _disposed;

    public KinDeckConfig Config => _config;

    public FenceCoordinator(KinDeckPersistenceService persistence, ThemeManager themeManager, KinBridgeNode bridge)
    {
        _persistence = persistence;
        _themeManager = themeManager;
        _bridge = bridge;
        _bridge.MessageReceived += OnBridgeMessageReceived;

        _rulesService = new AutoSortRulesService(
            () => _config,
            RouteFileFromRule,
            Save);
        _gestures.PeekRequested += () => Application.Current?.Dispatcher.InvokeAsync(TogglePeek);
        _gestures.DesktopDoubleClicked += () => Application.Current?.Dispatcher.InvokeAsync(OnDesktopDoubleClicked);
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

        _gestures.QuickHideEnabled = _config.DoubleClickDesktopToToggle;
        _gestures.Start();
        _rulesService.ReloadWatchers();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _bridge.Start();
        _ = PublishStateAsync();
    }

    public void TogglePeek()
    {
        if (_disposed || _windows.Count == 0) return;

        if (_isPeeking)
        {
            EndPeek();
            return;
        }

        _isPeeking = true;
        _wasHiddenBeforePeek = !_config.FencesVisible;

        foreach (var win in _windows)
        {
            if (_wasHiddenBeforePeek) win.Show();
            win.SetPeekMode(true);
        }

        _windows[0].Activate();
    }

    public void EndPeek()
    {
        if (!_isPeeking) return;
        _isPeeking = false;

        foreach (var win in _windows)
        {
            win.SetPeekMode(false);
            if (_wasHiddenBeforePeek) win.Hide();
        }
        _wasHiddenBeforePeek = false;
    }

    private void OnDesktopDoubleClicked()
    {
        if (_disposed) return;
        if (_isPeeking) EndPeek();
        else ToggleVisibility();
    }

    public void ToggleDoubleClickDesktop()
    {
        _config.DoubleClickDesktopToToggle = !_config.DoubleClickDesktopToToggle;
        _gestures.QuickHideEnabled = _config.DoubleClickDesktopToToggle;
        Save();
    }

    public void OpenRulesWindow()
    {
        if (_rulesWindow is not null)
        {
            _rulesWindow.RefreshAll();
            _rulesWindow.Activate();
            return;
        }

        _rulesWindow = new RulesWindow(
            _config,
            _rulesService,
            Save,
            () => CreateNewFenceAndReturn());
        _rulesWindow.Closed += (_, _) => _rulesWindow = null;
        _rulesWindow.Show();
    }

    private FenceConfig CreateNewFenceAndReturn()
    {
        CreateNewFence();
        return _config.Fences[^1];
    }

    private bool RouteFileFromRule(string targetFenceId, string? targetTabTitle, string filePath, bool moveIntoPortal)
    {
        var win = _windows.FirstOrDefault(w => string.Equals(w.Config.Id, targetFenceId, StringComparison.OrdinalIgnoreCase));
        if (win is null) return false;
        return win.RouteFile(filePath, targetTabTitle, moveIntoPortal);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            foreach (var win in _windows)
                win.EnsureOnScreenAndRepin();
        });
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
        _rulesWindow?.RefreshAll();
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
            if (visible)
            {
                win.Show();
                win.EnsureOnScreenAndRepin();
            }
            else
            {
                win.Hide();
            }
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
            CreateNewPortalFence,
            () => _config.SingleClickToOpen,
            ToggleSingleClickToOpen,
            () => _config.HoverExpandRolledUp,
            ToggleHoverExpandRolledUp,
            GetSiblingHwnds,
            DeleteFence,
            OpenRulesWindow,
            exclude => _windows.Where(w => !ReferenceEquals(w, exclude)).ToList(),
            MergeFenceInto,
            DetachTabToNewFence,
            EndPeek,
            EndPeek);
        win.UpdateGlassTint(_currentTint);
        _windows.Add(win);
        return win;
    }

    private void MergeFenceInto(FenceWindow source, FenceWindow target)
    {
        if (ReferenceEquals(source, target)) return;
        target.AbsorbFenceAsTabs(source.Config);
        DeleteFence(source);
    }

    private void DetachTabToNewFence(FenceWindow source, FenceTabConfig tab)
    {
        var fence = new FenceConfig
        {
            Title = tab.Title,
            Left = source.Left + 32,
            Top = source.Top + 32,
            Width = Math.Max(220, source.Width),
            Height = Math.Max(160, source.Height),
            AccentHex = string.IsNullOrWhiteSpace(tab.PortalFolderPath) ? source.Config.AccentHex : "#80E6FF",
            PortalFolderPath = tab.PortalFolderPath,
            Items = tab.Items.ToList()
        };
        _config.Fences.Add(fence);
        var win = CreateFenceWindow(fence);
        if (_config.FencesVisible) win.Show();
        _rulesWindow?.RefreshAll();
        Save();
        _ = PublishStateAsync();
    }

    private IEnumerable<IntPtr> GetSiblingHwnds(FenceWindow exclude) =>
        _windows
            .Where(w => !ReferenceEquals(w, exclude) && w.IsVisible && w.Hwnd != IntPtr.Zero)
            .Select(w => w.Hwnd);

    private void ToggleSingleClickToOpen()
    {
        _config.SingleClickToOpen = !_config.SingleClickToOpen;
        Save();
    }

    private void ToggleHoverExpandRolledUp()
    {
        _config.HoverExpandRolledUp = !_config.HoverExpandRolledUp;
        Save();
    }

    private void DeleteFence(FenceWindow win)
    {
        _windows.Remove(win);
        _config.Fences.Remove(win.Config);
        win.ForceClose();
        _rulesWindow?.RefreshAll();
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
        _currentTint = 0x0A101B2Bu;
        UpdateWindowTints(_currentTint);
    }

    private void ApplySharedTheme(KinSharedThemeState state)
    {
        if (!Enum.TryParse<ThemePreset>(state.ActiveTheme, ignoreCase: true, out var preset))
            preset = ThemePreset.PremiumGlass;

        _themeManager.StudioRadius = state.CornerRadius is int r ? Math.Clamp(r, 0, 30) : null;
        _themeManager.GlassOpacity = Math.Clamp(state.GlassOpacity, 4, 95);
        _themeManager.GlassAccent = string.IsNullOrWhiteSpace(state.GlassAccent) ? "#A88BFF" : state.GlassAccent;
        _themeManager.WallpaperEdges = state.WallpaperEdges;
        _themeManager.ReactiveLight = state.ReactiveLight;
        _themeManager.CircadianGlass = state.CircadianGlass;
        _themeManager.ApplyTheme(preset, Application.Current.Resources);

        _currentTint = preset == ThemePreset.SolarDaylight
            ? 0x28E6F2FFu
            : (state.GlassOpacity <= 12 ? 0x06101B2Bu : 0x10101B2Bu);
        UpdateWindowTints(_currentTint);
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
                case KinBridgeTopics.RequestExit when message.FromApp == "kinstudio":
                    Application.Current.Shutdown();
                    break;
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
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _bridge.MessageReceived -= OnBridgeMessageReceived;
        _rulesWindow?.Close();
        _rulesWindow = null;
        _rulesService.Dispose();
        _gestures.Dispose();
        foreach (var win in _windows.ToList())
            win.ForceClose();
        _windows.Clear();
    }
}
