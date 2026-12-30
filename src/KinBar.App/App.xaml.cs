using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using CoreKin.UI.Tokens;
using KinBar.App.Coordination;
using KinBar.App.Services;
using KinBar.Core.Models;
using KinBar.Core.Services;
using KinBar.Core.Widgets;
using KinBridge;

namespace KinBar.App;

public partial class App : Application
{
    private const string MutexName = @"Local\CoreKin.KinBar.SingleInstance";

    private Mutex? _singleInstanceMutex;
    private LayoutPersistenceService? _persistence;
    private ThemeManager? _themeManager;
    private IconCacheService? _iconCache;
    private StartMenuIndexService? _startMenu;
    private WindowTrackerService? _windowTracker;
    private FullscreenGuardService? _fullscreenGuard;
    private AppBarService? _appBarService;
    private SmtcMediaService? _mediaService;
    private ClipboardHistoryService? _clipboard;
    private SystemStatusService? _systemStatus;
    private HardwareDetailsService? _hardwareDetails;
    private CorinBridgeService? _corinBridge;
    private KinBridgeNode? _kinBridge;
    private TrayHostService? _trayHost;
    private CapsuleDockCoordinator? _coordinator;
    private TrayIconService? _trayIcon;
    private DispatcherTimer? _autoExitTimer;
    private string _logPath = string.Empty;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.FirstOrDefault() == "--guardian")
        {
            Shutdown(TaskbarGuardian.Run(e.Args));
            return;
        }
        base.OnStartup(e);
        bool previewOnly = e.Args.Contains("--setup-preview");
        bool showSetup = previewOnly || e.Args.Contains("--setup");

        string dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CoreKin",
            "KinBar");
        Directory.CreateDirectory(dataDir);
        _logPath = Path.Combine(dataDir, "kinbar.log");

        _singleInstanceMutex = new Mutex(true, MutexName, out bool isOwner);
        if (!isOwner)
        {
            if (showSetup) MessageBox.Show("Exit KinBar from the system tray before running setup.", "KinBar Setup");
            Log("Another KinBar instance is already running; exiting cleanly.");
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log($"UNHANDLED DISPATCHER EXCEPTION: {args.Exception}");
            _coordinator?.RestoreTaskbar();
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log($"UNHANDLED APPDOMAIN EXCEPTION: {args.ExceptionObject}");
        };

        try
        {
            Log($"Starting KinBar v{typeof(App).Assembly.GetName().Version?.ToString(3)} by CoreKin Technologies...");

            TaskbarGuardian.RecoverInterruptedSession();
            _persistence = new LayoutPersistenceService();
            bool firstRun = !File.Exists(_persistence.ConfigFilePath);
            Windows.SetupWindow? setup = null;
            if ((!UserInstall.IsWindowsInstall && (firstRun || showSetup)) && !e.Args.Any(arg => arg.StartsWith("--exit-after-ms=", StringComparison.Ordinal)))
            {
                setup = new Windows.SetupWindow();
                if (previewOnly) setup.PreviewOnly();
                if (setup.ShowDialog() != true)
                {
                    Shutdown();
                    return;
                }
            }

            bool pending = setup is { Temporary: true } or { InstallRequested: true };
            if (pending) _persistence.BeginTrial();
            KinBarConfig config = firstRun && setup != null ? LayoutPersistenceService.CreateDefaultConfig() : _persistence.Load();
            if (setup != null)
            {
                setup.ApplyTo(config);
                _persistence.Save(config);
            }

            _themeManager = new ThemeManager();
            config.ApplyGlassOptions(_themeManager);
            _themeManager.ApplyTheme(config.ActiveTheme, Resources);

            _iconCache = new IconCacheService();
            _startMenu = new StartMenuIndexService(_iconCache);
            _windowTracker = new WindowTrackerService(Dispatcher, _iconCache);
            _fullscreenGuard = new FullscreenGuardService(Dispatcher);
            _appBarService = new AppBarService();
            _mediaService = new SmtcMediaService();
            _clipboard = new ClipboardHistoryService();
            _systemStatus = new SystemStatusService(Dispatcher);
            _hardwareDetails = new HardwareDetailsService(_systemStatus);
            _corinBridge = new CorinBridgeService();
            _kinBridge = new KinBridgeNode(
                KinBridgeAppIds.KinBar,
                "KinBar",
                typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.5.3",
                ["theme.publish", "theme.receive", "fences.control"]);
            _trayHost = new TrayHostService(_iconCache);

            var registry = new WidgetPackRegistry();

            _windowTracker.Start(config.PinnedApps);
            _fullscreenGuard.Start(config.FullscreenAutoHide);
            _clipboard.Start();
            _systemStatus.Start();
            _corinBridge.SetEnabled(config.CorinIntegrationEnabled);
            _ = _mediaService.InitializeAsync();

            _coordinator = new CapsuleDockCoordinator(
                config,
                _persistence,
                _themeManager,
                registry,
                _iconCache,
                _startMenu,
                _windowTracker,
                _fullscreenGuard,
                _appBarService,
                _mediaService,
                _clipboard,
                _systemStatus,
                _hardwareDetails,
                _corinBridge,
                Log,
                () => Shutdown(0),
                _trayHost,
                _kinBridge);

            _kinBridge.Start();
            _coordinator.Initialize();
            _coordinator.ApplyStartupTaskbarMode(
                UserInstall.IsWindowsInstall,
                e.Args.Any(arg => arg.StartsWith("--exit-after-ms=", StringComparison.OrdinalIgnoreCase)));
            if (!firstRun && setup == null) _coordinator.PlayStartupAnimation();
            if (pending)
            {
                var trial = new Windows.TrialWindow(() => _persistence.CommitTrial(config), previewOnly, setup!.InstallRequested);
                MainWindow = trial;
                trial.Show();
            }
            _trayHost.Start(broadcastOnStart: true);
            _ = Task.Delay(1200).ContinueWith(_ => _startMenu.WarmUpAsync());

            _trayIcon = new TrayIconService(
                () => _coordinator.OpenAppDrawer(),
                () => _coordinator.OpenSettings(),
                () => _coordinator.CycleTheme(),
                () => _coordinator.RelinkAllWidgets(),
                () => Shutdown(0),
                () => config.SafePreviewMode,
                _coordinator.SetSafePreviewMode,
                () => _persistence.IsTemporary,
                () => _coordinator.OpenHomeOverview(),
                configFolder: dataDir,
                restartApp: () =>
                {
                    try
                    {
                        string? exe = Environment.ProcessPath;
                        if (!string.IsNullOrWhiteSpace(exe))
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
                    }
                    catch { }
                    Shutdown(0);
                },
                toggleKinDeck: () => _coordinator.ToggleKinDeckFences());

            Log($"WinEventHook active={_windowTracker.IsHookActive} | FullscreenGuard active={_fullscreenGuard.IsHookActive} | ClipboardListener active={_clipboard.IsListenerActive} | ConfigPath={_persistence.ConfigFilePath}");

            ConfigureOptionalExitTimer(e.Args);
        }
        catch (Exception ex)
        {
            Log($"FATAL STARTUP ERROR: {ex}");
            Shutdown(1);
        }
    }

    private void ConfigureOptionalExitTimer(string[] args)
    {
        foreach (string arg in args)
        {
            const string prefix = "--exit-after-ms=";
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(arg[prefix.Length..], out int ms) &&
                ms >= 250)
            {
                Log($"Auto-exit smoke timer scheduled for {ms}ms.");
                _autoExitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                _autoExitTimer.Tick += (_, _) =>
                {
                    _autoExitTimer.Stop();
                    Log("Auto-exit smoke timer elapsed; shutting down cleanly.");
                    Shutdown(0);
                };
                _autoExitTimer.Start();
                break;
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _autoExitTimer?.Stop();
            _coordinator?.Dispose();
            _kinBridge?.Dispose();
            _trayHost?.Dispose();
            _trayIcon?.Dispose();
            _corinBridge?.Dispose();
            _hardwareDetails?.Dispose();
            _clipboard?.Dispose();
            _mediaService?.Dispose();
            _systemStatus?.Dispose();
            _fullscreenGuard?.Dispose();
            _windowTracker?.Dispose();
            _appBarService?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            Log($"KinBar shut down cleanly (exitCode={e.ApplicationExitCode}).");
        }
        catch (Exception ex)
        {
            Log($"Shutdown cleanup error: {ex.Message}");
        }

        base.OnExit(e);
    }

    private void Log(string message)
    {
        try
        {
            File.AppendAllText(_logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
