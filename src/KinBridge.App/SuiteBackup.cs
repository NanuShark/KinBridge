using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace KinBridge.Manager;

internal sealed record BackupResult(int FileCount, long TotalBytes);
internal sealed record RestoreResult(int FileCount, IReadOnlyList<string> Apps);

internal static class SuiteBackup
{
    internal const string ManifestName = "kinbridge-backup.json";
    private const int SchemaVersion = 1;
    private const long MaxEntryBytes = 10L * 1024 * 1024;
    private const long MaxTotalRestoreBytes = 50L * 1024 * 1024;

    private static readonly HashSet<string> ExcludedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "WebView",
        "EBWebView",
        "Updates",
        "peers",
        "Cache",
        "Temp"
    };

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json",
        ".txt",
        ".xml",
        ".css",
        ".png",
        ".jpg",
        ".jpeg",
        ".webp",
        ".ico"
    };

    private static readonly HashSet<string> AllowedTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "KinBar",
        "KinDeck",
        "KinPulse",
        "KinBridge"
    };

    private static readonly HashSet<string> AllowedRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "theme.json",
        "power.json"
    };

    private sealed record BackupManifest(
        int SchemaVersion,
        DateTimeOffset CreatedUtc,
        string KinBridgeVersion,
        int FileCount);

    internal static BackupResult Create(string coreKinRoot, string zipPath, string kinBridgeVersion)
    {
        if (string.IsNullOrWhiteSpace(coreKinRoot))
            throw new ArgumentException("Backup root directory is required.", nameof(coreKinRoot));
        if (string.IsNullOrWhiteSpace(zipPath))
            throw new ArgumentException("Backup destination path is required.", nameof(zipPath));

        string fullRoot = Path.GetFullPath(coreKinRoot);
        string? outDir = Path.GetDirectoryName(Path.GetFullPath(zipPath));
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        string tempZip = $"{zipPath}.{Guid.NewGuid():N}.tmp";
        int fileCount = 0;
        long totalBytes = 0;

        try
        {
            using (var stream = new FileStream(tempZip, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                if (Directory.Exists(fullRoot))
                {
                    foreach (var (fullPath, relPath, size) in EnumerateEligibleFiles(fullRoot, fullRoot))
                    {
                        var entry = archive.CreateEntry(relPath, CompressionLevel.Optimal);
                        using var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var output = entry.Open();
                        input.CopyTo(output);
                        fileCount++;
                        totalBytes += size;
                    }
                }

                var manifest = new BackupManifest(SchemaVersion, DateTimeOffset.UtcNow, kinBridgeVersion, fileCount);
                var manifestEntry = archive.CreateEntry(ManifestName, CompressionLevel.Optimal);
                using var manifestStream = manifestEntry.Open();
                JsonSerializer.Serialize(manifestStream, manifest, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = true
                });
            }

            File.Move(tempZip, zipPath, overwrite: true);
            return new BackupResult(fileCount, totalBytes);
        }
        catch
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            throw;
        }
    }

    internal static RestoreResult Restore(string zipPath, string coreKinRoot)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new FileNotFoundException("Backup archive not found.", zipPath);
        if (string.IsNullOrWhiteSpace(coreKinRoot))
            throw new ArgumentException("Restore root directory is required.", nameof(coreKinRoot));

        string fullRoot = Path.GetFullPath(coreKinRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullRootWithSep = fullRoot + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);

        // Validate manifest before touching disk.
        var manifestEntry = archive.GetEntry(ManifestName)
            ?? throw new InvalidDataException("Not a valid KinBridge backup archive (missing manifest).");
        if (manifestEntry.Length > 1024 * 1024)
            throw new InvalidDataException("Backup manifest exceeds the maximum allowed size.");

        BackupManifest? manifest;
        using (var ms = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(ms, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        if (manifest is null || manifest.SchemaVersion != SchemaVersion)
            throw new InvalidDataException("Not a valid KinBridge backup archive (unsupported version).");

        // Pass 1: Strict validation of every entry before writing anything.
        EnsureNoReparsePointChain(fullRoot, fullRoot);

        var pending = new List<(ZipArchiveEntry Entry, string RelPath, string DestPath, string? AppFolder)>();
        long declaredTotal = 0;

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) &&
                (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
            {
                continue;
            }

            if (string.Equals(entry.FullName, ManifestName, StringComparison.OrdinalIgnoreCase))
                continue;

            string normalized = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(normalized) ||
                normalized.StartsWith('/') ||
                Path.IsPathRooted(normalized) ||
                normalized.Contains(':'))
            {
                throw new InvalidDataException("Backup archive contains an unsafe path.");
            }

            string[] segments = normalized.Split('/', StringSplitOptions.None);
            if (segments.Any(s => s is "" or "." or ".." || ExcludedDirs.Contains(s)))
                throw new InvalidDataException("Backup archive contains an invalid or excluded path.");

            if (segments.Any(s => s.EndsWith('.') || s.EndsWith(' ')))
                throw new InvalidDataException("Backup archive contains an unsafe filename.");

            if (segments.Length == 1)
            {
                if (!AllowedRootFiles.Contains(segments[0]))
                    throw new InvalidDataException("Backup archive contains an unexpected root file.");
            }
            else if (!AllowedTopDirs.Contains(segments[0]))
            {
                throw new InvalidDataException("Backup archive contains an unexpected top-level folder.");
            }

            if (entry.Length < 0 || entry.Length > MaxEntryBytes)
                throw new InvalidDataException("Backup archive contains an oversized entry.");

            declaredTotal += entry.Length;
            if (declaredTotal > MaxTotalRestoreBytes)
                throw new InvalidDataException("Backup archive exceeds the maximum allowed restore size.");

            string relPath = Path.Combine(segments);
            string dest = Path.GetFullPath(Path.Combine(fullRoot, relPath));
            if (!dest.StartsWith(fullRootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Backup archive contains an unsafe destination path.");

            // Validate extension AFTER Path.GetFullPath normalization (blocks trailing-dot bypasses).
            string ext = Path.GetExtension(dest);
            if (!AllowedExtensions.Contains(ext))
                throw new InvalidDataException("Backup archive contains a disallowed file type.");

            EnsureNoReparsePointChain(fullRoot, dest);

            string? appFolder = segments.Length > 1 ? segments[0] : null;
            pending.Add((entry, relPath, dest, appFolder));
        }

        // Pass 2: Extract all entries into an isolated staging directory with byte-count enforcement.
        string stageRoot = $"{fullRoot}.restore-stage-{Guid.NewGuid():N}";
        string backupRoot = $"{fullRoot}.restore-bak-{Guid.NewGuid():N}";
        var swapped = new List<(string DestPath, string? BackupPath)>();
        var apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long copiedTotal = 0;
        byte[] buffer = new byte[81920];

        try
        {
            Directory.CreateDirectory(stageRoot);
            var stagedFiles = new List<(string StagePath, string RelPath, string DestPath, string? AppFolder)>();

            foreach (var (entry, relPath, destPath, appFolder) in pending)
            {
                string stagePath = Path.Combine(stageRoot, relPath);
                string? stageDir = Path.GetDirectoryName(stagePath);
                if (!string.IsNullOrEmpty(stageDir))
                    Directory.CreateDirectory(stageDir);

                long entryCopied = 0;
                using (var input = entry.Open())
                using (var output = new FileStream(stagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        entryCopied += read;
                        copiedTotal += read;
                        if (entryCopied > MaxEntryBytes || copiedTotal > MaxTotalRestoreBytes)
                            throw new InvalidDataException("Backup archive exceeds the maximum allowed restore size.");
                        output.Write(buffer, 0, read);
                    }
                }
                stagedFiles.Add((stagePath, relPath, destPath, appFolder));
            }

            // Pass 3: Swap staged files into place with full rollback if any file write fails.
            Directory.CreateDirectory(fullRoot);
            Directory.CreateDirectory(backupRoot);

            try
            {
                foreach (var (stagePath, relPath, destPath, appFolder) in stagedFiles)
                {
                    EnsureNoReparsePointChain(fullRoot, destPath);
                    string? destDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(destDir))
                        Directory.CreateDirectory(destDir);

                    string? bakPath = null;
                    if (File.Exists(destPath))
                    {
                        bakPath = Path.Combine(backupRoot, relPath);
                        string? bakDir = Path.GetDirectoryName(bakPath);
                        if (!string.IsNullOrEmpty(bakDir))
                            Directory.CreateDirectory(bakDir);
                        File.Copy(destPath, bakPath, overwrite: true);
                    }

                    File.Move(stagePath, destPath, overwrite: true);
                    swapped.Add((destPath, bakPath));
                    if (!string.IsNullOrEmpty(appFolder))
                        apps.Add(appFolder);
                }
            }
            catch
            {
                for (int i = swapped.Count - 1; i >= 0; i--)
                {
                    var (destPath, bakPath) = swapped[i];
                    try
                    {
                        if (bakPath is not null && File.Exists(bakPath))
                            File.Move(bakPath, destPath, overwrite: true);
                        else if (File.Exists(destPath))
                            File.Delete(destPath);
                    }
                    catch { }
                }
                throw;
            }
        }
        finally
        {
            TryDeleteDir(stageRoot);
            TryDeleteDir(backupRoot);
        }

        return new RestoreResult(pending.Count, apps.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static void EnsureNoReparsePointChain(string root, string targetPath)
    {
        if (Directory.Exists(root) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Restore target directory cannot be a symlink or junction.");

        string? current = targetPath;
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!string.IsNullOrEmpty(current) && current.Length >= fullRoot.Length)
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("Restore target contains a disallowed symlink or junction.");
            }
            if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), fullRoot, StringComparison.OrdinalIgnoreCase))
                break;
            current = Path.GetDirectoryName(current);
        }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private static IEnumerable<(string FullPath, string RelPath, long Size)> EnumerateEligibleFiles(string root, string currentDir)
    {
        IEnumerable<string> subDirs;
        try { subDirs = Directory.EnumerateDirectories(currentDir); }
        catch { yield break; }

        foreach (string dir in subDirs)
        {
            string name = Path.GetFileName(dir);
            if (ExcludedDirs.Contains(name)) continue;

            try
            {
                if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                    continue;
            }
            catch { continue; }

            foreach (var item in EnumerateEligibleFiles(root, dir))
                yield return item;
        }

        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(currentDir); }
        catch { yield break; }

        foreach (string file in files)
        {
            string ext = Path.GetExtension(file);
            if (!AllowedExtensions.Contains(ext)) continue;

            FileInfo info;
            try
            {
                info = new FileInfo(file);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > MaxEntryBytes)
                    continue;
            }
            catch { continue; }

            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (string.Equals(rel, ManifestName, StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = rel.Split('/');
            if (parts.Length == 1 && !AllowedRootFiles.Contains(parts[0])) continue;
            if (parts.Length > 1 && !AllowedTopDirs.Contains(parts[0])) continue;
            yield return (file, rel, info.Length);
        }
    }
}
