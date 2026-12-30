using System.IO;
using System.Windows;
using System.Text.Json;

namespace KinBar.App.Services;

public static class UserInstall
{
    private const string AppName = "KinBar.App";

    public static bool IsWindowsInstall
    {
        get
        {
            string baseDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            if (File.Exists(Path.Combine(baseDir, ".corekin-install")) ||
                File.Exists(Path.Combine(baseDir, ".kinbridge-install")) ||
                File.Exists(Path.Combine(baseDir, ".standalone-install")))
                return true;
            string programsKinBar = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "KinBar") + Path.DirectorySeparatorChar;
            return baseDir.StartsWith(programsKinBar, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static string InstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "KinBar", typeof(App).Module.ModuleVersionId.ToString("N"));

    public static async Task InstallAsync(Action saveProfile)
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        string destination = InstallDirectory;
        await Task.Run(() => InstallPackage(AppContext.BaseDirectory, destination, programs,
            () => Application.Current.Dispatcher.Invoke(saveProfile)));
    }

    public static void InstallPackage(string source, string destination, string programs, Action saveProfile)
    {
        string shortcut = Path.Combine(programs, "KinBar.lnk");
        bool copied = Stage(source, destination);
        bool linked = false;
        try
        {
            Directory.CreateDirectory(programs);
            string exe = Path.Combine(destination, AppName + ".exe");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            dynamic link = shell.CreateShortcut(shortcut);
            if (File.Exists(shortcut))
            {
                if (!string.Equals((string)link.TargetPath, exe, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"A different shortcut already exists at {shortcut}. Rename it and retry.");
            }
            else
            {
                link.TargetPath = exe;
                link.WorkingDirectory = destination;
                link.Description = "KinBar";
                link.IconLocation = exe + ",0";
                link.Save();
                linked = true;
            }
            saveProfile();
            try
            {
                File.WriteAllText(Path.Combine(destination, ".standalone-install"), "KinBar");
            }
            catch { }
        }
        catch
        {
            if (linked) File.Delete(shortcut);
            if (copied) Directory.Delete(destination, true);
            throw;
        }
    }

    // Copy the framework-dependent package only, even when launched from Downloads.
    public static bool Stage(string source, string destination)
    {
        string[] required = [AppName + ".exe", AppName + ".deps.json", AppName + ".runtimeconfig.json", AppName + ".dll"];
        using var deps = JsonDocument.Parse(File.ReadAllText(Path.Combine(source, required[1])));
        var json = deps.RootElement;
        var target = json.GetProperty("targets").GetProperty(json.GetProperty("runtimeTarget").GetProperty("name").GetString()!);
        var files = new HashSet<string>(required, StringComparer.OrdinalIgnoreCase);
        foreach (var package in target.EnumerateObject())
            if (package.Value.TryGetProperty("runtime", out var runtime))
                foreach (var item in runtime.EnumerateObject())
                    files.Add(Path.GetFileName(item.Name));
        string runtimes = Path.Combine(source, "runtimes");
        if (Directory.Exists(runtimes))
            foreach (string file in Directory.EnumerateFiles(runtimes, "*", new EnumerationOptions
                { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }))
                files.Add(Path.GetRelativePath(source, file));

        if (Directory.Exists(destination))
        {
            foreach (string file in files)
            {
                var installed = new FileInfo(Path.Combine(destination, file));
                if (!installed.Exists || installed.Length != new FileInfo(Path.Combine(source, file)).Length)
                    throw new IOException($"Incomplete installation at {destination}. Move that folder and retry.");
            }
            return false;
        }

        string staging = destination + "-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            foreach (string file in files)
            {
                string output = Path.Combine(staging, file);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.Copy(Path.Combine(source, file), output);
            }
            Directory.Move(staging, destination);
            return true;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }
}
