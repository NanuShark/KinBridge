using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace KinBridge.Manager;

internal sealed class Packages(string source, string root, string programs)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static readonly string[] Names = ["KinBar", "KinDeck", "KinPulse"];
    private readonly Dictionary<string, (DateTime WriteUtc, string TargetPath)> _shortcutCache = new(StringComparer.OrdinalIgnoreCase);
    private static string Exe(string name) => name + ".App.exe";
    private string Installer(string name) => Path.Combine(source, name + "-Setup.exe");

    internal Version? PackageVersion(string name)
    {
        if (!Names.Contains(name) || !File.Exists(Installer(name))) return null;
        var info = FileVersionInfo.GetVersionInfo(Installer(name));
        return info.ProductName?.Trim() == name && Version.TryParse(info.FileVersion?.Trim(), out var version) ? version : null;
    }
    private const string UnifiedMarker = ".corekin-install";
    private const string LegacyManagedMarker = ".kinbridge-install";
    private const string LegacyStandaloneMarker = ".standalone-install";

    private string UnifiedFolder(string name) => Path.Combine(root, name);
    private string LegacyManagedFolder(string name) => Path.Combine(root, name, "KinBridge");
    private string Link(string name) => Path.Combine(programs, name + ".lnk");

    private static bool HasInstallMarker(string folder) =>
        File.Exists(Path.Combine(folder, UnifiedMarker)) ||
        File.Exists(Path.Combine(folder, LegacyManagedMarker)) ||
        File.Exists(Path.Combine(folder, LegacyStandaloneMarker));

    private static Version? VersionAt(string folder, string name)
    {
        string dll = Path.Combine(folder, name + ".App.dll");
        return File.Exists(Path.Combine(folder, Exe(name))) && File.Exists(dll)
            ? AssemblyName.GetAssemblyName(dll).Version : null;
    }

    private string? TryReadShortcutTarget(string path)
    {
        if (!File.Exists(path))
        {
            _shortcutCache.Remove(path);
            return null;
        }

        DateTime writeUtc = File.GetLastWriteTimeUtc(path);
        if (_shortcutCache.TryGetValue(path, out var cached) && cached.WriteUtc == writeUtc)
            return cached.TargetPath;

        object? shellObj = null;
        object? shortcutObj = null;
        try
        {
            shellObj = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!);
            if (shellObj is null) return null;
            dynamic shell = shellObj;
            shortcutObj = shell.CreateShortcut(path);
            if (shortcutObj is null) return null;
            dynamic shortcut = shortcutObj;
            string target = (string?)shortcut.TargetPath ?? string.Empty;
            _shortcutCache[path] = (writeUtc, target);
            return target;
        }
        finally
        {
            if (shortcutObj is not null && Marshal.IsComObject(shortcutObj))
                Marshal.FinalReleaseComObject(shortcutObj);
            if (shellObj is not null && Marshal.IsComObject(shellObj))
                Marshal.FinalReleaseComObject(shellObj);
        }
    }

    private string? InstalledFolder(string name)
    {
        string unified = UnifiedFolder(name);
        if (File.Exists(Path.Combine(unified, Exe(name))) &&
            (HasInstallMarker(unified) || File.Exists(Path.Combine(unified, "unins000.exe"))))
            return unified;

        string legacy = LegacyManagedFolder(name);
        if (File.Exists(Path.Combine(legacy, LegacyManagedMarker)) &&
            File.Exists(Path.Combine(legacy, Exe(name))))
            return legacy;

        string? path = TryReadShortcutTarget(Link(name));
        if (string.IsNullOrEmpty(path) ||
            !Path.GetFileName(path).Equals(Exe(name), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(path))
            return null;
        return Path.GetDirectoryName(path);
    }

    internal Version? InstalledVersion(string name)
    {
        var folder = InstalledFolder(name);
        return folder == null ? null : VersionAt(folder, name);
    }

    internal string? InstalledExe(string name)
    {
        var folder = InstalledFolder(name);
        if (folder == null) return null;
        string exe = Path.Combine(folder, Exe(name));
        return File.Exists(exe) ? exe : null;
    }

    internal bool IsStartupEnabled(string name)
    {
        if (!Names.Contains(name)) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(name) is string command &&
                   command.EndsWith($"\\{Exe(name)}\"", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal void SetStartupEnabled(string name, bool enabled)
    {
        if (!Names.Contains(name)) throw new ArgumentException(nameof(name));
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        var existing = key.GetValue(name);
        if (existing is not null &&
            (existing is not string cmd || !cmd.EndsWith($"\\{Exe(name)}\"", StringComparison.OrdinalIgnoreCase)))
        {
            throw new IOException($"Another startup entry already uses the name {name}.");
        }

        if (enabled)
        {
            string exe = InstalledExe(name) ?? throw new IOException($"Install {name} first.");
            string command = $"\"{exe}\"";
            if (command.Length > 260)
                throw new IOException($"Move {name} to a shorter folder path to enable startup.");
            key.SetValue(name, command, RegistryValueKind.String);
        }
        else if (existing is not null)
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    internal bool IsManaged(string name)
    {
        string? folder = InstalledFolder(name);
        if (folder == null) return false;
        return string.Equals(folder, UnifiedFolder(name), StringComparison.OrdinalIgnoreCase) ||
               string.Equals(folder, LegacyManagedFolder(name), StringComparison.OrdinalIgnoreCase);
    }

    internal static void StopKinPulseSensorDaemon()
    {
        try
        {
            string pipeName = KinBridgePaths.SensorPipeName();
            using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                client.Connect(120);
                using var writer = new StreamWriter(client, new UTF8Encoding(false), 64, leaveOpen: true) { AutoFlush = true };
                writer.WriteLine("EXIT");
            }

            for (int i = 0; i < 15; i++)
            {
                Thread.Sleep(100);
                try
                {
                    using var probe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    probe.Connect(40);
                }
                catch
                {
                    break;
                }
            }
        }
        catch { }
    }

    internal void RunVerifiedSetup(string installerPath, string name)
    {
        if (name.Equals("KinPulse", StringComparison.OrdinalIgnoreCase))
            StopKinPulseSensorDaemon();
        RunSetup(installerPath, name, false);
    }

    private static bool HasBundleUpdate(string name, string? folder, Version? installed, Version? available)
    {
        // Early KinDeck builds inherited KinBar product metadata before independent versioning.
        bool legacyDeck = name == "KinDeck" && folder != null && installed == new Version(0, 5, 2, 0)
            && FileVersionInfo.GetVersionInfo(Path.Combine(folder, "KinDeck.App.dll")).ProductName == "KinBar";
        return installed != null && available != null && (available > installed || legacyDeck || !File.Exists(Path.Combine(folder!, "unins000.exe")));
    }

    internal bool CanUpdateManaged(string name)
    {
        string? folder = InstalledFolder(name);
        return folder != null && HasBundleUpdate(name, folder, VersionAt(folder, name), PackageVersion(name));
    }

    internal object Status(string name, KinBridgePeerInfo? peer, AppReleaseStatus? online = null, int? pingMs = null, bool? pingOk = null, bool? startupOverride = null)
    {
        var folder = InstalledFolder(name);
        bool managed = folder != null && (
            string.Equals(folder, UnifiedFolder(name), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(folder, LegacyManagedFolder(name), StringComparison.OrdinalIgnoreCase));
        var installed = folder == null ? null : VersionAt(folder, name);
        var available = PackageVersion(name);
        bool localUpdate = installed != null && HasBundleUpdate(name, folder, installed, available);
        bool hasOnline = online?.IsUpdateAvailable == true && online.Asset != null && installed != null;
        bool preferOnline = hasOnline && (available == null || (online!.LatestVersion != null && online.LatestVersion > available));
        return new
        {
            name, running = peer != null, installed = installed != null, managed,
            startup = installed != null && (startupOverride ?? IsStartupEnabled(name)),
            version = peer?.Version ?? installed?.ToString(3) ?? available?.ToString(3),
            package = available?.ToString(3),
            update = localUpdate,
            onlineVersion = online?.LatestVersion?.ToString(3),
            onlineTag = online?.Tag,
            onlineUpdate = online?.IsUpdateAvailable == true,
            onlineFromSuite = online?.FromSuiteRelease == true,
            onlineNotes = online?.ReleaseNotes,
            canDownloadOnline = hasOnline,
            preferOnline,
            pid = peer?.Pid,
            pipe = peer?.PipeName,
            pingMs,
            pingOk
        };
    }

    internal void Launch(string name)
    {
        string folder = InstalledFolder(name) ?? throw new IOException("Install " + name + " first.");
        using var _ = Process.Start(new ProcessStartInfo(Path.Combine(folder, Exe(name)))
        {
            WorkingDirectory = folder, UseShellExecute = false
        });
    }

    private static string? ReadInstallMarker(string path)
    {
        foreach (string marker in new[] { UnifiedMarker, LegacyManagedMarker, LegacyStandaloneMarker })
        {
            string file = Path.Combine(path, marker);
            if (File.Exists(file)) return File.ReadAllText(file).Trim();
        }
        return null;
    }

    private static void CheckOwned(string path, string name)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
            ReadInstallMarker(path) != name)
            throw new IOException($"This folder is not a recognised {name} installation.");
    }

    private static void RunSetup(string file, string name, bool removing)
    {
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(file)!
        };
        foreach (var arg in new[] { "/VERYSILENT", "/NORESTART", "/SUPPRESSMSGBOXES" })
            start.ArgumentList.Add(arg);
        using var setup = Process.Start(start) ?? throw new IOException($"Could not start setup for {name}.");
        setup.WaitForExit();
        if (setup.ExitCode != 0)
            throw new IOException($"{name} {(removing ? "removal" : "installation")} failed (code {setup.ExitCode}). Close {name} and retry.");
    }

    internal bool CanAutoUpdate(string name)
    {
        string? folder = InstalledFolder(name);
        if (folder == null || !HasInstallMarker(folder)) return false;
        var installed = VersionAt(folder, name);
        var available = PackageVersion(name);
        return installed != null && available != null && available > installed;
    }

    private void ExecuteVerifiedBundledInstaller(string name, Version expected)
    {
        string installerPath = Installer(name);
        string sigPath = installerPath + ".sig";
        string? sig = File.Exists(sigPath) ? File.ReadAllText(sigPath) : null;
        using var file = File.Open(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        GitHubUpdates.CheckIdentity(installerPath, name, expected);
        GitHubUpdates.VerifyReleaseTrust(installerPath, name, expected, sig);
        RunVerifiedSetup(installerPath, name);
    }

    internal void UpdateManaged(string name, bool manual = false)
    {
        if (!(manual ? CanUpdateManaged(name) : CanAutoUpdate(name))) return;
        string? folder = InstalledFolder(name);
        if (folder != null && HasInstallMarker(folder)) CheckOwned(folder, name);
        var expected = PackageVersion(name)!;
        ExecuteVerifiedBundledInstaller(name, expected);
        string? installed = InstalledFolder(name);
        if (installed == null || VersionAt(installed, name) != expected ||
            !File.Exists(Path.Combine(installed, "unins000.exe")) || !File.Exists(Link(name)))
            throw new IOException($"Windows could not confirm the {name} installation.");
    }

    internal void Install(string name)
    {
        var expected = PackageVersion(name) ?? throw new IOException($"No installer found for {name}.");
        ExecuteVerifiedBundledInstaller(name, expected);
        string? installed = InstalledFolder(name);
        if (installed == null || VersionAt(installed, name) != expected ||
            !File.Exists(Path.Combine(installed, "unins000.exe")) || !File.Exists(Link(name)))
            throw new IOException($"Windows could not confirm the {name} installation.");
    }

    internal void Remove(string name)
    {
        if (!Names.Contains(name)) throw new ArgumentException(nameof(name));
        string folder = InstalledFolder(name) ?? throw new IOException($"{name} is not installed.");
        if (HasInstallMarker(folder)) CheckOwned(folder, name);
        string exe = Path.Combine(folder, "unins000.exe");
        if (!File.Exists(exe))
            throw new IOException($"No Windows uninstaller found for {name}. Update it in Updates first or remove it from Settings → Apps.");
        if (name.Equals("KinPulse", StringComparison.OrdinalIgnoreCase))
            StopKinPulseSensorDaemon();
        RunSetup(exe, name, true);
        if (File.Exists(Path.Combine(folder, Exe(name))))
            throw new IOException($"Close {name} before removing it.");
    }
}
