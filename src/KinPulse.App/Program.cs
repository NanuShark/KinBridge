using KinPulse.App.Services;

namespace KinPulse.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--sensor-daemon", StringComparer.OrdinalIgnoreCase))
            return PawnIoSensorBridge.RunDaemon(args);

        if (args.Contains("--setup-sensor", StringComparer.OrdinalIgnoreCase))
            return PawnIoSensorBridge.RunElevatedSetup(args);

        if (args.Contains("--remove-sensors", StringComparer.OrdinalIgnoreCase))
            return PawnIoSensorBridge.RunElevatedRemoveTask();

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
