using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.ApplicationModel;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

/// <summary>
/// Reads the user's real Windows pinned taskbar shortcuts (.lnk) from the documented shell folder.
/// Works for both classic Win32 apps and Store/UWP apps (launching the .lnk directly when needed).
/// </summary>
public static class WindowsTaskbarImportService
{
    public static string TaskBarPinnedFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft",
        "Internet Explorer",
        "Quick Launch",
        "User Pinned",
        "TaskBar");

    private static byte[]? ReadFavorites() => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband", "Favorites", null) as byte[];

    // Check cheap metadata in the background. Only resolve shell links after a change.
    public static (string Stamp, List<PinnedAppEntry>? Pins) CheckForChanges(string? previous)
    {
        byte[]? favorites = ReadFavorites();
        string folder = TaskBarPinnedFolder;
        var files = Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles("*.lnk") : [];
        string stamp = (favorites == null ? "-" : Convert.ToBase64String(favorites)) + "|" +
            string.Join("|", files.OrderBy(f => f.Name).Select(f => $"{f.Name}:{f.LastWriteTimeUtc.Ticks}"));
        if (stamp == previous) return (stamp, null);
        var pins = ImportPinnedApps();
        // Avoid wiping the last good layout during an Explorer restart or an incomplete read.
        if (pins.Count == 0 && favorites is not { Length: <= 4 }) return (stamp, null);
        return (stamp, pins);
    }

    public static bool ApplyWindowsPins(KinBarConfig config, List<PinnedAppEntry> pins)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var order = pins.Select(p => p.LaunchTarget).ToList();
        var previous = config.WindowsPinOrder;
        var existing = config.PinnedApps;
        if (previous != null && previous.SequenceEqual(order, comparer))
        {
            // Keep KinBar-only moves and unpins, but refresh changed shortcut metadata.
            bool changed = false;
            for (int i = 0; i < existing.Count; i++)
            {
                var old = existing[i];
                var pin = pins.Find(p => comparer.Equals(p.LaunchTarget, old.LaunchTarget));
                if (pin == null || (old.DisplayName, old.ExecutablePath, old.Arguments) ==
                    (pin.DisplayName, pin.ExecutablePath, pin.Arguments)) continue;
                existing[i] = pin;
                changed = true;
            }
            return changed;
        }

        var oldTargets = new HashSet<string>(previous ?? [], comparer);
        var visible = existing.Select(p => p.LaunchTarget).ToHashSet(comparer);
        var merged = pins.Where(p => !oldTargets.Contains(p.LaunchTarget) || visible.Contains(p.LaunchTarget)).ToList();
        if (config.HasImportedWindowsTaskbar)
            merged.AddRange(existing.Where(p => !oldTargets.Contains(p.LaunchTarget) && !order.Contains(p.LaunchTarget, comparer)));
        config.PinnedApps = merged;
        config.WindowsPinOrder = order;
        config.HasImportedWindowsTaskbar = true;
        return true;
    }

    public static List<PinnedAppEntry> ImportPinnedApps()
    {
        var results = new List<PinnedAppEntry>();
        string folder = TaskBarPinnedFolder;
        string[] shortcuts;
        try { shortcuts = Directory.GetFiles(folder, "*.lnk"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { shortcuts = []; }

        Array.Sort(shortcuts, StringComparer.OrdinalIgnoreCase);

        foreach (string lnkPath in shortcuts)
        {
            string displayName = Path.GetFileNameWithoutExtension(lnkPath).Trim();
            if (string.IsNullOrWhiteSpace(displayName))
            {
                continue;
            }

            (string targetPath, string args) = ResolveShortcutTarget(lnkPath);

            // Deduplicate by shortcut name or resolved exe path
            bool duplicate = results.Any(r =>
                string.Equals(r.ShortcutPath, lnkPath, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(targetPath) &&
                 string.Equals(r.ExecutablePath, targetPath, StringComparison.OrdinalIgnoreCase) &&
                 string.IsNullOrWhiteSpace(r.Arguments) &&
                 string.IsNullOrWhiteSpace(args)));

            if (duplicate)
            {
                continue;
            }

            results.Add(new PinnedAppEntry
            {
                DisplayName = displayName,
                ExecutablePath = !string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath) ? targetPath : string.Empty,
                ShortcutPath = lnkPath,
                Arguments = string.IsNullOrWhiteSpace(args) ? null : args
            });
        }

        try
        {
            if (ReadFavorites() is byte[] data)
                return OrderPins(results, data, ResolvePackage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return results;
    }

    // Explorer's binary format varies. Only use known shortcuts and validated app IDs,
    // never execute arbitrary paths embedded in the registry.
    internal static List<PinnedAppEntry> OrderPins(List<PinnedAppEntry> shortcuts, byte[] data,
        Func<string, string?> resolveName)
    {
        var ordered = shortcuts.Select(pin => (
            Index: string.IsNullOrEmpty(pin.ShortcutPath) ? -1 :
                data.AsSpan().IndexOf(Encoding.Unicode.GetBytes(Path.GetFileName(pin.ShortcutPath) + "\0")),
            Pin: pin)).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int offset = 0; offset < 2 && offset < data.Length; offset++)
        {
            string decoded = Encoding.Unicode.GetString(data, offset, data.Length - offset);
            foreach (Match match in Regex.Matches(decoded, @"[A-Za-z0-9.-]{1,50}_[A-Za-z0-9]{13}![A-Za-z0-9.-]{1,64}(?=\x00)"))
            {
                string id = match.Value;
                if (!seen.Add(id) || resolveName(id) is not { Length: > 0 } name) continue;
                ordered.Add((offset + 2 * match.Index, new PinnedAppEntry
                {
                    DisplayName = name,
                    ExecutablePath = @"shell:AppsFolder\" + id
                }));
            }
        }
        return ordered.OrderBy(x => x.Index < 0 ? int.MaxValue : x.Index).Select(x => x.Pin).ToList();
    }

    private static string? ResolvePackage(string id)
    {
        try { return AppInfo.GetFromAppUserModelId(id)?.DisplayInfo.DisplayName; }
        catch (Exception) { return null; } // Removed or inaccessible package.
    }

    public static (string TargetPath, string Arguments) ResolveShortcutTarget(string shortcutPath)
    {
        try
        {
            Type? shellLinkType = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"));
            if (shellLinkType is null)
            {
                return (string.Empty, string.Empty);
            }

            object instance = Activator.CreateInstance(shellLinkType)!;
            try
            {
                if (instance is not IPersistFile persistFile || instance is not IShellLinkW shellLink)
                {
                    return (string.Empty, string.Empty);
                }

                persistFile.Load(shortcutPath, 0); // STGM_READ

                var targetSb = new StringBuilder(1024);
                shellLink.GetPath(targetSb, targetSb.Capacity, IntPtr.Zero, 0);

                var argsSb = new StringBuilder(1024);
                shellLink.GetArguments(argsSb, argsSb.Capacity);

                // Explorer's shell namespace shortcut often has no filesystem target.
                string target = targetSb.ToString().Trim();
                if (string.IsNullOrEmpty(target) && ShellAppIdentity.Read(instance) == "Microsoft.Windows.Explorer")
                    target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                return (target, argsSb.ToString().Trim());
            }
            finally
            {
                Marshal.FinalReleaseComObject(instance);
            }
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
