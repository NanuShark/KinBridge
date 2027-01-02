using System.Threading;
using System.Windows;
using CoreKin.UI.Tokens;
using KinBridge;
using KinPulse.App.Coordination;
using KinPulse.App.Models;
using KinPulse.App.Services;

namespace KinPulse.App;

public partial class App : Application
{
    private static string AppVersion => typeof(App).Assembly.GetName().Version!.ToString(3);
    private const string MutexName = @"Local\CoreKin.KinPulse.SingleInstance";

    private Mutex? _singleInstanceMutex;
    private KinBridgeNode? _bridge;
    private PulseCoordinator? _coordinator;
    private PulseTrayService? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, MutexName, out bool isOwner);
        if (!isOwner)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            using var pingNode = new KinBridgeNode("kinpulse-launcher", "KinPulse Launcher", AppVersion);
            _ = pingNode.SendAsync(KinBridgeAppIds.KinPulse, KinBridgeTopics.PulseToggle).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        var persistence = new PulsePersistenceService();
        var themeManager = new ThemeManager();
        _bridge = new KinBridgeNode(
            KinBridgeAppIds.KinPulse,
            "KinPulse",
            AppVersion,
            ["hud.overlay", "theme.receive"]);

        _coordinator = new PulseCoordinator(persistence, themeManager, _bridge);
        _coordinator.Initialize();

        _tray = new PulseTrayService(
            _coordinator.Config,
            _coordinator.ToggleVisibility,
            _coordinator.ToggleLock,
            _coordinator.ToggleAutoShowInGames,
            _coordinator.SetLayout,
            _coordinator.SetAnchor,
            _coordinator.SetTransparency,
            _coordinator.SetReminderMinutes,
            _coordinator.ToggleReadout,
            _coordinator.ResetSession,
            _coordinator.SyncThemeFromBridge,
            _coordinator.SetupOrRepairSensors,
            _coordinator.RemoveSensorTask,
            WindowsStartup.IsEnabled,
            () =>
            {
                try
                {
                    WindowsStartup.SetEnabled(!WindowsStartup.IsEnabled());
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Couldn't change startup setting.\n\n{ex.Message}", "KinPulse", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            },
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
