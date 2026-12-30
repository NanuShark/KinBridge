using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KinBar.Core.Interop;
using KinBar.Core.Models;
using KinBar.Core.Services;

namespace KinBar.App.Windows;

public partial class AppDrawerWindow : Window
{
    private sealed record DrawerPinnedVm(PinnedAppEntry Entry, string DisplayName, BitmapSource? Icon);
    private sealed record FolderAppVm(AppDrawerFolder Folder, PinnedAppEntry Entry, string DisplayName, BitmapSource? Icon);
    private sealed record CustomFolderVm(
        AppDrawerFolder Folder,
        string Name,
        string CountText,
        string ChevronGlyph,
        Visibility ChildrenVisibility,
        Visibility EmptyHintVisibility,
        List<FolderAppVm> Apps);
    private sealed record FrequentAppVm(InstalledAppEntry App, string DisplayName, BitmapSource? Icon);
    private sealed record SmartActionVm(SmartSearchAction Action, Brush Background, Brush BorderBrush);
    private sealed record AppResultVm(
        string Label,
        BitmapSource? Icon,
        InstalledAppEntry? App,
        bool IsFolder,
        string? FolderKey,
        string FolderCountText,
        string ChevronGlyph,
        Visibility FolderMetaVisibility,
        Visibility AppIconVisibility,
        Visibility ContextMenuVisibility,
        FontWeight LabelWeight,
        Thickness RowMargin,
        Brush RowBackground,
        Brush RowBorder);

    private readonly KinBarConfig _config;
    private readonly StartMenuIndexService _startMenu;
    private readonly IconCacheService _iconCache;
    private readonly Action _saveConfig;
    private readonly Action<PinnedAppEntry> _pinToBar;
    private readonly Action _openKinBarSettings;
    private readonly KinBridge.KinBridgeNode? _kinBridge;
    private readonly Action<string>? _notifyStatus;

    private static readonly char[] Letters = ['#', .. Enumerable.Range('A', 26).Select(i => (char)i)];
    private readonly Dictionary<char, Button> _letterButtons = [];
    private List<SmartSearchAction> _currentSmartActions = [];
    private List<InstalledAppEntry> _currentAppResults = [];
    private List<AppDrawerGroup> _currentGroups = [];
    private readonly HashSet<string> _expandedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedCustomFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ContextMenu> _trackedMenus = [];
    private int _openContextMenus;
    private PinnedAppEntry? _pendingFolderApp;
    private bool _showingGroups;
    private int _selectedIndex = -1;
    private char? _selectedLetter;
    private bool _resettingSearch;
    private bool _loadingIndex;
    private IntPtr _hwnd;
    private uint _acrylicTint = 0x06101B2Bu;
    private bool _allowClose;

    public AppDrawerWindow(
        KinBarConfig config,
        StartMenuIndexService startMenu,
        IconCacheService iconCache,
        Action saveConfig,
        Action<PinnedAppEntry> pinToBar,
        Action openKinBarSettings,
        KinBridge.KinBridgeNode? kinBridge = null,
        Action<string>? notifyStatus = null)
    {
        InitializeComponent();
        _config = config;
        _startMenu = startMenu;
        _iconCache = iconCache;
        _saveConfig = saveConfig;
        _pinToBar = pinToBar;
        _openKinBarSettings = openKinBarSettings;
        _kinBridge = kinBridge;
        _notifyStatus = notifyStatus;
        InitAlphabetRail();
    }

    private void InitAlphabetRail()
    {
        AlphabetRail.Children.Clear();
        _letterButtons.Clear();
        foreach (char c in Letters)
        {
            char bucket = c;
            var btn = new Button
            {
                Content = c.ToString(),
                Width = 20,
                Height = 14.5,
                Padding = new Thickness(0),
                FontSize = 8.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = c == '#' ? "Symbols & numbers" : $"Show apps starting with {c}",
                Style = (Style)FindResource("KinIconButtonStyle")
            };
            btn.Click += (_, _) => OnLetterClicked(bucket);
            _letterButtons[bucket] = btn;
            AlphabetRail.Children.Add(btn);
        }
    }

    private static char BucketFor(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return '#';
        char first = char.ToUpperInvariant(name.TrimStart()[0]);
        return first is >= 'A' and <= 'Z' ? first : '#';
    }

    private void UpdateAlphabetRailState(IReadOnlyList<InstalledAppEntry> all)
    {
        var counts = new Dictionary<char, int>();
        foreach (var app in all)
        {
            char b = BucketFor(app.DisplayName);
            counts[b] = counts.GetValueOrDefault(b) + 1;
        }

        foreach (var (letter, btn) in _letterButtons)
        {
            bool hasApps = counts.GetValueOrDefault(letter) > 0;
            bool selected = _selectedLetter == letter;
            btn.IsEnabled = hasApps || selected;
            btn.Opacity = selected ? 1.0 : hasApps ? 0.85 : 0.24;
            if (selected)
            {
                btn.SetResourceReference(Button.BackgroundProperty, "Kin.SurfaceActiveBrush");
                btn.SetResourceReference(Control.ForegroundProperty, "Kin.AccentBrush");
            }
            else
            {
                btn.Background = Brushes.Transparent;
                btn.SetResourceReference(Control.ForegroundProperty, "Kin.TextSecondaryBrush");
            }
        }
    }

    private void OnLetterClicked(char letter)
    {
        if (!_startMenu.IsIndexed) return;
        _selectedLetter = _selectedLetter == letter ? null : letter;
        if (_selectedLetter is not null && !string.IsNullOrEmpty(SearchBox.Text))
        {
            _resettingSearch = true;
            SearchBox.Text = string.Empty;
            SearchPlaceholder.Visibility = Visibility.Visible;
            _resettingSearch = false;
        }
        _selectedIndex = -1;
        RefreshAppList();
        DrawerScroll.ScrollToTop();
    }

    private void OnClearLetterClick(object sender, RoutedEventArgs e)
    {
        _selectedLetter = null;
        _selectedIndex = -1;
        RefreshAppList();
        DrawerScroll.ScrollToTop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget is not null)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }
        bool acrylic = DwmGlassHelper.ApplyAcrylicCapsuleChrome(_hwnd, useRoundedCorners: true, acrylicTintAbgr: _acrylicTint);
        DrawerBorder.SetResourceReference(
            Border.BackgroundProperty,
            acrylic ? "Kin.SurfaceElevatedBrush" : "Kin.SurfaceFallbackBrush");
    }

    public void UpdateAcrylicTint(uint tint)
    {
        _acrylicTint = tint;
        if (_hwnd != IntPtr.Zero)
        {
            DwmGlassHelper.UpdateAcrylicTint(_hwnd, tint);
        }
    }

    public async void ShowNear(NativeMethods.RECT anchorRect, DockEdge edge)
    {
        PanelPerspective.Reset(this, DrawerBorder);
        _selectedLetter = null;
        _selectedIndex = -1;
        _pendingFolderApp = null;
        NewFolderRow.Visibility = Visibility.Collapsed;
        _resettingSearch = true;
        SearchBox.Text = string.Empty;
        SearchPlaceholder.Visibility = Visibility.Visible;
        _resettingSearch = false;
        RefreshPinned();

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double wPx = Width * dpi.DpiScaleX;
        double hPx = Height * dpi.DpiScaleY;

        double targetX = anchorRect.Left;
        double targetY = edge == DockEdge.Bottom
            ? anchorRect.Top - hPx - 8 * dpi.DpiScaleY
            : anchorRect.Bottom + 8 * dpi.DpiScaleY;

        MonitorBounds primary = DwmGlassHelper.ForAnchor(anchorRect);
        (double cx, double cy) = LayoutPersistenceService.ClampToAvailableMonitors(targetX, targetY, wPx, hPx, [primary]);

        bool indexed = _startMenu.IsIndexed;
        if (indexed)
        {
            IndexingHint.Visibility = Visibility.Collapsed;
            RefreshAppList();
        }
        else
        {
            PinnedSection.Visibility = Visibility.Visible;
            FrequentSection.Visibility = Visibility.Collapsed;
            SmartActionsSection.Visibility = Visibility.Collapsed;
            ClearLetterBtn.Visibility = Visibility.Collapsed;
            AppsHeaderText.Text = "ALL APPS";
            IndexingHint.Visibility = Visibility.Visible;
            SearchResultsList.ItemsSource = null;
        }

        Show();
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, (int)Math.Round(cx), (int)Math.Round(cy), 0, 0, NativeMethods.SWP_NOSIZE);
        }
        PanelPerspective.AnimateEntrance(DrawerBorder, edge, PanelMotion.Drawer);
        Activate();
        SearchBox.Focus();
        DrawerScroll.ScrollToTop();

        if (!indexed && !_loadingIndex)
        {
            _loadingIndex = true;
            try
            {
                await _startMenu.WarmUpAsync();
            }
            finally
            {
                _loadingIndex = false;
            }
            IndexingHint.Visibility = Visibility.Collapsed;
            if (IsVisible) RefreshAppList();
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    private void RefreshPinned()
    {
        CustomFoldersList.ItemsSource = _config.DrawerFolders.Select(folder =>
        {
            bool expanded = _expandedCustomFolders.Contains(folder.Name);
            var apps = folder.Apps.Select(app =>
                new FolderAppVm(folder, app, app.DisplayName, _iconCache.GetIcon(IntPtr.Zero, app.LaunchTarget))).ToList();
            return new CustomFolderVm(
                folder,
                folder.Name,
                folder.Apps.Count.ToString(),
                expanded ? "▾" : "▸",
                expanded ? Visibility.Visible : Visibility.Collapsed,
                expanded && folder.Apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed,
                apps);
        }).ToList();

        PinnedGrid.ItemsSource = _config.DrawerPinnedApps.Select(p =>
        {
            var icon = _iconCache.GetIcon(IntPtr.Zero, p.LaunchTarget);
            return new DrawerPinnedVm(p, p.DisplayName, icon);
        }).ToList();
    }

    private void RefreshFrequent(IReadOnlyList<InstalledAppEntry> all, bool show)
    {
        if (!show || _config.AppLaunchCounts.Count == 0)
        {
            FrequentSection.Visibility = Visibility.Collapsed;
            return;
        }

        var frequent = _config.AppLaunchCounts
            .OrderByDescending(kv => kv.Value)
            .Select(kv => all.FirstOrDefault(a =>
                string.Equals(a.ShortcutPath, kv.Key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.ExecutablePath, kv.Key, StringComparison.OrdinalIgnoreCase)))
            .Where(a => a is not null)
            .Cast<InstalledAppEntry>()
            .DistinctBy(a => a.ShortcutPath)
            .Take(4)
            .Select(a => new FrequentAppVm(a, a.DisplayName, a.Icon))
            .ToList();

        FrequentGrid.ItemsSource = frequent;
        FrequentSection.Visibility = frequent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshAppList()
    {
        var all = _startMenu.GetAllIndexed();
        UpdateAlphabetRailState(all);

        string query = SearchBox.Text ?? string.Empty;
        bool searching = !string.IsNullOrWhiteSpace(query);
        if (searching)
        {
            _selectedLetter = null;
            _showingGroups = false;
            PinnedSection.Visibility = Visibility.Collapsed;
            FrequentSection.Visibility = Visibility.Collapsed;
            ClearLetterBtn.Visibility = Visibility.Collapsed;

            _currentSmartActions = AppDrawerSmartSearch.Evaluate(query).ToList();
            _currentAppResults = query.TrimStart().StartsWith('>') ? [] : _startMenu.Search(query, 60).ToList();
            int total = _currentSmartActions.Count + _currentAppResults.Count;
            _selectedIndex = total > 0 ? Math.Clamp(_selectedIndex, 0, total - 1) : -1;
            if (_selectedIndex < 0 && total > 0) _selectedIndex = 0;

            SmartActionsSection.Visibility = _currentSmartActions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AppsHeaderText.Text = _currentAppResults.Count > 0 ? $"APPS ({_currentAppResults.Count})" : "NO MATCHING APPS";
            RenderSelectableResults();
            UpdateAlphabetRailState(all);
            return;
        }

        _currentSmartActions = [];
        SmartActionsSection.Visibility = Visibility.Collapsed;
        var allGroups = StartMenuIndexService.GroupApps(all);
        _showingGroups = true;

        if (_selectedLetter is char letter)
        {
            _currentGroups = allGroups.Where(g => BucketFor(g.Name) == letter).ToList();
            _currentAppResults = [];
            PinnedSection.Visibility = Visibility.Collapsed;
            FrequentSection.Visibility = Visibility.Collapsed;
            ClearLetterBtn.Visibility = Visibility.Visible;
            AppsHeaderText.Text = $"{(letter == '#' ? "0–9 / SYMBOLS" : letter.ToString())} · {_currentGroups.Count} {(_currentGroups.Count == 1 ? "ITEM" : "ITEMS")}";
            _selectedIndex = -1;
            RenderSelectableResults();
            return;
        }

        PinnedSection.Visibility = Visibility.Visible;
        ClearLetterBtn.Visibility = Visibility.Collapsed;
        RefreshFrequent(all, show: true);
        AppsHeaderText.Text = $"ALL APPS ({all.Count})";
        _currentGroups = allGroups.ToList();
        _currentAppResults = [];
        _selectedIndex = -1;
        RenderSelectableResults();
    }

    private void RenderSelectableResults()
    {
        Brush activeBg = TryFindResource("Kin.SurfaceActiveBrush") as Brush ?? Brushes.SlateGray;
        Brush activeBorder = TryFindResource("Kin.AccentBrush") as Brush ?? Brushes.LightSkyBlue;
        Brush wellBg = TryFindResource("Kin.WellFillBrush") as Brush ?? Brushes.Transparent;
        Brush subtleBorder = TryFindResource("Kin.SubtleBorderBrush") as Brush ?? Brushes.Transparent;

        SmartActionsList.ItemsSource = _currentSmartActions.Select((action, idx) =>
        {
            bool sel = idx == _selectedIndex;
            return new SmartActionVm(action, sel ? activeBg : wellBg, sel ? activeBorder : subtleBorder);
        }).ToList();

        if (_showingGroups)
        {
            var rows = new List<AppResultVm>(_currentGroups.Count + 16);
            foreach (var group in _currentGroups)
            {
                if (group.IsFolder)
                {
                    bool expanded = _expandedFolders.Contains(group.Name);
                    rows.Add(new AppResultVm(
                        Label: group.Name,
                        Icon: null,
                        App: null,
                        IsFolder: true,
                        FolderKey: group.Name,
                        FolderCountText: group.Apps.Count.ToString(),
                        ChevronGlyph: expanded ? "▾" : "▸",
                        FolderMetaVisibility: Visibility.Visible,
                        AppIconVisibility: Visibility.Collapsed,
                        ContextMenuVisibility: Visibility.Collapsed,
                        LabelWeight: FontWeights.SemiBold,
                        RowMargin: new Thickness(0, 1, 0, 1),
                        RowBackground: expanded ? wellBg : Brushes.Transparent,
                        RowBorder: expanded ? subtleBorder : Brushes.Transparent));

                    if (expanded)
                    {
                        foreach (var child in group.Apps)
                        {
                            rows.Add(new AppResultVm(
                                Label: child.DisplayName,
                                Icon: child.Icon,
                                App: child,
                                IsFolder: false,
                                FolderKey: null,
                                FolderCountText: string.Empty,
                                ChevronGlyph: string.Empty,
                                FolderMetaVisibility: Visibility.Collapsed,
                                AppIconVisibility: Visibility.Visible,
                                ContextMenuVisibility: Visibility.Visible,
                                LabelWeight: FontWeights.Normal,
                                RowMargin: new Thickness(20, 1, 0, 1),
                                RowBackground: Brushes.Transparent,
                                RowBorder: Brushes.Transparent));
                        }
                    }
                }
                else
                {
                    var app = group.Apps[0];
                    rows.Add(new AppResultVm(
                        Label: app.DisplayName,
                        Icon: app.Icon,
                        App: app,
                        IsFolder: false,
                        FolderKey: null,
                        FolderCountText: string.Empty,
                        ChevronGlyph: string.Empty,
                        FolderMetaVisibility: Visibility.Collapsed,
                        AppIconVisibility: Visibility.Visible,
                        ContextMenuVisibility: Visibility.Visible,
                        LabelWeight: FontWeights.Normal,
                        RowMargin: new Thickness(0, 1, 0, 1),
                        RowBackground: Brushes.Transparent,
                        RowBorder: Brushes.Transparent));
                }
            }
            SearchResultsList.ItemsSource = rows;
            return;
        }

        int offset = _currentSmartActions.Count;
        SearchResultsList.ItemsSource = _currentAppResults.Select((app, idx) =>
        {
            bool sel = (idx + offset) == _selectedIndex;
            return new AppResultVm(
                Label: app.DisplayName,
                Icon: app.Icon,
                App: app,
                IsFolder: false,
                FolderKey: null,
                FolderCountText: string.Empty,
                ChevronGlyph: string.Empty,
                FolderMetaVisibility: Visibility.Collapsed,
                AppIconVisibility: Visibility.Visible,
                ContextMenuVisibility: Visibility.Visible,
                LabelWeight: FontWeights.Normal,
                RowMargin: new Thickness(0, 1, 0, 1),
                RowBackground: sel ? activeBg : Brushes.Transparent,
                RowBorder: sel ? activeBorder : Brushes.Transparent);
        }).ToList();
    }

    private void RecordLaunch(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        _config.AppLaunchCounts[key] = _config.AppLaunchCounts.GetValueOrDefault(key) + 1;
        if (_config.AppLaunchCounts.Count > 40)
        {
            var keep = _config.AppLaunchCounts
                .OrderByDescending(kv => kv.Value)
                .Take(35)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            _config.AppLaunchCounts = keep;
        }
        _saveConfig();
    }

    private void ExecuteSmartAction(SmartSearchAction action)
    {
        Hide();
        switch (action.Kind)
        {
            case SmartActionKind.CopyResult:
                try { Clipboard.SetText(action.Payload); } catch { }
                break;
            case SmartActionKind.LaunchUri:
                TryShell(action.Payload);
                break;
            case SmartActionKind.RunCommand:
                TryShell(action.Payload);
                break;
        }
    }

    private void LaunchInstalled(InstalledAppEntry app, bool asAdmin = false)
    {
        RecordLaunch(app.ShortcutPath);
        Hide();
        if (asAdmin) LaunchAsAdmin(app.ShortcutPath);
        else WindowTrackerService.LaunchApp(app.ShortcutPath);
    }

    private static void LaunchAsAdmin(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Verb = "runas" });
        }
        catch { }
    }

    private static void RevealFileLocation(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (File.Exists(path))
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
            catch { }
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_resettingSearch) return;
        string q = SearchBox.Text ?? string.Empty;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        _selectedIndex = 0;
        if (_startMenu.IsIndexed)
        {
            RefreshAppList();
        }
        else if (!string.IsNullOrWhiteSpace(q))
        {
            _currentSmartActions = AppDrawerSmartSearch.Evaluate(q).ToList();
            SmartActionsSection.Visibility = _currentSmartActions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderSelectableResults();
        }
    }

    private void OnSmartActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SmartActionVm vm })
            ExecuteSmartAction(vm.Action);
    }

    private void OnFrequentAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FrequentAppVm vm })
            LaunchInstalled(vm.App);
    }

    private void OnPinnedAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DrawerPinnedVm vm })
        {
            RecordLaunch(vm.Entry.LaunchTarget);
            WindowTrackerService.LaunchApp(vm.Entry.LaunchTarget, vm.Entry.Arguments);
            Hide();
        }
    }

    private void OnInstalledAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AppResultVm vm }) return;
        if (vm.IsFolder && !string.IsNullOrEmpty(vm.FolderKey))
        {
            if (!_expandedFolders.Remove(vm.FolderKey))
                _expandedFolders.Add(vm.FolderKey);
            RenderSelectableResults();
            return;
        }
        if (vm.App is not null)
            LaunchInstalled(vm.App);
    }

    private void OnRunAdminPinnedClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: DrawerPinnedVm vm } })
        {
            Hide();
            LaunchAsAdmin(vm.Entry.LaunchTarget);
        }
    }

    private void OnRevealPinnedClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: DrawerPinnedVm vm } })
        {
            Hide();
            RevealFileLocation(!string.IsNullOrWhiteSpace(vm.Entry.ExecutablePath) ? vm.Entry.ExecutablePath : vm.Entry.ShortcutPath);
        }
    }

    private void OnRunAdminInstalledClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: InstalledAppEntry app } })
            LaunchInstalled(app, asAdmin: true);
    }

    private void OnRevealInstalledClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: InstalledAppEntry app } })
        {
            Hide();
            RevealFileLocation(!string.IsNullOrWhiteSpace(app.ExecutablePath) ? app.ExecutablePath : app.ShortcutPath);
        }
    }

    private void OnUnpinDrawerClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: DrawerPinnedVm vm } })
        {
            _config.DrawerPinnedApps.Remove(vm.Entry);
            _saveConfig();
            RefreshPinned();
        }
    }

    private void OnPinToBarFromPinnedClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: DrawerPinnedVm vm } })
            _pinToBar(vm.Entry);
    }

    private void OnPinToDrawerClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: InstalledAppEntry app } })
        {
            if (!_config.DrawerPinnedApps.Any(p => string.Equals(p.ShortcutPath, app.ShortcutPath, StringComparison.OrdinalIgnoreCase)))
            {
                _config.DrawerPinnedApps.Add(new PinnedAppEntry
                {
                    DisplayName = app.DisplayName,
                    ExecutablePath = app.ExecutablePath,
                    ShortcutPath = app.ShortcutPath
                });
                _saveConfig();
                RefreshPinned();
            }
        }
    }

    private void OnPinToBarFromSearchClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: InstalledAppEntry app } })
        {
            _pinToBar(new PinnedAppEntry
            {
                DisplayName = app.DisplayName,
                ExecutablePath = app.ExecutablePath,
                ShortcutPath = app.ShortcutPath
            });
        }
    }

    private void OnNewFolderBtnClick(object sender, RoutedEventArgs e)
    {
        _pendingFolderApp = null;
        ShowNewFolderInput();
    }

    private void ShowNewFolderInput()
    {
        if (!string.IsNullOrEmpty(SearchBox.Text) || _selectedLetter is not null)
        {
            _selectedLetter = null;
            _resettingSearch = true;
            SearchBox.Text = string.Empty;
            SearchPlaceholder.Visibility = Visibility.Visible;
            _resettingSearch = false;
            if (_startMenu.IsIndexed) RefreshAppList();
        }
        PinnedSection.Visibility = Visibility.Visible;
        NewFolderRow.Visibility = Visibility.Visible;
        NewFolderInput.Text = string.Empty;
        DrawerScroll.ScrollToTop();
        NewFolderInput.Focus();
    }

    private void OnCancelNewFolderClick(object sender, RoutedEventArgs e)
    {
        _pendingFolderApp = null;
        NewFolderRow.Visibility = Visibility.Collapsed;
    }

    private void OnCreateFolderClick(object sender, RoutedEventArgs e) => CommitNewFolder();

    private void OnNewFolderInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitNewFolder();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _pendingFolderApp = null;
            NewFolderRow.Visibility = Visibility.Collapsed;
        }
    }

    private void CommitNewFolder()
    {
        string name = (NewFolderInput.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            NewFolderInput.Focus();
            return;
        }

        var folder = _config.DrawerFolders.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        if (folder is null)
        {
            folder = new AppDrawerFolder { Name = name };
            _config.DrawerFolders.Add(folder);
        }

        if (_pendingFolderApp is not null)
        {
            AddEntryToFolder(folder, _pendingFolderApp);
            _pendingFolderApp = null;
        }

        _expandedCustomFolders.Add(folder.Name);
        NewFolderRow.Visibility = Visibility.Collapsed;
        NewFolderInput.Text = string.Empty;
        _saveConfig();
        RefreshPinned();
    }

    private static void AddEntryToFolder(AppDrawerFolder folder, PinnedAppEntry entry)
    {
        string key = entry.LaunchTarget;
        if (folder.Apps.Any(a => string.Equals(a.LaunchTarget, key, StringComparison.OrdinalIgnoreCase))) return;
        folder.Apps.Add(new PinnedAppEntry
        {
            DisplayName = entry.DisplayName,
            ExecutablePath = entry.ExecutablePath,
            ShortcutPath = entry.ShortcutPath,
            Arguments = entry.Arguments
        });
    }

    private void OnCustomFolderToggleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AppDrawerFolder folder }) return;
        if (!_expandedCustomFolders.Remove(folder.Name))
            _expandedCustomFolders.Add(folder.Name);
        RefreshPinned();
    }

    private void OnDeleteFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: AppDrawerFolder folder } })
        {
            _config.DrawerFolders.Remove(folder);
            _expandedCustomFolders.Remove(folder.Name);
            _saveConfig();
            RefreshPinned();
        }
    }

    private void OnFolderAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FolderAppVm vm })
        {
            RecordLaunch(vm.Entry.LaunchTarget);
            WindowTrackerService.LaunchApp(vm.Entry.LaunchTarget, vm.Entry.Arguments);
            Hide();
        }
    }

    private void OnRunAdminFolderAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: FolderAppVm vm } })
        {
            Hide();
            LaunchAsAdmin(vm.Entry.LaunchTarget);
        }
    }

    private void OnRevealFolderAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: FolderAppVm vm } })
        {
            Hide();
            RevealFileLocation(!string.IsNullOrWhiteSpace(vm.Entry.ExecutablePath) ? vm.Entry.ExecutablePath : vm.Entry.ShortcutPath);
        }
    }

    private void OnRemoveFromFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: FolderAppVm vm } })
        {
            vm.Folder.Apps.Remove(vm.Entry);
            _saveConfig();
            RefreshPinned();
        }
    }

    private void OnPinToBarFromFolderAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: FolderAppVm vm } })
            _pinToBar(vm.Entry);
    }

    private void TrackContextMenu(ContextMenu menu)
    {
        if (!_trackedMenus.Add(menu)) return;
        menu.Opened += (_, _) => _openContextMenus++;
        menu.Closed += (_, _) => _openContextMenus = Math.Max(0, _openContextMenus - 1);
    }

    private void OnFrequentContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: FrequentAppVm vm, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }
        menu.Tag = vm.App;
        TrackContextMenu(menu);
        var entry = new PinnedAppEntry
        {
            DisplayName = vm.App.DisplayName,
            ExecutablePath = vm.App.ExecutablePath,
            ShortcutPath = vm.App.ShortcutPath
        };
        PopulateAddToFolderMenu(menu, entry);
        PopulateSendToFenceMenu(menu, entry);
    }

    private void OnPinnedContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DrawerPinnedVm vm, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }
        menu.Tag = vm;
        TrackContextMenu(menu);
        PopulateAddToFolderMenu(menu, vm.Entry);
        PopulateSendToFenceMenu(menu, vm.Entry);
    }

    private void OnFolderAppContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: FolderAppVm vm, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }
        menu.Tag = vm;
        TrackContextMenu(menu);
        PopulateSendToFenceMenu(menu, vm.Entry);
    }

    private void OnSearchContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AppResultVm vm, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }
        if (vm.IsFolder || vm.App is null)
        {
            e.Handled = true;
            return;
        }
        menu.Tag = vm.App;
        TrackContextMenu(menu);
        var entry = new PinnedAppEntry
        {
            DisplayName = vm.App.DisplayName,
            ExecutablePath = vm.App.ExecutablePath,
            ShortcutPath = vm.App.ShortcutPath
        };
        PopulateAddToFolderMenu(menu, entry);
        PopulateSendToFenceMenu(menu, entry);
    }

    private static string KinDeckFencesConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CoreKin",
        "KinDeck",
        "fences.json");

    private static bool TryGetPropertyCI(System.Text.Json.JsonElement obj, string name, out System.Text.Json.JsonElement value)
    {
        if (obj.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static List<(string Id, string Title)> ReadKinDeckFences()
    {
        var result = new List<(string, string)>();
        try
        {
            string path = KinDeckFencesConfigPath;
            if (!File.Exists(path)) return result;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (!TryGetPropertyCI(doc.RootElement, "fences", out var fences) || fences.ValueKind != System.Text.Json.JsonValueKind.Array)
                return result;
            foreach (var f in fences.EnumerateArray())
            {
                string? id = TryGetPropertyCI(f, "id", out var idEl) ? idEl.GetString() : null;
                string? title = TryGetPropertyCI(f, "title", out var tEl) ? tEl.GetString() : null;
                string? portal = TryGetPropertyCI(f, "portalFolderPath", out var pEl) ? pEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;
                if (!string.IsNullOrWhiteSpace(portal)) continue; // skip live folder portals
                result.Add((id, title));
            }
        }
        catch { }
        return result;
    }

    private void PopulateSendToFenceMenu(ContextMenu menu, PinnedAppEntry entry)
    {
        var submenu = menu.Items.OfType<MenuItem>()
            .FirstOrDefault(m => string.Equals(m.Header?.ToString(), "Send to KinDeck Fence", StringComparison.Ordinal));
        if (submenu is null) return;
        submenu.Items.Clear();

        var newFence = new MenuItem { Header = "+ New Fence" };
        newFence.Click += (_, _) => _ = SendToKinDeckFenceAsync(null, entry);
        submenu.Items.Add(newFence);

        var fences = ReadKinDeckFences();
        if (fences.Count > 0)
        {
            submenu.Items.Add(new Separator());
            foreach (var (id, title) in fences)
            {
                string captureId = id;
                string captureTitle = title;
                var item = new MenuItem { Header = captureTitle.Replace("_", "__") };
                item.Click += (_, _) => _ = SendToKinDeckFenceAsync(captureId, entry, captureTitle);
                submenu.Items.Add(item);
            }
        }
    }

    private async Task SendToKinDeckFenceAsync(string? targetFenceId, PinnedAppEntry entry, string? targetFenceTitle = null)
    {
        string targetPath = !string.IsNullOrWhiteSpace(entry.ShortcutPath) && File.Exists(entry.ShortcutPath)
            ? entry.ShortcutPath
            : entry.LaunchTarget;
        if (string.IsNullOrWhiteSpace(targetPath)) return;

        Hide();
        var payload = new KinBridge.KinFenceAddItemPayload(
            TargetFenceId: targetFenceId,
            Label: entry.DisplayName,
            TargetPath: targetPath,
            Arguments: string.IsNullOrWhiteSpace(entry.Arguments) ? null : entry.Arguments,
            NewFenceTitle: targetFenceId is null ? entry.DisplayName : null);

        bool sent = false;
        KinBridge.KinBridgePeerInfo? kinDeckPeer = null;
        if (_kinBridge is not null)
        {
            kinDeckPeer = _kinBridge.DiscoverPeers()
                .FirstOrDefault(p => p.AppId.Equals(KinBridge.KinBridgeAppIds.KinDeck, StringComparison.OrdinalIgnoreCase));
            bool supportsLiveAdd = kinDeckPeer?.Capabilities.Contains("fences.add-item", StringComparer.OrdinalIgnoreCase) == true;
            if (supportsLiveAdd)
                sent = await _kinBridge.SendAsync(KinBridge.KinBridgeAppIds.KinDeck, KinBridge.KinBridgeTopics.FencesAddItem, payload);
        }

        if (!sent)
        {
            // Offline/older-peer fallback: append directly into KinDeck's fences.json.
            bool saved = await Task.Run(() => AppendShortcutToKinDeckJson(payload));
            if (saved)
            {
                if (kinDeckPeer is null)
                {
                    TryLaunchKinDeck();
                    _notifyStatus?.Invoke(targetFenceId is null
                        ? $"Sent {entry.DisplayName} to a new KinDeck fence"
                        : $"Sent {entry.DisplayName} to {targetFenceTitle ?? "KinDeck"}");
                }
                else
                {
                    _notifyStatus?.Invoke($"Saved {entry.DisplayName} — restart KinDeck to see it");
                }
            }
            else
            {
                _notifyStatus?.Invoke("Launch KinDeck first to send shortcuts");
            }
            return;
        }

        _notifyStatus?.Invoke(targetFenceId is null
            ? $"Created fence for {entry.DisplayName}"
            : $"Sent {entry.DisplayName} to {targetFenceTitle ?? "KinDeck"}");
    }

    private static bool AppendShortcutToKinDeckJson(KinBridge.KinFenceAddItemPayload payload)
    {
        try
        {
            string path = KinDeckFencesConfigPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var root = File.Exists(path)
                ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? new System.Text.Json.Nodes.JsonObject()
                : new System.Text.Json.Nodes.JsonObject();

            string fencesKey = root.ContainsKey("fences") ? "fences" : root.ContainsKey("Fences") ? "Fences" : "fences";
            if (root[fencesKey] is not System.Text.Json.Nodes.JsonArray fences)
            {
                fences = new System.Text.Json.Nodes.JsonArray();
                root[fencesKey] = fences;
            }

            var newItem = new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = Guid.NewGuid().ToString("N"),
                ["label"] = payload.Label,
                ["targetPath"] = payload.TargetPath,
                ["arguments"] = payload.Arguments
            };

            if (string.IsNullOrWhiteSpace(payload.TargetFenceId))
            {
                double offset = (fences.Count % 6) * 28;
                fences.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = Guid.NewGuid().ToString("N"),
                    ["title"] = payload.NewFenceTitle ?? payload.Label,
                    ["left"] = 72 + offset,
                    ["top"] = 72 + offset,
                    ["width"] = 316,
                    ["height"] = 236,
                    ["isRolledUp"] = true,
                    ["accentHex"] = "#A88BFF",
                    ["items"] = new System.Text.Json.Nodes.JsonArray { newItem }
                });
            }
            else
            {
                var match = fences.OfType<System.Text.Json.Nodes.JsonObject>()
                    .FirstOrDefault(f => string.Equals(
                        (f["id"] ?? f["Id"])?.GetValue<string>(),
                        payload.TargetFenceId,
                        StringComparison.OrdinalIgnoreCase));
                if (match is null) return false;
                string itemsKey = match.ContainsKey("items") ? "items" : match.ContainsKey("Items") ? "Items" : "items";
                if (match[itemsKey] is not System.Text.Json.Nodes.JsonArray items)
                {
                    items = new System.Text.Json.Nodes.JsonArray();
                    match[itemsKey] = items;
                }
                if (!items.OfType<System.Text.Json.Nodes.JsonObject>()
                    .Any(i => string.Equals(
                        (i["targetPath"] ?? i["TargetPath"])?.GetValue<string>(),
                        payload.TargetPath,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    items.Add(newItem);
                }
            }

            root[root.ContainsKey("FencesVisible") ? "FencesVisible" : "fencesVisible"] = true;
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryLaunchKinDeck()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "KinDeck.App.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "KinDeck", "KinBridge", "KinDeck.App.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "KinDeck", "Standalone", "KinDeck.App.exe")
        ];
        string? exe = candidates.FirstOrDefault(File.Exists);
        if (exe is null) return;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); } catch { }
    }

    private void PopulateAddToFolderMenu(ContextMenu menu, PinnedAppEntry entry)
    {
        var submenu = menu.Items.OfType<MenuItem>().FirstOrDefault(m => string.Equals(m.Header?.ToString(), "Add to Folder", StringComparison.Ordinal));
        if (submenu is null) return;
        submenu.Items.Clear();

        foreach (var folder in _config.DrawerFolders)
        {
            var targetFolder = folder;
            var item = new MenuItem { Header = targetFolder.Name };
            item.Click += (_, _) =>
            {
                AddEntryToFolder(targetFolder, entry);
                _expandedCustomFolders.Add(targetFolder.Name);
                _saveConfig();
                RefreshPinned();
            };
            submenu.Items.Add(item);
        }

        if (_config.DrawerFolders.Count > 0)
            submenu.Items.Add(new Separator());

        var newItem = new MenuItem { Header = "+ New Folder…" };
        newItem.Click += (_, _) =>
        {
            _pendingFolderApp = entry;
            ShowNewFolderInput();
        };
        submenu.Items.Add(newItem);
    }

    private static void TryShell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch { }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
                e.Handled = true;
                return;
            }
            Hide();
            e.Handled = true;
            return;
        }

        int total = _currentSmartActions.Count + _currentAppResults.Count;
        if (e.Key == Key.Down && total > 0)
        {
            _selectedIndex = (_selectedIndex + 1) % total;
            RenderSelectableResults();
            ScrollSelectedIntoView();
            e.Handled = true;
        }
        else if (e.Key == Key.Up && total > 0)
        {
            _selectedIndex = _selectedIndex <= 0 ? total - 1 : _selectedIndex - 1;
            RenderSelectableResults();
            ScrollSelectedIntoView();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && total > 0 && _selectedIndex >= 0)
        {
            e.Handled = true;
            if (_selectedIndex < _currentSmartActions.Count)
            {
                ExecuteSmartAction(_currentSmartActions[_selectedIndex]);
            }
            else
            {
                int appIdx = _selectedIndex - _currentSmartActions.Count;
                if (appIdx >= 0 && appIdx < _currentAppResults.Count)
                {
                    bool asAdmin = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                    LaunchInstalled(_currentAppResults[appIdx], asAdmin);
                }
            }
        }
    }

    private void ScrollSelectedIntoView()
    {
        if (_selectedIndex < _currentSmartActions.Count)
        {
            DrawerScroll.ScrollToTop();
            return;
        }
        int appIdx = _selectedIndex - _currentSmartActions.Count;
        if (SearchResultsList.ItemContainerGenerator.ContainerFromIndex(appIdx) is FrameworkElement el)
        {
            el.BringIntoView();
        }
    }

    private void OnWindowDeactivated(object sender, EventArgs e)
    {
        if (_openContextMenus > 0) return;
        if (!_allowClose && IsVisible)
        {
            Hide();
        }
    }
}
