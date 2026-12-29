using Microsoft.Win32;
using System.IO;

namespace KinBar.App.Services;

public static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "KinBar";

    public static string LaunchCommand(string installedFolder, string portableFolder)
    {
        string exe = Path.Combine(installedFolder, "KinBar.App.exe");
        if (!File.Exists(exe)) exe = Path.Combine(portableFolder, "KinBar.App.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("KinBar.App.exe was not found.", exe);
        string command = $"\"{exe}\"";
        if (command.Length > 260)
            throw new IOException("Move KinBar to a shorter folder path to enable startup.");
        return command;
    }

    private static bool Read(RegistryKey? key)
    {
        var value = key?.GetValue(ValueName);
        if (value == null) return false;
        if (value is not string command || !command.EndsWith("\\KinBar.App.exe\"", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Another startup entry already uses the name KinBar.");
        return true;
    }

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return Read(key);
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        bool registered = Read(key);
        if (enabled)
        {
            var location = UserInstall.IsWindowsInstall
                ? AppContext.BaseDirectory : UserInstall.InstallDirectory;
            key.SetValue(ValueName, LaunchCommand(location, AppContext.BaseDirectory), RegistryValueKind.String);
        }
        else if (registered)
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
