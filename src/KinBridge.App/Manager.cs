using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace KinBridge.Manager;

internal sealed partial class Manager : Window
{
    private const string Page = "https://kinbridge.local/index.html";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string CoreKinRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoreKin");
    private static readonly string Data = KinBridgePaths.DefaultBaseDirectory;
    private static readonly string Preferences = Path.Combine(Data, "manager.json");
    private readonly WebView2 view = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(22,23,27) };
    private readonly KinBridgeNode node = new("kinstudio", "KinStudio", Version);
    private static string Version => System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(Manager).Assembly.Location).ProductVersion
        ?? typeof(Manager).Assembly.GetName().Version!.ToString(3);
    private readonly Packages packages = new(Path.Combine(AppContext.BaseDirectory, "Packages"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs));
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(4) };
    private BridgeTrayService? tray;
    private bool backgroundStarted;
    private bool webViewInitialized;
    private bool forceExit;
    private bool cleanedUp;
    private string? pendingTab;
    private bool busy;
    private bool auto;
    private string lastCheck = "Not checked";
    private string? previous;
    private static readonly string[] Accents = ["#78dfff", "#78ffcd", "#c1a1ff", "#c0d3f2", "#60a5fa", "#22d3ee", "#78dfff", "#ff8a5b", "#34d399", "#f472b6", "#0284c7", "#cae7ff", "#ffcf99", "#ffdaa6", "#a6ecff", "#ecedef", "#944026", "#ccc3ff", "#79566f", "#d9ec8c"];
    private static readonly HashSet<string> ValidPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        "PremiumGlass",
        "FrostedObsidian",
        "StudioMissionControl",
        "AdaptiveGlass",
        "MidnightEmber",
        "EmeraldCanopy",
        "RoseQuartz",
        "SolarDaylight",
        "ClearGlass",
        "BlackPearl",
        "Champagne",
        "Glacier",
        "Graphite",
        "Porcelain",
        "Midnight",
        "FolioPorcelain",
        "FolioSmokedGlass"
    };

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--verify-updates")) return UpdateChecks.Run();
        if (args.Contains("--verify")) return Verify.Run();
        if (args.Contains("--verify-ui"))
        {
            var app = new Application();
            var window = new Manager { ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
            window.Loaded -= window.Start;
            window.Loaded += async (_, _) =>
            {
                var check = Verify.WebAsync(window.view);
                int code = await Task.WhenAny(check, Task.Delay(25000)) == check ? await check : 6;
                app.Shutdown(code);
            };
            return app.Run(window);
        }
        using var single = new System.Threading.Mutex(true, @"Local\CoreKin.KinBridge.Manager", out bool owner);
        bool startHidden = args.Contains("--tray") || args.Contains("--startup-launch");
        bool runStaggered = args.Contains("--startup-launch");
        if (!owner)
        {
            if (!startHidden)
            {
                try
                {
                    using var launcher = new KinBridgeNode("kinbridge-launcher", "KinBridge Launcher", Version);
                    _ = launcher.SendAsync("kinstudio", KinBridgeTopics.ShowWindow, timeoutMs: 600).GetAwaiter().GetResult();
                }
                catch { }
            }
            return 0;
        }
        var mainApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var manager = new Manager();
        mainApp.SessionEnding += (_, _) => manager.CleanupOnExit();
        mainApp.Exit += (_, _) => manager.CleanupOnExit();
        if (startHidden)
            manager.StartHiddenInTray(runStaggered);
        else
            manager.Show();
        int result = mainApp.Run();
        manager.CleanupOnExit();
        single.ReleaseMutex();
        single.Dispose();
        manager.InstallOnExit();
        return result;
    }

    public Manager()
    {
        Title = "KinBridge";
        Width = Math.Min(1160, SystemParameters.WorkArea.Width);
        Height = Math.Min(852, SystemParameters.WorkArea.Height);
        MinHeight = 480;
        MinWidth = 670;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(20,21,24));
        Content = view;
        Loaded += Start;
        node.PipeError += OnPipeError;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Activated += (_, _) => RefreshDesktopPreview();
        Closing += (_, e) =>
        {
            if (busy || (checking && updateStatus.StartsWith("Updating ", StringComparison.Ordinal)))
            {
                e.Cancel = true;
                return;
            }
            if (!forceExit && trayMode && staged == null)
            {
                e.Cancel = true;
                HideToTray();
            }
        };
        Closed += (_, _) =>
        {
            CleanupOnExit();
            Application.Current?.Shutdown(0);
        };
    }

    private void CleanupOnExit()
    {
        if (cleanedUp) return;
        cleanedUp = true;
        lifetime.Cancel();
        updateTimer.Stop();
        refresh.Stop();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        node.PipeError -= OnPipeError;
        node.MessageReceived -= OnNodeMessage;
        tray?.Dispose();
        tray = null;
        node.Dispose();
        view.Dispose();
    }

    private void EnsureBackgroundServices()
    {
        if (backgroundStarted) return;
        backgroundStarted = true;
        Directory.CreateDirectory(Data);
        CleanupOldStagedUpdates();
        LoadOptions();
        node.MessageReceived += OnNodeMessage;
        node.Start();
        updateTimer.Tick += (_, _) => { if (auto && !busy) _ = CheckOnlineAsync(); };
        updateTimer.Start();
        if (trayMode) EnsureTrayIcon();
        // This runs once per process, including tray-only launches. Wait for the
        // dispatcher, not the browser's ready message, before starting async work.
        if (ShouldCheckAtStartup(auto, InstalledManager, Environment.GetCommandLineArgs()))
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (auto && !lifetime.IsCancellationRequested) _ = CheckOnlineAsync();
            });
    }

    internal void StartHiddenInTray(bool runStaggered)
    {
        EnsureBackgroundServices();
        EnsureTrayIcon();
        if (runStaggered) _ = RunStaggeredStartupAsync(includeAllInstalledFallback: false);
    }

    private void OnNodeMessage(object? sender, KinBridgeMessage message)
    {
        if (message.Topic == KinBridgeTopics.ShowWindow)
            Dispatcher.InvokeAsync(() => ShowFromTray());
    }

    private void EnsureTrayIcon()
    {
        if (tray != null)
        {
            tray.Show();
            return;
        }
        tray = new BridgeTrayService(
            openWindow: () => Dispatcher.InvokeAsync(() => ShowFromTray()),
            openDiagnostics: () => Dispatcher.InvokeAsync(() => ShowFromTray("Diagnostics")),
            checkUpdates: () => Dispatcher.InvokeAsync(() =>
            {
                if (staged != null) ShowFromTray("Updates");
                else _ = CheckOnlineAsync();
            }),
            launchEnabledApps: () => Dispatcher.InvokeAsync(() => { _ = RunStaggeredStartupAsync(includeAllInstalledFallback: true); }),
            restoreTaskbar: () => Dispatcher.InvokeAsync(RestoreTaskbarFromTray),
            exitApp: () => Dispatcher.InvokeAsync(ExitApplication),
            getSubtitle: () =>
            {
                int running = node.DiscoverPeers().Count;
                return $"v{Version} · {running} running";
            });
        tray.Show();
    }

    private void UpdateTrayVisibility()
    {
        if (trayMode || !IsVisible) EnsureTrayIcon();
        else tray?.Hide();
    }

    private void ShowFromTray(string? targetTab = null)
    {
        if (targetTab != null) pendingTab = targetTab;
        ShowInTaskbar = true;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        UpdateTrayVisibility();
        if (webViewInitialized && targetTab != null)
        {
            Post(new { navigate = targetTab });
            pendingTab = null;
        }
    }

    private void HideToTray()
    {
        EnsureTrayIcon();
        ShowInTaskbar = false;
        Hide();
    }

    private void ExitApplication()
    {
        forceExit = true;
        if (IsLoaded || IsVisible) Close();
        else
        {
            CleanupOnExit();
            Application.Current?.Shutdown(0);
        }
    }

    private void RestoreTaskbarFromTray()
    {
        var tb = SuiteDiagnostics.InspectTaskbar();
        if (tb.GuardianActive &&
            MessageBox.Show(this,
                "KinBar's Guardian is currently replacing the Windows taskbar.\n\nRestore Windows taskbar windows anyway?",
                "KinBridge", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }
        int restored = SuiteDiagnostics.RestoreWindowsTaskbar();
        updateStatus = restored > 0
            ? $"Restored {restored} Windows taskbar window(s)."
            : "Windows taskbar is already visible.";
        Push(true);
    }

    private static bool IsKinBridgeRunEntryOwned(string? existing, string exePath)
    {
        if (string.IsNullOrEmpty(existing)) return false;
        string plain = $"\"{exePath}\"";
        string staggered = $"\"{exePath}\" --startup-launch";
        return string.Equals(existing, plain, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(existing, staggered, StringComparison.OrdinalIgnoreCase);
    }

    private void SetKinBridgeRunEntry(bool enabled, bool staggered)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Run);
        string exePath = Path.Combine(AppContext.BaseDirectory, "KinBridge.App.exe");
        if (key.GetValue("KinBridge") is string existing && !IsKinBridgeRunEntryOwned(existing, exePath))
            throw new IOException("Another KinBridge copy owns the startup entry.");

        if (enabled)
            key.SetValue("KinBridge", staggered ? $"\"{exePath}\" --startup-launch" : $"\"{exePath}\"");
        else
            key.DeleteValue("KinBridge", false);
    }

    private void SetCoordinatedStartup(bool enabled)
    {
        if (enabled)
        {
            var picked = Packages.Names
                .Where(n => packages.InstalledExe(n) != null && packages.IsStartupEnabled(n))
                .ToList();
            if (picked.Count == 0)
            {
                picked = Packages.Names
                    .Where(n => packages.InstalledExe(n) != null)
                    .ToList();
            }
            staggeredApps = picked;

            foreach (string appName in Packages.Names)
            {
                try
                {
                    if (packages.IsStartupEnabled(appName))
                        packages.SetStartupEnabled(appName, false);
                }
                catch { }
            }

            trayMode = true;
            coordinatedStartup = true;
            EnsureTrayIcon();
            SetKinBridgeRunEntry(true, staggered: true);
            SaveOptions();
        }
        else
        {
            foreach (string appName in staggeredApps)
            {
                try
                {
                    if (packages.InstalledExe(appName) != null)
                        packages.SetStartupEnabled(appName, true);
                }
                catch { }
            }

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Run);
                if (key?.GetValue("KinBridge") != null)
                    SetKinBridgeRunEntry(true, staggered: false);
            }
            catch { }

            coordinatedStartup = false;
            SaveOptions();
        }
    }

    private async Task<int> RunStaggeredStartupAsync(bool includeAllInstalledFallback)
    {
        var enabled = coordinatedStartup
            ? staggeredApps.Where(n => packages.InstalledExe(n) != null).ToList()
            : Packages.Names.Where(n => packages.InstalledExe(n) != null && packages.IsStartupEnabled(n)).ToList();

        if (enabled.Count == 0 && includeAllInstalledFallback)
            enabled = Packages.Names.Where(n => packages.InstalledExe(n) != null).ToList();

        var plan = StaggeredStartup.BuildPlan(enabled);
        if (plan.Count == 0) return 0;

        return await StaggeredStartup.RunAsync(
            plan,
            appName => node.DiscoverPeers().Any(p => p.AppId.Equals(appName, StringComparison.OrdinalIgnoreCase)),
            appName => packages.Launch(appName),
            lifetime.Token);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            tray?.RefreshAppearance();
            ApplyWindowFrame();
            RefreshDesktopPreview();
        });

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        OnDisplaySettingsChanged(sender, e);
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.Color or UserPreferenceCategory.General)
        {
            SystemThemeProbe.InvalidateCache();
            Dispatcher.InvokeAsync(() =>
            {
                if (!lifetime.IsCancellationRequested && !busy) Push(true);
            });
        }
    }

    private void OnPipeError(object? sender, Exception ex)
    {
        lastPipeError = ex.Message;
        Dispatcher.InvokeAsync(() => { if (!lifetime.IsCancellationRequested) Push(true); });
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        try
        {
            EnsureBackgroundServices();
            if (webViewInitialized) return;
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(Data, "WebView"));
            await view.EnsureCoreWebView2Async(env);
            webViewInitialized = true;
            var core = view.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("kinbridge.local", Path.Combine(AppContext.BaseDirectory, "Web"),
                CoreWebView2HostResourceAccessKind.Deny);
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.NavigationStarting += (_, a) => a.Cancel = a.Uri != Page;
            core.WebMessageReceived += Handle;
            refresh.Tick += (_, _) => { if (!busy) Push(); };
            core.Navigate(Page);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var open = MessageBox.Show(
                "KinBridge requires the Microsoft Edge WebView2 Runtime on Windows 10 and Windows 11.\n\nOpen Microsoft's official WebView2 download page now?",
                "WebView2 Runtime required",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes)
            {
                try
                {
                    using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download-section")
                    { UseShellExecute = true });
                }
                catch { }
            }
            Close();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "KinBridge startup"); Close(); }
    }

    private void Post(object data)
    {
        if (!webViewInitialized || view.CoreWebView2 == null) return;
        view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(data));
    }

    private DiagnosticsSnapshot BuildDiagnosticsSnapshot(IReadOnlyList<KinBridgePeerInfo> peers) =>
        SuiteDiagnostics.Collect(
            Version,
            Data,
            CoreKinRoot,
            UpdateFolder,
            node.PipeName,
            node.IsRunning,
            peers.Count,
            lastPing,
            lastPipeError,
            InstalledManager,
            auto,
            installAutomatically,
            lastCheck,
            updateStatus,
            staged != null,
            trayMode,
            coordinatedStartup,
            staggeredApps);

    private void Push(bool force = false)
    {
        if (!webViewInitialized || view.CoreWebView2 == null) return;
        try
        {
            var peers = node.DiscoverPeers();
            var theme = node.LoadSharedTheme();
            var apps = Packages.Names.Select(name =>
            {
                var peer = peers.FirstOrDefault(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase));
                var ping = LastPingFor(peer);
                bool? startupOverride = coordinatedStartup
                    ? staggeredApps.Contains(name, StringComparer.OrdinalIgnoreCase)
                    : null;
                return packages.Status(name, peer, appOffers.GetValueOrDefault(name), ping?.Ms, ping?.Ok, startupOverride);
            }).ToArray();
            using var key = Registry.CurrentUser.OpenSubKey(Run);
            var desktop = SystemThemeProbe.DesktopSource();
            RefreshDesktopPreview(desktop);
            var (wallAccent, wallSurface) = SystemThemeProbe.GetWallpaperColors(desktop);
            var diagnostics = BuildDiagnosticsSnapshot(peers);
            var power = node.LoadPowerMode();
            var powerState = SystemPowerProfile.ReadPowerState();
            var powerMode = new
            {
                batterySaverAuto = power?.BatterySaverAuto ?? true,
                batterySaverForced = power?.BatterySaverForced ?? false,
                gamingModeForced = power?.GamingModeForced ?? false,
                lowRamMode = SystemPowerProfile.IsLowRamActive(power),
                lowRamDetected = SystemPowerProfile.IsLowRamDevice(),
                totalRamGb = Math.Round(SystemPowerProfile.GetTotalMemoryGb(), 1),
                onBattery = powerState.OnBattery
            };
            string state = JsonSerializer.Serialize(new {
                apps, auto, lastCheck, lastPing, pipeError = lastPipeError, checking, transfer, installAutomatically, updateStatus, installedManager = InstalledManager,
                release = offer?.Tag, releaseNotes = offer?.ReleaseNotes, staged = staged != null, version = Version, launch = key?.GetValue("KinBridge") != null,
                trayMode, coordinatedStartup, staggeredApps, diagnostics, powerMode,
                preset = theme?.ActiveTheme ?? "PremiumGlass",
                accent = theme?.GlassAccent ?? "#78dfff",
                opacity = theme?.GlassOpacity ?? 55,
                fenceRadius = theme?.FenceRadius ?? 8,
                cardTabs = theme?.CardTabs ?? false,
                radius = theme?.CornerRadius ?? 18,
                wallpaperEdges = theme?.WallpaperEdges ?? true,
                reactiveLight = theme?.ReactiveLight ?? true,
                circadianGlass = theme?.CircadianGlass ?? false,
                colorMatchMode = NormalizeColorMatchMode(theme?.ColorMatchMode),
                windowsAccent = SystemThemeProbe.GetWindowsAccentHex(),
                windowsLight = SystemThemeProbe.IsWindowsLightTheme(),
                wallpaperAccent = wallAccent,
                wallpaperSurface = wallSurface
            }, CamelJson);
            if (force || state != previous) view.CoreWebView2.PostWebMessageAsJson(state);
            previous = state;
        }
        catch (Exception ex) { Post(new { error = ex.Message }); }
    }

    private async void Handle(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (busy || e.Source != Page) return;
        busy = true;
        string result = "";
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var data = doc.RootElement;
            string? action = data.GetProperty("action").GetString();
            int index = data.TryGetProperty("index", out var id) ? id.GetInt32() : 0;
            if ((uint)index >= (uint)Packages.Names.Length)
                throw new IOException("Unknown application.");
            var name = Packages.Names[index];
            if (checking && action is "install" or "remove" or "launch" or "downloadApp" or "bundle" or "restart" or "updateAll" or "restoreSuite")
                throw new IOException("Wait for the update check to complete.");
            if (action == "ready")
            {
                if (Environment.GetCommandLineArgs().Contains("--update-all") && InstalledManager)
                    result = await UpdateAllAsync(fromRestart: true);
                else
                {
                    var requested = Packages.Names.FirstOrDefault(n => Environment.GetCommandLineArgs().Contains("--update-" + n));
                    if (requested != null && InstalledManager)
                    {
                        result = await UpdateBundleAsync(requested);
                        if (auto) _ = CheckOnlineAsync();
                    }
                }
                refresh.Start();
                lastDesktop = null;
                Push(true);
                if (pendingTab != null)
                {
                    Post(new { navigate = pendingTab });
                    pendingTab = null;
                }
            }
            else if (action == "trayMode")
            {
                trayMode = data.GetProperty("enabled").GetBoolean();
                SaveOptions();
                UpdateTrayVisibility();
                result = trayMode ? "KinBridge will minimise to the system tray when closed." : "Closing KinBridge will exit the app.";
            }
            else if (action == "coordinatedStartup")
            {
                SetCoordinatedStartup(data.GetProperty("enabled").GetBoolean());
                result = coordinatedStartup
                    ? "Coordinated staggered startup enabled."
                    : "Switched back to individual app startup entries.";
            }
            else if (action == "staggerLaunchNow")
            {
                int launched = await RunStaggeredStartupAsync(includeAllInstalledFallback: true);
                result = launched > 0
                    ? $"Launched {launched} app(s) with staggered startup."
                    : "All enabled apps are already running.";
            }
            else if (action == "diagnostics")
            {
                await PingPeersAsync();
                result = "Diagnostics refreshed.";
            }
            else if (action == "copyDiagnostics")
            {
                var peers = node.DiscoverPeers();
                var snap = BuildDiagnosticsSnapshot(peers);
                var peerLines = peers.Select(p =>
                    $"{p.DisplayName} (PID {p.Pid}, v{p.Version}, pipe={p.PipeName}" +
                    (LastPingFor(p) is { } pg ? $", ping={(pg.Ok ? $"{pg.Ms} ms" : "failed")}" : "") + ")");
                Clipboard.SetText(SuiteDiagnostics.FormatReport(snap, peerLines));
                result = "Diagnostics report copied to clipboard.";
            }
            else if (action == "openDataFolder")
            {
                Directory.CreateDirectory(CoreKinRoot);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", CoreKinRoot) { UseShellExecute = true });
            }
            else if (action == "powerMode")
            {
                var power = new KinPowerModeState(
                    BatterySaverAuto: !data.TryGetProperty("batterySaverAuto", out var bsa) || bsa.GetBoolean(),
                    BatterySaverForced: data.TryGetProperty("batterySaverForced", out var bsf) && bsf.GetBoolean(),
                    GamingModeForced: data.TryGetProperty("gamingModeForced", out var gmf) && gmf.GetBoolean(),
                    LowRamMode: data.TryGetProperty("lowRamMode", out var lrm) && lrm.GetBoolean(),
                    LowRamExplicit: true,
                    UpdatedUtc: DateTimeOffset.UtcNow);
                await node.PublishPowerModeAsync(power);
                result = "Power and performance settings applied across the suite.";
            }
            else if (action == "restoreTaskbar")
            {
                var tb = SuiteDiagnostics.InspectTaskbar();
                if (!tb.GuardianActive ||
                    MessageBox.Show(this,
                        "KinBar's Guardian is currently replacing the Windows taskbar.\n\nRestore Windows taskbar windows anyway?",
                        "KinBridge", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                {
                    int restored = SuiteDiagnostics.RestoreWindowsTaskbar();
                    result = restored > 0
                        ? $"Restored {restored} Windows taskbar window(s)."
                        : "Windows taskbar is already visible.";
                }
            }
            else if (action == "updateAll")
            {
                result = await UpdateAllAsync();
            }
            else if (action == "check")
            {
                _ = CheckOnlineAsync();
            }
            else if (action == "checkApp")
            {
                _ = CheckOnlineAsync(download: false, onlyApp: name);
            }
            else if (action == "bundle")
            {
                result = await UpdateBundleAsync(name);
            }
            else if (action == "restart" && staged != null && InstalledManager)
            {
                // Close only after the current WebView action releases the busy guard.
                _ = Dispatcher.InvokeAsync(ExitApplication);
            }
            else if (action == "suiteApp" && InstalledManager && !checking && packages.IsManaged(name))
            {
                if (staged == null) await CheckOnlineAsync(download: true);
                if (staged != null) resumeApp = name;
                result = updateStatus;
            }
            else if (action == "downloadApp")
            {
                result = await DownloadAndInstallAppAsync(name);
            }
            else if (action == "pingSuite")
            {
                await PingPeersAsync();
                result = "Suite ping complete.";
            }
            else if (action == "download" && InstalledManager && offer != null)
            {
                _ = CheckOnlineAsync(download: true);
            }
            else if (action == "cancelUpdate" && !checking)
            {
                DiscardStaged();
                updateStatus = "Update cancelled";
            }
            else if (action == "auto")
            {
                SetOptions(data.GetProperty("enabled").GetBoolean(), installAutomatically);
            }
            else if (action == "autoInstall")
            {
                var enable = data.GetProperty("enabled").GetBoolean();
                SetOptions(enable || auto, enable);
            }
            else if (action == "startup")
            {
                bool enable = data.GetProperty("enabled").GetBoolean();
                if (!enable && coordinatedStartup)
                {
                    coordinatedStartup = false;
                    SaveOptions();
                }
                SetKinBridgeRunEntry(enable, coordinatedStartup);
            }
            else if (action == "appStartup")
            {
                bool enable = data.GetProperty("enabled").GetBoolean();
                if (coordinatedStartup)
                {
                    if (enable)
                    {
                        if (!staggeredApps.Contains(name, StringComparer.OrdinalIgnoreCase))
                            staggeredApps.Add(name);
                    }
                    else
                    {
                        staggeredApps.RemoveAll(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
                    }
                    SaveOptions();
                    result = enable ? $"{name} added to staggered startup." : $"{name} removed from staggered startup.";
                }
                else
                {
                    packages.SetStartupEnabled(name, enable);
                    result = enable ? $"{name} will start with Windows." : $"{name} removed from Windows startup.";
                }
            }
            else if (action == "theme")
            {
                var current = node.LoadSharedTheme();
                string requestedPreset = data.TryGetProperty("preset", out var pEl) ? pEl.GetString() ?? "PremiumGlass" : "PremiumGlass";
                string preset = ValidPresets.TryGetValue(requestedPreset, out var canonical) ? canonical : "PremiumGlass";
                int themeIdx = data.TryGetProperty("theme", out var tEl) ? tEl.GetInt32() : 0;
                string fallbackAccent = (uint)themeIdx < (uint)Accents.Length ? Accents[themeIdx] : Accents[0];
                string requestedAccent = data.TryGetProperty("accent", out var aEl) ? aEl.GetString() ?? "" : "";
                string accent = Regex.IsMatch(requestedAccent, @"\A#[0-9a-fA-F]{6}\z") ? requestedAccent.ToLowerInvariant() : fallbackAccent;
                bool wallpaperEdges = data.TryGetProperty("wallpaperEdges", out var wEl) ? wEl.GetBoolean() : current?.WallpaperEdges ?? true;
                bool reactiveLight = data.TryGetProperty("reactiveLight", out var rEl) ? rEl.GetBoolean() : current?.ReactiveLight ?? true;
                bool circadianGlass = data.TryGetProperty("circadianGlass", out var cEl) ? cEl.GetBoolean() : current?.CircadianGlass ?? false;
                string colorMatchMode = NormalizeColorMatchMode(data.TryGetProperty("colorMatchMode", out var mEl) ? mEl.GetString() : current?.ColorMatchMode);

                var theme = new KinSharedThemeState(preset,
                    Math.Clamp(data.GetProperty("opacity").GetInt32(), 4, 95),
                    accent, wallpaperEdges, reactiveLight, circadianGlass, "kinstudio",
                    DateTimeOffset.UtcNow, Math.Clamp(data.GetProperty("radius").GetInt32(), 0, 30), colorMatchMode,
                    data.TryGetProperty("fenceRadius", out var fr) ? Math.Clamp(fr.GetInt32(), 0, 30) : current?.FenceRadius,
                    data.TryGetProperty("cardTabs", out var ct) ? ct.GetBoolean() : current?.CardTabs ?? false);
                await node.PublishSharedThemeAsync(theme);
                if (!string.Equals(node.LoadSharedTheme()?.GlassAccent, theme.GlassAccent, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unable to save the shared theme.");
                result = "Shared theme saved.";
            }
            else if (action == "backupSuite")
            {
                var dlg = new SaveFileDialog
                {
                    Title = "Export CoreKin Settings Backup",
                    Filter = "KinBridge Backup (*.zip)|*.zip",
                    FileName = $"CoreKin-Backup-{DateTime.Now:yyyyMMdd}.zip"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    var stats = await Task.Run(() => SuiteBackup.Create(CoreKinRoot, dlg.FileName, Version));
                    result = $"Backup saved ({stats.FileCount} files).";
                }
            }
            else if (action == "restoreSuite")
            {
                var dlg = new OpenFileDialog
                {
                    Title = "Restore CoreKin Settings Backup",
                    Filter = "KinBridge Backup (*.zip)|*.zip"
                };
                if (dlg.ShowDialog(this) == true &&
                    MessageBox.Show(this,
                        "Restore settings from this backup?\n\nRunning CoreKin apps will be closed and restarted to load the restored settings.",
                        "KinBridge", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                {
                    var peers = node.DiscoverPeers();
                    var runningApps = Packages.Names
                        .Where(n => peers.Any(p => p.AppId.Equals(n, StringComparison.OrdinalIgnoreCase)))
                        .ToList();

                    foreach (string appName in runningApps)
                    {
                        var peer = peers.First(p => p.AppId.Equals(appName, StringComparison.OrdinalIgnoreCase));
                        await node.SendAsync(peer.AppId, KinBridgeTopics.RequestExit);
                        try
                        {
                            using var proc = System.Diagnostics.Process.GetProcessById(peer.Pid);
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            await proc.WaitForExitAsync(cts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            throw new IOException($"{appName} did not close in time. Close it manually and retry restore.");
                        }
                        catch (ArgumentException) { }
                    }

                    if (runningApps.Any(n => n.Equals("KinPulse", StringComparison.OrdinalIgnoreCase)))
                        await Task.Run(Packages.StopKinPulseSensorDaemon);

                    var restored = await Task.Run(() => SuiteBackup.Restore(dlg.FileName, CoreKinRoot));
                    LoadOptions();

                    foreach (string appName in runningApps)
                    {
                        try
                        {
                            if (packages.InstalledExe(appName) != null)
                                packages.Launch(appName);
                        }
                        catch { }
                    }

                    result = $"Restored {restored.FileCount} setting file(s).";
                }
            }
            else if (action == "exportTheme")
            {
                var current = node.LoadSharedTheme() ?? new KinSharedThemeState(
                    "PremiumGlass", 55, "#78dfff", true, true, false, "kinstudio", DateTimeOffset.UtcNow, 18);
                var dlg = new SaveFileDialog
                {
                    Title = "Export KinStudio Theme",
                    Filter = "KinBridge Theme (*.json)|*.json",
                    FileName = "kinstudio-theme.json"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = true }));
                    result = "Theme exported.";
                }
            }
            else if (action == "importTheme")
            {
                var dlg = new OpenFileDialog
                {
                    Title = "Import KinStudio Theme",
                    Filter = "KinBridge Theme (*.json)|*.json"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    var loaded = JsonSerializer.Deserialize<KinSharedThemeState>(File.ReadAllText(dlg.FileName));
                    if (loaded == null || !ValidPresets.TryGetValue(loaded.ActiveTheme, out var canonical) ||
                        !Regex.IsMatch(loaded.GlassAccent ?? "", @"\A#[0-9a-fA-F]{6}\z"))
                        throw new IOException("Invalid theme file.");
                    var normalized = loaded with
                    {
                        ActiveTheme = canonical,
                        GlassOpacity = Math.Clamp(loaded.GlassOpacity, 4, 95),
                        GlassAccent = loaded.GlassAccent!.ToLowerInvariant(),
                        FenceRadius = loaded.FenceRadius is int f ? Math.Clamp(f, 0, 30) : null,
                        CornerRadius = loaded.CornerRadius is int cr ? Math.Clamp(cr, 0, 30) : 18,
                        ColorMatchMode = NormalizeColorMatchMode(loaded.ColorMatchMode),
                        UpdatedByApp = "kinstudio",
                        UpdatedUtc = DateTimeOffset.UtcNow
                    };
                    await node.PublishSharedThemeAsync(normalized);
                    result = "Imported theme applied.";
                }
            }
            else if (action == "install")
            {
                var selection = data.GetProperty("selection").EnumerateArray().Select(x => x.GetBoolean()).ToArray();
                if (selection.Length != Packages.Names.Length) return;
                bool startWithWindows = !data.TryGetProperty("startWithWindows", out var swEl) || swEl.GetBoolean();
                foreach (var app in Packages.Names.Where((_, i) => selection[i]))
                {
                    EnsureStopped(app);
                    await Task.Run(() => packages.Install(app));
                    if (startWithWindows)
                    {
                        try { packages.SetStartupEnabled(app, true); } catch { }
                    }
                }
                result = "Installation complete. Launch your apps from Applications or Start.";
            }
            else if (action == "remove")
            {
                if (MessageBox.Show(this, $"Uninstall {name} from Windows?\n\nYour settings and themes will stay saved.",
                    "KinBridge", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                {
                    bool wasRunning = node.DiscoverPeers().Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (wasRunning)
                    {
                        await node.SendAsync(name.ToLowerInvariant(), KinBridgeTopics.RequestExit);
                        for (int attempt = 0; attempt < 25; attempt++)
                        {
                            await Task.Delay(100);
                            if (!node.DiscoverPeers().Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase)))
                                break;
                        }
                    }
                    EnsureStopped(name);
                    await Task.Run(() => packages.Remove(name));
                    result = $"{name} uninstalled.";
                }
            }
            else if (action == "launch")
            {
                EnsureStopped(name);
                packages.Launch(name);
                result = $"Starting {name}…";
            }
            else if (action == "stop")
            {
                if (!await node.SendAsync(name.ToLowerInvariant(), KinBridgeTopics.RequestExit))
                    throw new IOException($"Use Exit in the {name} tray menu.");
                result = $"Exit requested for {name}.";
            }
        }
        catch (Exception ex) { result = ex.Message; }
        finally
        {
            busy = false;
            Push(true);
            Post(new { complete = true, result });
        }
    }

    private static string NormalizeColorMatchMode(string? mode) =>
        mode?.ToLowerInvariant() switch
        {
            "windows" => "windows",
            "wallpaper" => "wallpaper",
            _ => "custom"
        };

    private void EnsureStopped(string name)
    {
        if (node.DiscoverPeers().Any(p => p.AppId.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"Exit {name} first.");
    }
}
