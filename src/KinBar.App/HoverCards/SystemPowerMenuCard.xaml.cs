using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using KinBar.Core.Interop;

namespace KinBar.App.HoverCards;

public partial class SystemPowerMenuCard : UserControl
{
    private readonly Action _openSettings;
    private readonly Action _cycleTheme;
    private readonly Action _relinkAll;
    private readonly Action _restartKinBar;
    private readonly Action _exitKinBar;
    private readonly Action _close;
    private readonly Action? _openAiMonitor;

    public SystemPowerMenuCard(
        Action openSettings,
        Action cycleTheme,
        Action relinkAll,
        Action restartKinBar,
        Action exitKinBar,
        Action close,
        Action? openAiMonitor = null)
    {
        InitializeComponent();
        _openSettings = openSettings;
        _cycleTheme = cycleTheme;
        _relinkAll = relinkAll;
        _restartKinBar = restartKinBar;
        _exitKinBar = exitKinBar;
        _close = close;
        _openAiMonitor = openAiMonitor;
        AiMonitorBtn.Visibility = _openAiMonitor is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => _close();

    private void OnControlCenterClick(object sender, RoutedEventArgs e) { _close(); _openSettings(); }
    private void OnAiMonitorClick(object sender, RoutedEventArgs e) { _close(); _openAiMonitor?.Invoke(); }
    private void OnCycleThemeClick(object sender, RoutedEventArgs e) { _cycleTheme(); }
    private void OnRelinkClick(object sender, RoutedEventArgs e) { _close(); _relinkAll(); }
    private void OnRestartKinBarClick(object sender, RoutedEventArgs e) { _close(); _restartKinBar(); }
    private void OnExitKinBarClick(object sender, RoutedEventArgs e) { _close(); _exitKinBar(); }

    private void OnWinSettingsClick(object sender, RoutedEventArgs e) { _close(); Launch("ms-settings:"); }
    private void OnTaskManagerClick(object sender, RoutedEventArgs e) { _close(); Launch("taskmgr.exe"); }
    private void OnPowerOptionsClick(object sender, RoutedEventArgs e) { _close(); Launch("ms-settings:powersleep"); }
    private void OnLockClick(object sender, RoutedEventArgs e) { _close(); NativeMethods.LockWorkStation(); }
    private void OnSleepClick(object sender, RoutedEventArgs e) { _close(); NativeMethods.SetSuspendState(false, false, false); }
    private void OnSignOutClick(object sender, RoutedEventArgs e) { _close(); Launch("shutdown.exe", "/l"); }
    private void OnRestartPcClick(object sender, RoutedEventArgs e) { _close(); Launch("shutdown.exe", "/r /t 0"); }
    private void OnShutdownPcClick(object sender, RoutedEventArgs e) { _close(); Launch("shutdown.exe", "/s /t 0"); }

    private static void Launch(string target, string args = "")
    {
        try { Process.Start(new ProcessStartInfo(target, args) { UseShellExecute = true }); }
        catch { }
    }
}
