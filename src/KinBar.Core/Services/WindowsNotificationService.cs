using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace KinBar.Core.Services;

public enum WindowsNotificationAccessState
{
    Disabled,
    ConnectedWinRt,
    ConnectedDatabase,
    Denied,
    Unavailable
}

public sealed record WindowsNotificationItem(
    string Id,
    uint? NativeId,
    string AppName,
    string Title,
    string Body,
    DateTimeOffset Timestamp);

/// <summary>
/// Opt-in, strictly in-memory Windows notification reader.
/// - Packaged builds: uses documented WinRT UserNotificationListener after explicit user opt-in.
/// - Unpackaged builds (Inno Setup / Portable): takes a short-lived read-only snapshot of wpndatabase.db
///   using Windows' built-in System32\winsqlite3.dll (zero third-party deps, zero writes to OS DB).
/// On disable, denial, or dispose, all Windows notification entries are immediately cleared from memory.
/// </summary>
public sealed class WindowsNotificationService : IDisposable
{
    private const int MaxItems = 50;
    private const int SQLITE_OK = 0;
    private const int SQLITE_ROW = 100;
    private const int SQLITE_OPEN_READONLY = 0x00000001;
    private const int APPMODEL_ERROR_NO_PACKAGE = 15700;

    private readonly object _lock = new();
    private readonly HashSet<string> _dismissedIds = new(StringComparer.OrdinalIgnoreCase);
    private List<WindowsNotificationItem> _items = [];
    private WindowsNotificationAccessState _accessState = WindowsNotificationAccessState.Disabled;
    private UserNotificationListener? _winRtListener;
    private FileSystemWatcher? _dbWatcher;
    private Timer? _debounceTimer;
    private bool _enabled;
    private bool _disposed;
    private int _enableGeneration;
    private int _refreshing;
    private int _refreshPending;

    public static bool IsPackagedBuild => HasPackageIdentity();

    public IReadOnlyList<WindowsNotificationItem> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    public WindowsNotificationAccessState AccessState
    {
        get { lock (_lock) return _accessState; }
    }

    public event Action? Changed;

    public async Task SetEnabledAsync(bool enabled)
    {
        if (_disposed) return;
        int generation = Interlocked.Increment(ref _enableGeneration);
        _enabled = enabled;
        if (!enabled)
        {
            StopAllSources();
            lock (_lock) _dismissedIds.Clear();
            SetItems([], WindowsNotificationAccessState.Disabled);
            return;
        }

        if (HasPackageIdentity())
        {
            bool connected = await TryEnableWinRtAsync(generation).ConfigureAwait(false);
            if (connected) return;
            lock (_lock)
            {
                if (!IsEnableGenerationCurrent(generation) || _accessState == WindowsNotificationAccessState.Denied) return;
            }
        }

        if (!IsEnableGenerationCurrent(generation)) return;
        StartDatabaseWatcher();
        await RefreshAsync().ConfigureAwait(false);
    }

    public void SetEnabled(bool enabled) => _ = SetEnabledAsync(enabled);

    public async Task RefreshAsync()
    {
        if (_disposed || !_enabled) return;
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            Interlocked.Exchange(ref _refreshPending, 1);
            return;
        }
        try
        {
            if (_winRtListener is not null)
            {
                await RefreshWinRtAsync().ConfigureAwait(false);
                return;
            }

            var dbItems = await Task.Run(ReadDatabaseSnapshot).ConfigureAwait(false);
            if (!_enabled || _disposed) return;

            if (dbItems is null)
            {
                lock (_lock) _dismissedIds.Clear();
                SetItems([], WindowsNotificationAccessState.Unavailable);
                return;
            }

            var deduped = DeduplicateItems(dbItems);
            List<WindowsNotificationItem> filtered;
            lock (_lock)
            {
                filtered = deduped.Where(i => !_dismissedIds.Contains(i.Id)).ToList();
            }
            SetItems(filtered, WindowsNotificationAccessState.ConnectedDatabase);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
            if (Interlocked.Exchange(ref _refreshPending, 0) == 1 && _enabled && !_disposed)
            {
                _ = RefreshAsync();
            }
        }
    }

    public void Dismiss(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        WindowsNotificationItem? match;
        lock (_lock)
        {
            match = _items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            if (match is null) return;
            _dismissedIds.Add(id);
            _items.RemoveAll(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        if (_winRtListener is not null && match.NativeId is { } nativeId)
        {
            try { _winRtListener.RemoveNotification(nativeId); } catch { }
        }
        Changed?.Invoke();
    }

    public void ClearLocalDismissals()
    {
        lock (_lock) _dismissedIds.Clear();
        _ = RefreshAsync();
    }

    internal static List<WindowsNotificationItem> DeduplicateItems(IEnumerable<WindowsNotificationItem> items)
    {
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<WindowsNotificationItem>(MaxItems);
        foreach (var item in items.OrderByDescending(x => x.Timestamp))
        {
            if (!seenIds.Add(item.Id)) continue;
            bool nearDuplicate = result.Any(existing =>
                string.Equals(existing.AppName, item.AppName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.Title, item.Title, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.Body, item.Body, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs((existing.Timestamp - item.Timestamp).TotalSeconds) <= 5.0);
            if (nearDuplicate) continue;
            result.Add(item);
            if (result.Count >= MaxItems) break;
        }
        return result;
    }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public void ApplySnapshotForTesting(IEnumerable<WindowsNotificationItem> items, WindowsNotificationAccessState state)
    {
        if (state is WindowsNotificationAccessState.Disabled or WindowsNotificationAccessState.Denied or WindowsNotificationAccessState.Unavailable)
        {
            lock (_lock) _dismissedIds.Clear();
            SetItems([], state);
            return;
        }

        var deduped = DeduplicateItems(items);
        List<WindowsNotificationItem> filtered;
        lock (_lock)
        {
            filtered = deduped.Where(i => !_dismissedIds.Contains(i.Id)).ToList();
        }
        SetItems(filtered, state);
    }

    private void SetItems(List<WindowsNotificationItem> next, WindowsNotificationAccessState state)
    {
        bool changed;
        lock (_lock)
        {
            changed = _accessState != state || !_items.SequenceEqual(next);
            _items = next;
            _accessState = state;
        }
        if (changed) Changed?.Invoke();
    }

    private void HandleRevokedOrDenied()
    {
        StopAllSources();
        lock (_lock) _dismissedIds.Clear();
        SetItems([], WindowsNotificationAccessState.Denied);
    }

    private async Task<bool> TryEnableWinRtAsync(int generation)
    {
        try
        {
            var listener = UserNotificationListener.Current;
            var status = await listener.RequestAccessAsync();
            if (status == UserNotificationListenerAccessStatus.Allowed)
            {
                if (!IsEnableGenerationCurrent(generation))
                    return false;
                _winRtListener = listener;
                listener.NotificationChanged += OnWinRtNotificationChanged;
                await RefreshWinRtAsync().ConfigureAwait(false);
                return true;
            }
            if (status == UserNotificationListenerAccessStatus.Denied)
            {
                HandleRevokedOrDenied();
                return false;
            }
        }
        catch { }
        return false;
    }

    private bool IsEnableGenerationCurrent(int generation) =>
        !_disposed && _enabled && Volatile.Read(ref _enableGeneration) == generation;

    private void OnWinRtNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        if (!_disposed && _enabled)
            _ = RefreshAsync();
    }

    private async Task RefreshWinRtAsync()
    {
        var listener = _winRtListener;
        if (listener is null || !_enabled || _disposed) return;
        try
        {
            if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
            {
                HandleRevokedOrDenied();
                return;
            }
            var list = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            var parsed = new List<WindowsNotificationItem>(Math.Min(list.Count, MaxItems));
            foreach (var n in list.OrderByDescending(x => x.CreationTime).Take(MaxItems))
            {
                try
                {
                    string appName = n.AppInfo?.DisplayInfo?.DisplayName ?? "Windows";
                    var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                    var texts = binding?.GetTextElements()
                        .Select(t => t.Text?.Trim())
                        .Where(t => !string.IsNullOrWhiteSpace(t))
                        .ToList() ?? [];
                    string title = texts.Count > 0 ? texts[0]! : appName;
                    string body = texts.Count > 1 ? string.Join(" · ", texts.Skip(1)) : string.Empty;
                    parsed.Add(new WindowsNotificationItem($"winrt:{n.Id}", n.Id, appName, title, body, n.CreationTime));
                }
                catch { }
            }

            var deduped = DeduplicateItems(parsed);
            List<WindowsNotificationItem> filtered;
            lock (_lock)
                filtered = deduped.Where(i => !_dismissedIds.Contains(i.Id)).ToList();

            SetItems(filtered, WindowsNotificationAccessState.ConnectedWinRt);
        }
        catch
        {
            HandleRevokedOrDenied();
        }
    }

    private void StartDatabaseWatcher()
    {
        if (_dbWatcher is not null) return;
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Notifications");
        if (!Directory.Exists(dir)) return;

        try
        {
            _debounceTimer = new Timer(_ =>
            {
                if (!_disposed && _enabled) _ = RefreshAsync();
            }, null, Timeout.Infinite, Timeout.Infinite);

            _dbWatcher = new FileSystemWatcher(dir)
            {
                Filter = "wpndatabase*",
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            FileSystemEventHandler onChange = (_, _) =>
            {
                try { _debounceTimer?.Change(450, Timeout.Infinite); } catch { }
            };
            _dbWatcher.Changed += onChange;
            _dbWatcher.Created += onChange;
            _dbWatcher.Renamed += (_, _) => onChange(this, null!);
        }
        catch
        {
            StopDatabaseWatcher();
        }
    }

    private void StopDatabaseWatcher()
    {
        try
        {
            if (_dbWatcher is not null)
            {
                _dbWatcher.EnableRaisingEvents = false;
                _dbWatcher.Dispose();
                _dbWatcher = null;
            }
        }
        catch { }
        try { _debounceTimer?.Dispose(); _debounceTimer = null; } catch { }
    }

    private void StopAllSources()
    {
        StopDatabaseWatcher();
        if (_winRtListener is not null)
        {
            try { _winRtListener.NotificationChanged -= OnWinRtNotificationChanged; } catch { }
            _winRtListener = null;
        }
    }

    private static bool HasPackageIdentity()
    {
        try
        {
            int length = 0;
            int rc = GetCurrentPackageFullName(ref length, null);
            return rc != APPMODEL_ERROR_NO_PACKAGE;
        }
        catch
        {
            return false;
        }
    }

    private static List<WindowsNotificationItem>? ReadDatabaseSnapshot()
    {
        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Notifications");
        return ReadDatabaseSnapshotFromPath(Path.Combine(baseDir, "wpndatabase.db"));
    }

    internal static List<WindowsNotificationItem>? ReadDatabaseSnapshotFromPath(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return null;

        string tempId = Guid.NewGuid().ToString("N");
        string tempDb = Path.Combine(Path.GetTempPath(), $"kinbar-wpn-{tempId}.db");
        string tempWal = tempDb + "-wal";
        string tempShm = tempDb + "-shm";

        try
        {
            if (!CopySharedFile(dbPath, tempDb)) return null;
            CopySharedFile(dbPath + "-wal", tempWal);
            CopySharedFile(dbPath + "-shm", tempShm);

            if (sqlite3_open_v2(tempDb, out IntPtr db, SQLITE_OPEN_READONLY, IntPtr.Zero) != SQLITE_OK || db == IntPtr.Zero)
            {
                if (db != IntPtr.Zero) sqlite3_close(db);
                return null;
            }

            try
            {
                const string sql = """
                    SELECT n.Id, h.PrimaryId, n.Payload, n.ArrivalTime
                    FROM Notification n
                    LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId
                    WHERE n.Type = 'toast'
                    ORDER BY n.ArrivalTime DESC
                    LIMIT 50
                    """;

                if (sqlite3_prepare_v2(db, sql, -1, out IntPtr stmt, IntPtr.Zero) != SQLITE_OK || stmt == IntPtr.Zero)
                    return [];

                var results = new List<WindowsNotificationItem>();
                try
                {
                    while (sqlite3_step(stmt) == SQLITE_ROW)
                    {
                        long id = sqlite3_column_int64(stmt, 0);
                        string rawHandler = ReadUtf8Text(stmt, 1);
                        string payloadXml = ReadUtf8BlobOrText(stmt, 2);
                        long arrivalFileTime = sqlite3_column_int64(stmt, 3);

                        var (title, body) = ParseToastPayload(payloadXml);
                        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
                            continue;

                        string appName = FormatAppDisplayName(rawHandler);
                        if (string.IsNullOrWhiteSpace(title)) title = appName;

                        DateTimeOffset ts;
                        try
                        {
                            ts = arrivalFileTime > 0
                                ? DateTimeOffset.FromFileTime(arrivalFileTime)
                                : DateTimeOffset.Now;
                        }
                        catch { ts = DateTimeOffset.Now; }

                        results.Add(new WindowsNotificationItem($"db:{id}:{arrivalFileTime}", null, appName, title, body, ts));
                    }
                }
                finally
                {
                    sqlite3_finalize(stmt);
                }
                return results;
            }
            finally
            {
                sqlite3_close(db);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            TryDeleteFile(tempDb);
            TryDeleteFile(tempWal);
            TryDeleteFile(tempShm);
        }
    }

    private static bool CopySharedFile(string src, string dst)
    {
        if (!File.Exists(src)) return false;
        try
        {
            using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static string ReadUtf8Text(IntPtr stmt, int col)
    {
        IntPtr ptr = sqlite3_column_text(stmt, col);
        return ptr == IntPtr.Zero ? string.Empty : (Marshal.PtrToStringUTF8(ptr) ?? string.Empty);
    }

    private static string ReadUtf8BlobOrText(IntPtr stmt, int col)
    {
        int bytes = sqlite3_column_bytes(stmt, col);
        if (bytes <= 0) return string.Empty;
        IntPtr ptr = sqlite3_column_blob(stmt, col);
        if (ptr == IntPtr.Zero) return ReadUtf8Text(stmt, col);
        byte[] data = new byte[Math.Min(bytes, 128 * 1024)];
        Marshal.Copy(ptr, data, 0, data.Length);
        return Encoding.UTF8.GetString(data);
    }

    /// <summary>
    /// Safely extracts toast title and body text from a Windows toast XML payload.
    /// Prohibits DTDs and external XML resolvers to prevent XXE injection.
    /// </summary>
    internal static (string Title, string Body) ParseToastPayload(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return (string.Empty, string.Empty);
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = 64 * 1024
            };

            using var sr = new StringReader(xml);
            using var reader = XmlReader.Create(sr, settings);
            var doc = System.Xml.Linq.XDocument.Load(reader);
            var texts = doc.Descendants()
                .Where(e => string.Equals(e.Name.LocalName, "text", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value.Trim())
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            if (texts.Count == 0) return (string.Empty, string.Empty);
            string title = texts[0];
            string body = texts.Count > 1 ? string.Join(" · ", texts.Skip(1)) : string.Empty;
            return (title, body);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    internal static string FormatAppDisplayName(string? rawHandlerId)
    {
        if (string.IsNullOrWhiteSpace(rawHandlerId)) return "Windows";
        string s = rawHandlerId.Trim();

        // File path -> filename without extension
        if (s.Contains('\\') || s.Contains('/'))
        {
            string file = Path.GetFileNameWithoutExtension(s);
            if (!string.IsNullOrWhiteSpace(file)) return file;
        }

        // Packaged AUMID: "Vendor.AppName_hash!App" -> "AppName"
        int bang = s.IndexOf('!');
        if (bang > 0) s = s[..bang];
        int underscore = s.IndexOf('_');
        if (underscore > 0) s = s[..underscore];

        // Remove common prefixes like "Microsoft.Windows." or "com.squirrel."
        string[] parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length > 0)
        {
            string tail = parts[^1];
            if (tail.Equals("App", StringComparison.OrdinalIgnoreCase) && parts.Length > 1)
                tail = parts[^2];
            return tail;
        }

        return s;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enabled = false;
        StopAllSources();
        lock (_lock)
        {
            _items.Clear();
            _dismissedIds.Clear();
            _accessState = WindowsNotificationAccessState.Disabled;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder? packageFullName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int sqlite3_open_v2(string filename, out IntPtr ppDb, int flags, IntPtr zVfs);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int sqlite3_prepare_v2(IntPtr db, string zSql, int nByte, out IntPtr ppStmt, IntPtr pzTail);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int iCol);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int iCol);
}
