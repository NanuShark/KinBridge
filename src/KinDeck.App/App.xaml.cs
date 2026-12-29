using System.Threading;
using System.Windows;
using CoreKin.UI.Tokens;
using KinBridge;
using KinDeck.App.Coordination;
using KinDeck.App.Services;

namespace KinDeck.App;

public partial class App : Application
{
    private static string AppVersion => typeof(App).Assembly.GetName().Version!.ToString(3);
    private const string MutexName = @"Local\CoreKin.KinDeck.SingleInstance";

    private Mutex? _singleInstanceMutex;
    private KinBridgeNode? _bridge;
    private FenceCoordinator? _coordinator;
    private KinDeckTrayService? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, MutexName, out bool isOwner);
        if (!isOwner)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            // Signal the running instance to toggle fence visibility via KinBridge.
            using var pingNode = new KinBridgeNode("kindeck-launcher", "KinDeck Launcher", AppVersion);
            _ = pingNode.SendAsync(KinBridgeAppIds.KinDeck, KinBridgeTopics.FencesToggle).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        var persistence = new KinDeckPersistenceService();
        var themeManager = new ThemeManager();
        _bridge = new KinBridgeNode(
            KinBridgeAppIds.KinDeck,
            "KinDeck",
            AppVersion,
            ["fences.manage", "theme.receive"]);

        _coordinator = new FenceCoordinator(persistence, themeManager, _bridge);
        _coordinator.Initialize();

        _tray = new KinDeckTrayService(
            () => _coordinator.CreateNewFence(),
            () => _coordinator.CreateNewPortalFence(),
            () => _coordinator.TogglePeek(),
            () => _coordinator.OpenRulesWindow(),
            () => _coordinator.Config.DoubleClickDesktopToToggle,
            () => _coordinator.ToggleDoubleClickDesktop(),
            () => _coordinator.ToggleVisibility(),
            () => _coordinator.ToggleLockAll(),
            () => _coordinator.SyncThemeFromBridge(),
            () => Shutdown(0));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _tray?.Dispose();
            _coordinator?.Dispose();
            _bridge?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }

        base.OnExit(e);
    }
}
