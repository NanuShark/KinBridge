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

    private static readonly HashSet<string> ExcludedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp",
        ".log",
        ".exe",
        ".part",
        ".sig",
        ".lock"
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
        var pending = new List<(ZipArchiveEntry Entry, string DestPath, string? AppFolder)>();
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

            string ext = Path.GetExtension(segments[^1]);
            if (ExcludedExtensions.Contains(ext))
                throw new InvalidDataException("Backup archive contains a disallowed file type.");

            if (entry.Length < 0 || entry.Length > MaxEntryBytes)
                throw new InvalidDataException("Backup archive contains an oversized entry.");

            declaredTotal += entry.Length;
            if (declaredTotal > MaxTotalRestoreBytes)
                throw new InvalidDataException("Backup archive exceeds the maximum allowed restore size.");

            string dest = Path.GetFullPath(Path.Combine(fullRoot, Path.Combine(segments)));
            if (!dest.StartsWith(fullRootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Backup archive contains an unsafe destination path.");

            string? appFolder = segments.Length > 1 ? segments[0] : null;
            pending.Add((entry, dest, appFolder));
        }

        // Pass 2: Atomic extract with actual byte-count enforcement.
        Directory.CreateDirectory(fullRoot);
        long copiedTotal = 0;
        var apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[] buffer = new byte[81920];

        foreach (var (entry, destPath, appFolder) in pending)
        {
            string? dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tempPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                long entryCopied = 0;
                using (var input = entry.Open())
                using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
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
                File.Move(tempPath, destPath, overwrite: true);
                if (!string.IsNullOrEmpty(appFolder))
                    apps.Add(appFolder);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }

        return new RestoreResult(pending.Count, apps.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList());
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
            if (ExcludedExtensions.Contains(ext)) continue;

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
            yield return (file, rel, info.Length);
        }
    }
}
