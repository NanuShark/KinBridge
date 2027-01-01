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
        if (e.Args.FirstOrDefault() == "--elevated-move")
        {
            Shutdown(DesktopShellHelper.RunElevatedMove(e.Args));
            return;
        }
        base.OnStartup(e);
#if DEBUG
        // Run before the single-instance handler so tests cannot toggle real fences.
        if (e.Args.FirstOrDefault() == "--verify-ui")
        {
            Shutdown(KinDeck.App.Windows.FenceWindow.VerifyLayout(e.Args.Contains("--render")));
            return;
        }
#endif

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
            ["fences.manage", "fences.add-item", "theme.receive"]);

        _coordinator = new FenceCoordinator(persistence, themeManager, _bridge);
        _coordinator.Initialize();

        var trayMenu = new KinDeckTrayMenu(
            () => _coordinator.CreateNewFence(),
            () => _coordinator.CreateNewPortalFence(),
            () => _coordinator.TogglePeek(),
            () => _coordinator.OpenRulesWindow(),
            () => _coordinator.Config.DoubleClickDesktopToToggle,
            () => _coordinator.ToggleDoubleClickDesktop(),
            () => _coordinator.ToggleVisibility(),
            () => _coordinator.ToggleLockAll(),
            () => _coordinator.SyncThemeFromBridge(),
            () => Shutdown(0),
            () => _coordinator.Config.Fences.Count,
            () => _coordinator.Config.FencesVisible,
            () => _coordinator.Config.Fences.Count > 0 && _coordinator.Config.Fences.All(f => f.IsLocked),
            WindowsStartup.IsEnabled,
            () =>
            {
                try
                {
                    WindowsStartup.SetEnabled(!WindowsStartup.IsEnabled());
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Couldn't change startup setting.\n\n{ex.Message}", "KinDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            },
            () => _coordinator.GetLayoutSnapshots(),
            idx => _coordinator.RestoreLayoutSnapshot(idx),
            () =>
            {
                int count = _coordinator.RecoverOrphanedManagedFiles();
                MessageBox.Show(
                    count > 0
                        ? $"Restored {count} orphaned item(s) back to your Desktop."
                        : "No orphaned managed files were found.",
                    "KinDeck",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            });
        _tray = new KinDeckTrayService(trayMenu);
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
