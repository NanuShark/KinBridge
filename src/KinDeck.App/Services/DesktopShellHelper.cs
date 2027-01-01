using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace KinDeck.App.Services;

public sealed record ShellDropItem(
    string ParsingName,
    string DisplayName,
    string? DesktopClsid,
    bool IsVirtualShellItem);

/// <summary>
/// Shell IDList drag-drop parsing, virtual desktop icon (e.g. Recycle Bin) shortcut/hide/icon helpers,
/// fast SHChangeNotify desktop refresh notifications, and elevated Public Desktop batch moves.
/// </summary>
public static class DesktopShellHelper
{
    public const string RecycleBinClsid = "{645FF040-5081-101B-9F08-00AA002F954E}";
    public const string ThisPcClsid = "{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    public const string UsersFilesClsid = "{59031A47-3F72-44A7-89C5-5595FE6B30EE}";
    public const string NetworkClsid = "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}";
    public const string ControlPanelClsid = "{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}";

    private static readonly HashSet<string> DesktopSystemClsids = new(StringComparer.OrdinalIgnoreCase)
    {
        RecycleBinClsid,
        ThisPcClsid,
        UsersFilesClsid,
        NetworkClsid,
        ControlPanelClsid
    };

    private const uint SIGDN_NORMALDISPLAY = 0x00000000;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_PIDL = 0x000000008;

    private const uint SHCNE_CREATE = 0x00000002;
    private const uint SHCNE_DELETE = 0x00000004;
    private const uint SHCNE_MKDIR = 0x00000008;
    private const uint SHCNE_RMDIR = 0x00000010;
    private const uint SHCNE_UPDATEDIR = 0x00001000;
    private const uint SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;
    private const uint SHCNF_PATHW = 0x0005;
    private const uint SHCNF_FLUSHNOWAIT = 0x3000;

    private const uint WM_COMMAND = 0x0111;
    private const int ShellRefreshCommandId = 0x7103;
    private const uint STGM_READ = 0x00000000;

    private static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");

    private const string HideDesktopIconsNewStartPanel =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
    private const string HideDesktopIconsClassicStartMenu =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\ClassicStartMenu";

    private sealed record ElevatedMoveManifest(string DestDir, List<string> SourcePaths);

    public static bool IsVirtualShellPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string trimmed = path.Trim();
        return trimmed.StartsWith("shell:::{", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("::{", StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeShellPath(string parsingName)
    {
        string trimmed = (parsingName ?? string.Empty).Trim();
        if (trimmed.StartsWith("shell:::{", StringComparison.OrdinalIgnoreCase))
            return trimmed;
        if (trimmed.StartsWith("::{", StringComparison.OrdinalIgnoreCase))
            return "shell:" + trimmed;
        return trimmed;
    }

    private static string ToParseDisplayNameInput(string shellPath)
    {
        string trimmed = (shellPath ?? string.Empty).Trim();
        if (trimmed.StartsWith("shell:::{", StringComparison.OrdinalIgnoreCase))
            return trimmed["shell:".Length..];
        return trimmed;
    }

    public static string? ExtractClsidFromShellPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string trimmed = path.Trim();

        string candidate;
        if (trimmed.StartsWith("shell:::{", StringComparison.OrdinalIgnoreCase))
            candidate = trimmed["shell:::".Length..];
        else if (trimmed.StartsWith("::{", StringComparison.OrdinalIgnoreCase))
            candidate = trimmed["::".Length..];
        else
            return null;

        int close = candidate.IndexOf('}');
        if (close <= 0) return null;
        string guidText = candidate[..(close + 1)];
        if (!Guid.TryParse(guidText, out Guid parsed)) return null;

        string normalized = "{" + parsed.ToString("D").ToUpperInvariant() + "}";
        return DesktopSystemClsids.Contains(normalized) ? normalized : null;
    }

    public static bool HasShellIdListData(IDataObject data)
    {
        try
        {
            return data.GetDataPresent("Shell IDList Array");
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<ShellDropItem> ExtractShellIdListItems(IDataObject data)
    {
        var results = new List<ShellDropItem>();
        byte[]? raw = null;
        try
        {
            if (!data.GetDataPresent("Shell IDList Array"))
                return results;

            object? obj = data.GetData("Shell IDList Array");
            if (obj is MemoryStream ms)
                raw = ms.ToArray();
            else if (obj is Stream s)
            {
                using var copy = new MemoryStream();
                s.Position = 0;
                s.CopyTo(copy);
                raw = copy.ToArray();
            }
            else if (obj is byte[] bytes)
                raw = bytes;
        }
        catch
        {
            return results;
        }

        if (raw is null || raw.Length < 8)
            return results;

        uint cidl = BitConverter.ToUInt32(raw, 0);
        if (cidl == 0 || cidl > 1024)
            return results;

        int offsetsEnd = 4 + checked((int)((cidl + 1) * 4));
        if (offsetsEnd > raw.Length)
            return results;

        uint parentOffset = BitConverter.ToUInt32(raw, 4);
        if (!IsValidPidl(raw, parentOffset))
            return results;

        GCHandle pin = GCHandle.Alloc(raw, GCHandleType.Pinned);
        try
        {
            IntPtr basePtr = pin.AddrOfPinnedObject();
            IntPtr parentPidl = IntPtr.Add(basePtr, (int)parentOffset);

            for (uint i = 1; i <= cidl; i++)
            {
                uint childOffset = BitConverter.ToUInt32(raw, 4 + (int)(i * 4));
                if (!IsValidPidl(raw, childOffset)) continue;

                IntPtr childPidl = IntPtr.Add(basePtr, (int)childOffset);
                IntPtr combined = ILCombine(parentPidl, childPidl);
                if (combined == IntPtr.Zero) continue;

                try
                {
                    string? parsing = GetNameFromPidl(combined, SIGDN_DESKTOPABSOLUTEPARSING);
                    if (string.IsNullOrWhiteSpace(parsing)) continue;

                    string display = GetNameFromPidl(combined, SIGDN_NORMALDISPLAY) ?? parsing;
                    bool isVirtual = IsVirtualShellPath(parsing);
                    string? clsid = isVirtual ? ExtractClsidFromShellPath(parsing) : null;
                    results.Add(new ShellDropItem(parsing, display, clsid, isVirtual));
                }
                finally
                {
                    ILFree(combined);
                }
            }
        }
        catch { }
        finally
        {
            pin.Free();
        }

        return results;
    }

    public static bool IsValidPidl(byte[] raw, uint offset)
    {
        if (raw is null || offset >= (uint)raw.Length) return false;
        int pos = (int)offset;
        int limit = raw.Length;
        while (pos + 2 <= limit)
        {
            ushort cb = BitConverter.ToUInt16(raw, pos);
            if (cb == 0) return true;
            if (cb < 2 || pos + cb > limit) return false;
            pos += cb;
        }
        return false;
    }

    public static string? TryExtractDesktopClsid(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        string? direct = ExtractClsidFromShellPath(path);
        if (direct is not null) return direct;

        if (!string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(path))
        {
            return null;
        }

        object? linkObj = null;
        IntPtr pidl = IntPtr.Zero;
        try
        {
            Type? type = Type.GetTypeFromCLSID(CLSID_ShellLink);
            if (type is null) return null;
            linkObj = Activator.CreateInstance(type);
            if (linkObj is not IPersistFile persistFile || linkObj is not IShellLinkW shellLink)
                return null;

            if (persistFile.Load(path, STGM_READ) != 0)
                return null;

            if (shellLink.GetIDList(out pidl) != 0 || pidl == IntPtr.Zero)
                return null;

            string? parsing = GetNameFromPidl(pidl, SIGDN_DESKTOPABSOLUTEPARSING);
            return ExtractClsidFromShellPath(parsing);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pidl != IntPtr.Zero) ILFree(pidl);
            ReleaseCom(linkObj);
        }
    }

    public static bool TryCreateShellShortcut(string shellPath, string destDir, string displayName, out string lnkPath)
    {
        lnkPath = string.Empty;
        if (string.IsNullOrWhiteSpace(shellPath) || string.IsNullOrWhiteSpace(destDir))
            return false;

        string parseInput = ToParseDisplayNameInput(shellPath);
        IntPtr pidl = IntPtr.Zero;
        object? linkObj = null;
        try
        {
            Directory.CreateDirectory(destDir);
            int hr = SHParseDisplayName(parseInput, IntPtr.Zero, out pidl, 0, out _);
            if (hr != 0 || pidl == IntPtr.Zero)
                return false;

            Type? type = Type.GetTypeFromCLSID(CLSID_ShellLink);
            if (type is null) return false;
            linkObj = Activator.CreateInstance(type);
            if (linkObj is not IShellLinkW shellLink || linkObj is not IPersistFile persistFile)
                return false;

            if (shellLink.SetIDList(pidl) != 0)
                return false;

            string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(displayName) ? "System Item" : displayName);
            string target = GetUniqueLnkPath(destDir, safeName);
            if (persistFile.Save(target, true) != 0)
                return false;

            lnkPath = target;
            NotifyFileCreated(target, isDirectory: false);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pidl != IntPtr.Zero) ILFree(pidl);
            ReleaseCom(linkObj);
        }
    }

    public static BitmapSource? ExtractShellItemIcon(string shellPath)
    {
        if (string.IsNullOrWhiteSpace(shellPath)) return null;
        string parseInput = ToParseDisplayNameInput(shellPath);
        IntPtr pidl = IntPtr.Zero;
        try
        {
            if (SHParseDisplayName(parseInput, IntPtr.Zero, out pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
                return null;

            var shfi = new SHFILEINFO();
            uint size = (uint)Marshal.SizeOf<SHFILEINFO>();
            IntPtr ok = SHGetFileInfoPidl(pidl, 0, ref shfi, size, SHGFI_PIDL | SHGFI_ICON | SHGFI_LARGEICON);
            if (ok == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
                return null;

            try
            {
                var bmp = Imaging.CreateBitmapSourceFromHIcon(
                    shfi.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                return bmp;
            }
            finally
            {
                DestroyIcon(shfi.hIcon);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pidl != IntPtr.Zero) ILFree(pidl);
        }
    }

    public static bool SetDesktopSystemIconHidden(string clsid, bool hidden)
    {
        if (string.IsNullOrWhiteSpace(clsid) || !DesktopSystemClsids.Contains(clsid))
            return false;

        int val = hidden ? 1 : 0;
        bool updated = false;
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(HideDesktopIconsNewStartPanel))
            {
                key?.SetValue(clsid, val, RegistryValueKind.DWord);
                updated = key is not null;
            }

            using (var classic = Registry.CurrentUser.OpenSubKey(HideDesktopIconsClassicStartMenu, writable: true))
            {
                classic?.SetValue(clsid, val, RegistryValueKind.DWord);
            }
        }
        catch
        {
            return false;
        }

        if (updated)
            RefreshDesktopShellView();

        return updated;
    }

    public static void RefreshDesktopShellView()
    {
        try
        {
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST | SHCNF_FLUSHNOWAIT, IntPtr.Zero, IntPtr.Zero);
            NotifyDirectoryUpdated(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            IntPtr defView = FindShellDefView();
            if (defView != IntPtr.Zero)
                PostMessage(defView, WM_COMMAND, new IntPtr(ShellRefreshCommandId), IntPtr.Zero);
        }
        catch { }
    }

    public static void NotifyFileMoved(string oldPath, string newPath, bool isDirectory)
    {
        try
        {
            SHChangeNotify(isDirectory ? SHCNE_RMDIR : SHCNE_DELETE, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, oldPath, null);
            SHChangeNotify(isDirectory ? SHCNE_MKDIR : SHCNE_CREATE, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, newPath, null);
            NotifyDirectoryUpdated(Path.GetDirectoryName(oldPath));
            NotifyDirectoryUpdated(Path.GetDirectoryName(newPath));
        }
        catch { }
    }

    public static void NotifyFileCreated(string path, bool isDirectory)
    {
        try
        {
            SHChangeNotify(isDirectory ? SHCNE_MKDIR : SHCNE_CREATE, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, path, null);
            NotifyDirectoryUpdated(Path.GetDirectoryName(path));
        }
        catch { }
    }

    public static void NotifyFileDeleted(string path, bool isDirectory)
    {
        try
        {
            SHChangeNotify(isDirectory ? SHCNE_RMDIR : SHCNE_DELETE, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, path, null);
            NotifyDirectoryUpdated(Path.GetDirectoryName(path));
        }
        catch { }
    }

    public static void NotifyDirectoryUpdated(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return;
        try
        {
            SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, dirPath, null);
        }
        catch { }
    }

    public static void SchedulePostDropDesktopRefresh(Dispatcher dispatcher, IEnumerable<string> sourceDirs)
    {
        var dirs = sourceDirs
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (dirs.Length == 0) return;

        foreach (string dir in dirs)
            NotifyDirectoryUpdated(dir);

        bool touchedDesktop = dirs.Any(IsDesktopDirectory);

        _ = Task.Run(async () =>
        {
            await Task.Delay(120).ConfigureAwait(false);
            foreach (string dir in dirs)
                NotifyDirectoryUpdated(dir);

            if (touchedDesktop)
            {
                await dispatcher.InvokeAsync(() =>
                {
                    IntPtr defView = FindShellDefView();
                    if (defView != IntPtr.Zero)
                        PostMessage(defView, WM_COMMAND, new IntPtr(ShellRefreshCommandId), IntPtr.Zero);
                });
            }
        });
    }

    public static bool TryElevatedMovePublicDesktopFiles(
        IReadOnlyList<string> publicDesktopPaths,
        string destDir,
        out Dictionary<string, string> movedMap)
    {
        movedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (publicDesktopPaths.Count == 0 || string.IsNullOrWhiteSpace(destDir))
            return false;

        string? selfPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(selfPath) ||
            !string.Equals(Path.GetFileName(selfPath), "KinDeck.App.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(selfPath))
        {
            return false;
        }

        string tempId = Guid.NewGuid().ToString("N");
        string manifestPath = Path.Combine(Path.GetTempPath(), $"kindeck-move-{tempId}.json");
        string resultPath = Path.Combine(Path.GetTempPath(), $"kindeck-move-{tempId}.out");

        try
        {
            Directory.CreateDirectory(destDir);
            var manifest = new ElevatedMoveManifest(destDir, publicDesktopPaths.ToList());
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest), Encoding.UTF8);

            var psi = new ProcessStartInfo(selfPath)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            psi.ArgumentList.Add("--elevated-move");
            psi.ArgumentList.Add(manifestPath);
            psi.ArgumentList.Add(resultPath);
            using var helper = Process.Start(psi);
            if (helper is null) return false;
            if (!helper.WaitForExit(30000)) return false;

            if (File.Exists(resultPath))
            {
                foreach (string line in File.ReadAllLines(resultPath, Encoding.UTF8))
                {
                    int sep = line.IndexOf('|');
                    if (sep <= 0 || sep >= line.Length - 1) continue;
                    string src = line[..sep];
                    string dst = line[(sep + 1)..];
                    if (!string.IsNullOrWhiteSpace(src) && !string.IsNullOrWhiteSpace(dst))
                        movedMap[Path.GetFullPath(src)] = dst;
                }
            }

            return movedMap.Count > 0;
        }
        catch (Win32Exception)
        {
            // UAC cancelled (1223) or blocked.
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (File.Exists(manifestPath)) File.Delete(manifestPath); } catch { }
            try { if (File.Exists(resultPath)) File.Delete(resultPath); } catch { }
        }
    }

    public static bool IsAllowedElevatedResultPath(string resultPath)
    {
        try
        {
            string tempRoot = Path.GetFullPath(Path.GetTempPath())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullResult = Path.GetFullPath(resultPath);
            string? dir = Path.GetDirectoryName(fullResult)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string file = Path.GetFileName(fullResult);
            if (!string.Equals(dir, tempRoot, StringComparison.OrdinalIgnoreCase)) return false;
            if (!file.StartsWith("kindeck-move-", StringComparison.OrdinalIgnoreCase) ||
                !file.EndsWith(".out", StringComparison.OrdinalIgnoreCase)) return false;
            if (Directory.Exists(tempRoot) && File.GetAttributes(tempRoot).HasFlag(FileAttributes.ReparsePoint))
                return false;
            if (File.Exists(fullResult) && File.GetAttributes(fullResult).HasFlag(FileAttributes.ReparsePoint))
                return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static int RunElevatedMove(string[] args)
    {
        // Expected: --elevated-move <manifestPath> <resultPath>
        if (args.Length < 3) return 2;
        string manifestPath = args[1];
        string resultPath = args[2];
        if (!File.Exists(manifestPath) || !IsAllowedElevatedResultPath(resultPath)) return 2;

        try
        {
            var manifest = JsonSerializer.Deserialize<ElevatedMoveManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.DestDir) || manifest.SourcePaths is null)
                return 2;

            string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string managedRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CoreKin", "KinDeck", "Fences")
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            string fullDestDir = Path.GetFullPath(manifest.DestDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            bool destAllowed = fullDestDir.StartsWith(managedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                               IsDesktopDirectory(fullDestDir) ||
                               IsCoreKinManagedFenceFolder(fullDestDir);
            if (!destAllowed) return 2;

            Directory.CreateDirectory(fullDestDir);
            if (File.GetAttributes(fullDestDir).HasFlag(FileAttributes.ReparsePoint))
                return 2;

            var lines = new List<string>();

            foreach (string rawSrc in manifest.SourcePaths)
            {
                if (string.IsNullOrWhiteSpace(rawSrc)) continue;
                string fullSrc = Path.GetFullPath(rawSrc);
                string? srcDir = Path.GetDirectoryName(fullSrc)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(srcDir, commonDesktop, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool isFile = File.Exists(fullSrc);
                bool isDir = !isFile && Directory.Exists(fullSrc);
                if (!isFile && !isDir) continue;

                try
                {
                    if (isFile)
                    {
                        string dest = GetUniquePath(fullDestDir, Path.GetFileName(fullSrc));
                        File.Move(fullSrc, dest);
                        NotifyFileMoved(fullSrc, dest, isDirectory: false);
                        lines.Add($"{fullSrc}|{dest}");
                    }
                    else
                    {
                        string name = Path.GetFileName(fullSrc.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        string dest = GetUniquePath(fullDestDir, name, isDirectory: true);
                        MoveDirectorySafe(fullSrc, dest);
                        NotifyFileMoved(fullSrc, dest, isDirectory: true);
                        lines.Add($"{fullSrc}|{dest}");
                    }
                }
                catch { }
            }

            File.WriteAllLines(resultPath, lines, Encoding.UTF8);
            return lines.Count > 0 ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }

    private static bool IsCoreKinManagedFenceFolder(string fullDestDir)
    {
        // Supports Over-The-Shoulder UAC where Admin's %LOCALAPPDATA% differs from the standard user's pre-created folder.
        try
        {
            if (!Directory.Exists(fullDestDir)) return false;
            string parent = Path.GetFileName(Path.GetDirectoryName(fullDestDir) ?? "");
            string grandParent = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(fullDestDir) ?? "") ?? "");
            string greatGrandParent = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(fullDestDir) ?? "") ?? "") ?? "");
            return string.Equals(parent, "Fences", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(grandParent, "KinDeck", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(greatGrandParent, "CoreKin", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void MoveDirectorySafe(string srcDir, string destDir)
    {
        try
        {
            Directory.Move(srcDir, destDir);
        }
        catch (IOException)
        {
            CopyDirectoryRecursive(srcDir, destDir);
            Directory.Delete(srcDir, recursive: true);
        }
    }

    private static void CopyDirectoryRecursive(string srcDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.EnumerateFiles(srcDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: false);
        foreach (string sub in Directory.EnumerateDirectories(srcDir))
            CopyDirectoryRecursive(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }

    private static bool IsDesktopDirectory(string dir)
    {
        try
        {
            string normalized = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string profileDesktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop")
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            return string.Equals(normalized, userDesktop, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, profileDesktop, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, commonDesktop, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static IntPtr FindShellDefView()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
        {
            IntPtr view = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view != IntPtr.Zero) return view;
        }

        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            IntPtr view = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view != IntPtr.Zero)
            {
                found = view;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string? GetNameFromPidl(IntPtr pidl, uint sigdn)
    {
        if (SHGetNameFromIDList(pidl, sigdn, out IntPtr pName) != 0 || pName == IntPtr.Zero)
            return null;
        try
        {
            return Marshal.PtrToStringUni(pName);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pName);
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        string clean = sb.ToString().Trim(' ', '.');
        return string.IsNullOrWhiteSpace(clean) ? "System Item" : clean;
    }

    private static string GetUniqueLnkPath(string dir, string baseName)
    {
        string candidate = Path.Combine(dir, baseName + ".lnk");
        if (!File.Exists(candidate)) return candidate;
        for (int i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(dir, $"{baseName} ({i}).lnk");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{baseName}-{Guid.NewGuid():N}.lnk");
    }

    private static string GetUniquePath(string destDir, string name, bool isDirectory = false)
    {
        string candidate = Path.Combine(destDir, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        string stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        string ext = isDirectory ? string.Empty : Path.GetExtension(name);
        for (int i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(destDir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(destDir, $"{stem}-{Guid.NewGuid():N}{ext}");
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            try { Marshal.FinalReleaseComObject(obj); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        [PreserveSig] int GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        [PreserveSig] int Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        [PreserveSig] int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        [PreserveSig] int GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        [PreserveSig] int GetIDList(out IntPtr ppidl);
        [PreserveSig] int SetIDList(IntPtr pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        [PreserveSig] int GetHotkey(out short pwHotkey);
        [PreserveSig] int SetHotkey(short wHotkey);
        [PreserveSig] int GetShowCmd(out int piShowCmd);
        [PreserveSig] int SetShowCmd(int iShowCmd);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        [PreserveSig] int Resolve(IntPtr hwnd, uint fFlags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("shell32.dll")]
    private static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdnName, out IntPtr ppszName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszName,
        IntPtr pbc,
        out IntPtr ppidl,
        uint sfgaoIn,
        out uint psfgaoOut);

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfoPidl(IntPtr pidl, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, string? dwItem1, string? dwItem2);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
