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
    private FenceMarqueeWindow? _marquee;
    private KinDeckConfig _config = new();
    private uint _currentTint = 0x0A101B2Bu;
    private bool _isPeeking;
    private bool _wasHiddenBeforePeek;
    private bool _gamingModeForced;
    private KinPowerModeState? _powerMode;
    private readonly List<IntPtr> _occlusionHooks = [];
    private WinEventDelegate? _occlusionCallback;
    private bool _disposed;

    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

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
        _gestures.DesktopCreateDragMoved += rect => Application.Current?.Dispatcher.InvokeAsync(() => OnCreateDragMoved(rect));
        _gestures.DesktopCreateDragCompleted += rect => Application.Current?.Dispatcher.InvokeAsync(() => OnCreateDragCompleted(rect));
        _gestures.DesktopCreateDragCancelled += () => Application.Current?.Dispatcher.InvokeAsync(() => _marquee?.HideMarquee());
    }

    public void Initialize()
    {
        _config = _persistence.Load();
        _powerMode = _bridge.LoadPowerMode();
        _gamingModeForced = _powerMode?.GamingModeForced == true;
        ApplySharedThemeOrDefault();

        foreach (var fence in _config.Fences)
        {
            var win = CreateFenceWindow(fence);
            if (_config.FencesVisible) win.Show();
        }

        _gestures.QuickHideEnabled = _config.DoubleClickDesktopToToggle;
        _gestures.Start();
        if (!_gamingModeForced) _rulesService.ReloadWatchers();
        StartOcclusionHooks();
        EvaluateOcclusion();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _bridge.Start();
        _ = PublishStateAsync();
    }

    private void StartOcclusionHooks()
    {
        if (_occlusionHooks.Count > 0) return;
        _occlusionCallback = (_, _, _, idObject, _, _, _) =>
        {
            if (_disposed || idObject != 0) return;
            Application.Current?.Dispatcher.InvokeAsync(EvaluateOcclusion, System.Windows.Threading.DispatcherPriority.Background);
        };
        uint flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
        IntPtr h1 = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _occlusionCallback, 0, 0, flags);
        IntPtr h2 = SetWinEventHook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _occlusionCallback, 0, 0, flags);
        if (h1 != IntPtr.Zero) _occlusionHooks.Add(h1);
        if (h2 != IntPtr.Zero) _occlusionHooks.Add(h2);
    }

    private void EvaluateOcclusion()
    {
        if (_disposed) return;
        foreach (var win in _windows)
        {
            bool occluded = !_config.FencesVisible || _gamingModeForced ||
                            (!_isPeeking && DesktopLayerHelper.IsWindowOccludedByForeground(win.Hwnd));
            win.SetOccluded(occluded);
        }
    }

    private void ApplyPowerMode(KinPowerModeState? state)
    {
        _powerMode = state;
        bool gaming = state?.GamingModeForced == true;
        if (gaming != _gamingModeForced)
        {
            _gamingModeForced = gaming;
            _gestures.SetPaused(_gamingModeForced);
            if (_gamingModeForced) _rulesService.Pause();
            else _rulesService.ReloadWatchers();
        }
        EvaluateOcclusion();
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

    private FenceMarqueeWindow EnsureMarquee() => _marquee ??= new FenceMarqueeWindow();

    private Rect ToDipsRect(Int32Rect physicalRect)
    {
        IntPtr refHwnd = _windows.FirstOrDefault()?.Hwnd ?? _marquee?.Hwnd ?? IntPtr.Zero;
        return DesktopLayerHelper.TransformRectFromDevice(refHwnd, physicalRect);
    }

    private void OnCreateDragMoved(Int32Rect physicalRect)
    {
        if (_disposed) return;
        var dips = ToDipsRect(physicalRect);
        EnsureMarquee().UpdateBounds(dips);
    }

    private void OnCreateDragCompleted(Int32Rect physicalRect)
    {
        if (_disposed) return;
        var dips = ToDipsRect(physicalRect);
        var marquee = EnsureMarquee();
        marquee.UpdateBounds(dips);

        var menu = new System.Windows.Controls.ContextMenu
        {
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            HasDropShadow = true
        };

        var createFence = new System.Windows.Controls.MenuItem { Header = "Create Fence Here" };
        createFence.Click += (_, _) =>
        {
            marquee.HideMarquee();
            CreateNewFence(portalFolderPath: null, customBounds: dips);
        };
        menu.Items.Add(createFence);

        var createPortal = new System.Windows.Controls.MenuItem { Header = "Create Folder Portal Here…" };
        createPortal.Click += (_, _) =>
        {
            marquee.HideMarquee();
            using var dlg = new WinForms.FolderBrowserDialog
            {
                Description = "Choose a folder to open as a live desktop portal fence"
            };
            if (dlg.ShowDialog() == WinForms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
                CreateNewFence(dlg.SelectedPath, customBounds: dips);
        };
        menu.Items.Add(createPortal);

        menu.Items.Add(new System.Windows.Controls.Separator());
        var cancel = new System.Windows.Controls.MenuItem { Header = "Cancel" };
        cancel.Click += (_, _) => marquee.HideMarquee();
        menu.Items.Add(cancel);

        menu.Closed += (_, _) => marquee.HideMarquee();
        marquee.Topmost = true;
        menu.IsOpen = true;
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

    public void CreateNewFence(string? portalFolderPath = null, Rect? customBounds = null)
    {
        double offset = (_config.Fences.Count % 6) * 28;
        double width = customBounds.HasValue ? Math.Max(200, customBounds.Value.Width) : 316;
        double height = customBounds.HasValue ? Math.Max(120, customBounds.Value.Height) : 236;
        double left = customBounds.HasValue ? customBounds.Value.Left : 72 + offset;
        double top = customBounds.HasValue ? customBounds.Value.Top : 72 + offset;
        var (clampedLeft, clampedTop) = DesktopLayerHelper.ClampToVisibleDesktop(left, top, width, height);

        var fence = new FenceConfig
        {
            Title = string.IsNullOrWhiteSpace(portalFolderPath) ? $"Fence {_config.Fences.Count + 1}" : Path.GetFileName(portalFolderPath),
            Left = clampedLeft,
            Top = clampedTop,
            Width = width,
            Height = height,
            IsRolledUp = true,
            AccentHex = string.IsNullOrWhiteSpace(portalFolderPath) ? FenceConfig.DefaultAccent : FenceConfig.PortalAccent,
            PortalFolderPath = portalFolderPath
        };
        _config.Fences.Add(fence);
        _config.FencesVisible = true;
        var win = CreateFenceWindow(fence);
        win.Show();
        win.ExpandTemporarily();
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
        win.SiblingSnapHighlightChanged += (siblingHwnd, edges) =>
        {
            var sib = _windows.FirstOrDefault(w => w.Hwnd == siblingHwnd);
            sib?.SetMirrorSnapGlow(edges);
        };
        win.SetAppearance(_fenceRadius, _cardTabs, _themeManager.CurrentPreset == ThemePreset.ClearGlass);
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
            AccentHex = string.IsNullOrWhiteSpace(tab.PortalFolderPath) ? source.Config.AccentHex : FenceConfig.PortalAccent,
            ShowLabels = source.Config.ShowLabels,
            CompactIcons = source.Config.CompactIcons,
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

        _themeManager.GlassOpacity = 38;
        _themeManager.GlassAccent = FenceConfig.DefaultAccent;
        _themeManager.ApplyTheme(ThemePreset.PremiumGlass, Application.Current.Resources);
        _currentTint = 0x0A101B2Bu;
        UpdateWindowTints(_currentTint);
    }

    private void ApplySharedTheme(KinSharedThemeState state)
    {
        if (!Enum.TryParse<ThemePreset>(state.ActiveTheme, ignoreCase: true, out var preset))
            preset = ThemePreset.PremiumGlass;

        _fenceRadius = Math.Clamp(state.FenceRadius ?? 8, 0, 30);
        _cardTabs = state.CardTabs;
        _themeManager.StudioRadius = state.CornerRadius is int r ? Math.Clamp(r, 0, 30) : null;
        _themeManager.GlassOpacity = Math.Clamp(state.GlassOpacity, 4, 95);
        _themeManager.GlassAccent = string.IsNullOrWhiteSpace(state.GlassAccent) ? FenceConfig.DefaultAccent : state.GlassAccent;
        _themeManager.WallpaperEdges = state.WallpaperEdges;
        _themeManager.ReactiveLight = state.ReactiveLight;
        _themeManager.CircadianGlass = state.CircadianGlass;
        _themeManager.ColorMatchMode = NormalizeColorMatchMode(state.ColorMatchMode);
        _themeManager.ApplyTheme(preset, Application.Current.Resources);

        _currentTint = _themeManager.CurrentTokens.TextPrimaryColor.R < 100
            ? 0x28E6F2FFu
            : (state.GlassOpacity <= 12 ? 0x06101B2Bu : 0x10101B2Bu);
        UpdateWindowTints(_currentTint);
    }

    private static string NormalizeColorMatchMode(string? mode) =>
        mode?.ToLowerInvariant() switch
        {
            "windows" => "windows",
            "wallpaper" => "wallpaper",
            _ => "custom"
        };

    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.Desktop or
            Microsoft.Win32.UserPreferenceCategory.Color or
            Microsoft.Win32.UserPreferenceCategory.General)
        {
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                bool isMatch = string.Equals(_themeManager.ColorMatchMode, "windows", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(_themeManager.ColorMatchMode, "wallpaper", StringComparison.OrdinalIgnoreCase);
                if (!isMatch && _themeManager.CurrentPreset != ThemePreset.AdaptiveGlass && !_themeManager.WallpaperEdges)
                    return;
                _themeManager.RefreshAdaptiveTheme(invalidateWallpaperCache: true);
                _currentTint = _themeManager.CurrentTokens.TextPrimaryColor.R < 100
                    ? 0x28E6F2FFu
                    : (_themeManager.GlassOpacity <= 12 ? 0x06101B2Bu : 0x10101B2Bu);
                UpdateWindowTints(_currentTint);
            });
        }
    }

    private int _fenceRadius = 8;
    private bool _cardTabs;

    private void UpdateWindowTints(uint tint)
    {
        foreach (var win in _windows)
        {
            win.SetAppearance(_fenceRadius, _cardTabs, _themeManager.CurrentPreset == ThemePreset.ClearGlass);
            win.UpdateGlassTint(tint);
        }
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
                case KinBridgeTopics.PowerModeSync:
                    ApplyPowerMode(KinBridgeNode.DeserializePayload<KinPowerModeState>(message) ?? _bridge.LoadPowerMode());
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
                case KinBridgeTopics.FencesAddItem:
                    HandleAddItemMessage(KinBridgeNode.DeserializePayload<KinFenceAddItemPayload>(message));
                    break;
                case KinBridgeTopics.Ping:
                    _ = PublishStateAsync();
                    break;
            }
        });
    }

    private void HandleAddItemMessage(KinFenceAddItemPayload? payload)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.TargetPath)) return;

        string label = string.IsNullOrWhiteSpace(payload.Label)
            ? Path.GetFileNameWithoutExtension(payload.TargetPath)
            : payload.Label.Trim();
        if (string.IsNullOrWhiteSpace(label)) label = Path.GetFileName(payload.TargetPath);

        if (string.IsNullOrWhiteSpace(payload.TargetFenceId))
        {
            double offset = (_config.Fences.Count % 6) * 28;
            var (left, top) = DesktopLayerHelper.ClampToVisibleDesktop(72 + offset, 72 + offset, 316, 236);
            var fence = new FenceConfig
            {
                Title = string.IsNullOrWhiteSpace(payload.NewFenceTitle) ? label : payload.NewFenceTitle.Trim(),
                Left = left,
                Top = top,
                Width = 316,
                Height = 236,
                IsRolledUp = true,
                AccentHex = FenceConfig.DefaultAccent,
                Items =
                [
                    new FenceItemEntry
                    {
                        Label = label,
                        TargetPath = payload.TargetPath,
                        Arguments = string.IsNullOrWhiteSpace(payload.Arguments) ? null : payload.Arguments
                    }
                ]
            };
            _config.Fences.Add(fence);
            _config.FencesVisible = true;
            var win = CreateFenceWindow(fence);
            win.Show();
            win.ExpandTemporarily();
            foreach (var existing in _windows)
                if (!existing.IsVisible) existing.Show();
            _rulesWindow?.RefreshAll();
            Save();
            _ = PublishStateAsync();
            return;
        }

        var target = _windows.FirstOrDefault(w =>
            string.Equals(w.Config.Id, payload.TargetFenceId, StringComparison.OrdinalIgnoreCase));
        if (target is null) return;

        target.AddShortcutItem(label, payload.TargetPath, payload.Arguments);
        if (!_config.FencesVisible) SetVisibility(true);
        Save();
        _ = PublishStateAsync();
    }

    private Task PublishStateAsync()
    {
        bool allLocked = _config.Fences.Count > 0 && _config.Fences.All(f => f.IsLocked);
        return _bridge.BroadcastAsync(KinBridgeTopics.FencesState, new KinFencesStatePayload(_config.Fences.Count, _config.FencesVisible, allLocked));
    }

    public IReadOnlyList<FenceSnapshotInfo> GetLayoutSnapshots() => _persistence.ListSnapshots();

    public static IReadOnlyList<string> DiffRemovedManagedPaths(KinDeckConfig before, KinDeckConfig after)
    {
        static HashSet<string> CollectAllPaths(KinDeckConfig cfg)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in cfg.Fences)
            {
                foreach (var i in f.Items)
                    if (!string.IsNullOrWhiteSpace(i.TargetPath)) set.Add(i.TargetPath);
                foreach (var t in f.Tabs)
                    foreach (var i in t.Items)
                        if (!string.IsNullOrWhiteSpace(i.TargetPath)) set.Add(i.TargetPath);
            }
            return set;
        }

        var oldPaths = CollectAllPaths(before);
        var newPaths = CollectAllPaths(after);
        return oldPaths.Where(p => !newPaths.Contains(p)).ToList();
    }

    public int RecoverOrphanedManagedFiles()
    {
        if (_disposed) return 0;
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CoreKin", "KinDeck", "Fences");
        if (!Directory.Exists(root)) return 0;

        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fence in _config.Fences)
        {
            foreach (var item in fence.Items)
                if (!string.IsNullOrWhiteSpace(item.TargetPath))
                    referenced.Add(NormalizePathSafe(item.TargetPath));
            foreach (var tab in fence.Tabs)
                foreach (var item in tab.Items)
                    if (!string.IsNullOrWhiteSpace(item.TargetPath))
                        referenced.Add(NormalizePathSafe(item.TargetPath));
        }

        int recovered = 0;
        foreach (string fenceDir in Directory.EnumerateDirectories(root))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(fenceDir).ToList())
            {
                if (referenced.Contains(NormalizePathSafe(entry))) continue;
                if (FenceWindow.RestoreManagedItemToDesktop(entry))
                    recovered++;
            }
            try
            {
                if (!Directory.EnumerateFileSystemEntries(fenceDir).Any())
                    Directory.Delete(fenceDir, recursive: false);
            }
            catch { }
        }
        return recovered;
    }

    private static string NormalizePathSafe(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return path; }
    }

    public bool RestoreLayoutSnapshot(int snapshotIndex = 1)
    {
        if (_disposed) return false;
        var previous = _config;
        var restored = _persistence.RestoreSnapshot(snapshotIndex);
        if (restored is null) return false;

        // Restore any managed Desktop files or hidden system CLSIDs that disappear in the reverted snapshot.
        foreach (string removedPath in DiffRemovedManagedPaths(previous, restored))
        {
            FenceWindow.RestoreManagedItemToDesktop(removedPath);
        }

        if (_isPeeking) EndPeek();
        foreach (var win in _windows.ToList())
            win.ForceClose();
        _windows.Clear();

        _config = restored;
        foreach (var fence in _config.Fences)
        {
            var win = CreateFenceWindow(fence);
            if (_config.FencesVisible) win.Show();
        }

        _gestures.QuickHideEnabled = _config.DoubleClickDesktopToToggle;
        _rulesService.ReloadWatchers();
        _rulesWindow?.RefreshAll();
        _ = PublishStateAsync();
        return true;
    }

    private void Save() => _persistence.Save(_config);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _bridge.MessageReceived -= OnBridgeMessageReceived;
        _rulesWindow?.Close();
        _rulesWindow = null;
        _marquee?.Close();
        _marquee = null;
        _rulesService.Dispose();
        foreach (var h in _occlusionHooks)
            try { UnhookWinEvent(h); } catch { }
        _occlusionHooks.Clear();
        _gestures.Dispose();
        foreach (var win in _windows.ToList())
            win.ForceClose();
        _windows.Clear();
    }
}
