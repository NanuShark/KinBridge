using System.IO;
using Microsoft.Win32;

namespace KinDeck.App.Services;

public static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "KinDeck";

    public static string LaunchCommand(string folder)
    {
        string exe = Path.Combine(folder, "KinDeck.App.exe");
        if (!File.Exists(exe))
            throw new FileNotFoundException("KinDeck.App.exe was not found.", exe);
        string command = $"\"{exe}\"";
        if (command.Length > 260)
            throw new IOException("Move KinDeck to a shorter folder path to enable startup.");
        return command;
    }

    private static bool Read(RegistryKey? key)
    {
        var value = key?.GetValue(ValueName);
        if (value == null) return false;
        if (value is not string command || !command.EndsWith("\\KinDeck.App.exe\"", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Another startup entry already uses the name KinDeck.");
        return true;
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return Read(key);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        bool registered = Read(key);
        if (enabled)
            key.SetValue(ValueName, LaunchCommand(AppContext.BaseDirectory), RegistryValueKind.String);
        else if (registered)
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
