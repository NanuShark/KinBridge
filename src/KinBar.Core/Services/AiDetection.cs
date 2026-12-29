using System.Diagnostics;
using System.IO;

namespace KinBar.Core.Services;

public sealed record AiTool(string Name, bool Running);

public static class AiDetection
{
    private static readonly (string Name, string Command, string Extension)[] Catalog =
    [
        ("Codex", "codex", "openai.chatgpt-"),
        ("Claude Code", "claude", "anthropic.claude-code-"),
        ("GitHub Copilot", "copilot", "github.copilot-"),
        ("Antigravity", "antigravity", "google.google-antigravity-"),
        ("Cursor", "cursor", ""),
        ("Gemini CLI", "gemini", ""),
        ("OpenRouter", "openrouter", "")
    ];

    // Check conversation files, not the quota CLI's process or its diagnostic logs.
    public static HashSet<string> RecentSessions(DateTime since)
    {
        var home = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
        var recent = new HashSet<string>();
        void Check(string name, string directory, string pattern)
        {
            try
            {
                if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, pattern)
                    .Any(path => File.GetLastWriteTimeUtc(path) >= since)) recent.Add(name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var codex = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(home, ".codex");
        foreach (var date in new[] { DateTime.UtcNow, DateTime.UtcNow.AddDays(-1) })
            Check("Codex", Path.Combine(codex, "sessions", date.ToString("yyyy/MM/dd",
                System.Globalization.CultureInfo.InvariantCulture)), "*.jsonl");
        foreach (var folder in new[] { "antigravity", "antigravity-cli" })
            Check("Antigravity", Path.Combine(home, ".gemini", folder, "conversations"), "*.db*");
        var sessions = Path.Combine(home, ".copilot", "session-state");
        try
        {
            if (Directory.Exists(sessions))
                foreach (var folder in Directory.EnumerateDirectories(sessions))
                    Check("GitHub Copilot", folder, "events.jsonl");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return recent;
    }

    public static string? ForegroundTool()
    {
        try
        {
            Interop.NativeMethods.GetWindowThreadProcessId(Interop.NativeMethods.GetForegroundWindow(), out var pid);
            if (pid == 0) return null;
            using var process = Process.GetProcessById((int)pid);
            return Catalog.FirstOrDefault(t => t.Command.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase)).Name;
        }
        catch (Exception e) when (e is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    public static AiTool[] Scan()
    {
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try { running.Add(process.ProcessName); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        var home = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
            .Append(Path.Combine(home, ".local", "bin")).Append(Path.Combine(home, "AppData", "Roaming", "npm"))
            .Select(x => x.Trim().Trim('"')).Where(x => Path.IsPathFullyQualified(x) && !x.StartsWith(@"\\")).ToArray();
        var extensions = new List<string>();
        var shortcuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var folder = Path.Combine(home, ".vscode", "extensions");
            if (Directory.Exists(folder))
                extensions.AddRange(Directory.EnumerateDirectories(folder).Select(x => Path.GetFileName(x)));
            foreach (var kind in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                var root = Environment.GetFolderPath(kind);
                if (Directory.Exists(root))
                    foreach (var file in Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions
                        { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                        shortcuts.Add(Path.GetFileNameWithoutExtension(file));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        var found = new List<AiTool>();
        foreach (var (name, command, extension) in Catalog)
        {
            bool active = running.Contains(command) || running.Contains(name);
            if ((name == "Antigravity" && File.Exists(ProviderQuotas.AgyPath)) ||
                active || shortcuts.Contains(name) || shortcuts.Contains(command) ||
                (extension.Length > 0 && extensions.Any(x => x.StartsWith(extension, StringComparison.OrdinalIgnoreCase))) ||
                File.Exists(Path.Combine(local, "Programs", name, command + ".exe")) ||
                paths.Any(folder => File.Exists(Path.Combine(folder, command + ".exe")) ||
                                    File.Exists(Path.Combine(folder, command + ".cmd"))))
                found.Add(new(name, active));
        }
        return found.ToArray();
    }
}
