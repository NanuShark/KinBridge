using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace KinBridge;

public static class KinBridgePaths
{
    public const string DefaultPipePrefix = "CoreKin.KinBridge";

    public static string DefaultBaseDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CoreKin",
        "KinBridge");

    public static string PeersDirectory(string baseDirectory) => Path.Combine(baseDirectory, "peers");
    public static string PeerManifestPath(string baseDirectory, string appId) => Path.Combine(PeersDirectory(baseDirectory), $"{SanitizeId(appId)}.json");
    public static string SharedThemePath(string baseDirectory) => Path.Combine(baseDirectory, "shared-theme.json");
    public static string PowerModePath(string baseDirectory) => Path.Combine(baseDirectory, "power-mode.json");
    public static string PipeName(string pipePrefix, string appId)
    {
        string name = $"{pipePrefix}.{SanitizeId(appId)}.v1";
        return name.StartsWith(@"LOCAL\", StringComparison.OrdinalIgnoreCase) ? name : $@"LOCAL\{name}";
    }

    private static string SanitizeId(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (char c in id)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_') sb.Append(char.ToLowerInvariant(c));
        }
        return sb.Length == 0 ? "app" : sb.ToString();
    }
}

/// <summary>
/// Standalone-first local IPC node using per-app Windows Named Pipes and JSON peer manifests.
/// Zero central daemon required: if a peer is absent, sends return false without throwing.
/// </summary>
public sealed class KinBridgeNode : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };
    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _appId;
    private readonly string _displayName;
    private readonly string _version;
    private readonly List<string> _capabilities;
    private readonly string _executablePath;
    private readonly string _baseDirectory;
    private readonly string _pipePrefix;
    private readonly string _pipeName;
    private readonly ManualResetEventSlim _listenerReady = new(false);
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;

    public string AppId => _appId;
    public string PipeName => _pipeName;
    public string BaseDirectory => _baseDirectory;
    public bool IsRunning => _cts is { IsCancellationRequested: false };

    public event EventHandler<KinBridgeMessage>? MessageReceived;
    public event EventHandler<Exception>? PipeError;

    public KinBridgeNode(
        string appId,
        string displayName,
        string version,
        IEnumerable<string>? capabilities = null,
        string? executablePath = null,
        string? baseDirectory = null,
        string? pipePrefix = null)
    {
        if (string.IsNullOrWhiteSpace(appId))
            throw new ArgumentException("AppId is required.", nameof(appId));

        _appId = appId.Trim().ToLowerInvariant();
        _displayName = string.IsNullOrWhiteSpace(displayName) ? _appId : displayName.Trim();
        _version = string.IsNullOrWhiteSpace(version) ? "0.1.0" : version.Trim();
        _capabilities = capabilities?.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        _executablePath = executablePath ?? Environment.ProcessPath ?? string.Empty;
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? KinBridgePaths.DefaultBaseDirectory : baseDirectory;
        _pipePrefix = string.IsNullOrWhiteSpace(pipePrefix) ? KinBridgePaths.DefaultPipePrefix : pipePrefix.Trim();
        _pipeName = KinBridgePaths.PipeName(_pipePrefix, _appId);
    }

    public void Start()
    {
        if (_disposed || IsRunning) return;

        Directory.CreateDirectory(KinBridgePaths.PeersDirectory(_baseDirectory));
        WritePeerManifest();

        _cts = new CancellationTokenSource();
        _listenerReady.Reset();
        CancellationToken ct = _cts.Token;
        _listenTask = Task.Run(() => ListenLoopAsync(ct), ct);
        _listenerReady.Wait(TimeSpan.FromSeconds(1));
    }

    public IReadOnlyList<KinBridgePeerInfo> DiscoverPeers(bool includeSelf = false)
    {
        var results = new List<KinBridgePeerInfo>();
        string peersDir = KinBridgePaths.PeersDirectory(_baseDirectory);
        if (!Directory.Exists(peersDir)) return results;

        foreach (string file in Directory.EnumerateFiles(peersDir, "*.json"))
        {
            try
            {
                string json = File.ReadAllText(file);
                var peer = JsonSerializer.Deserialize<KinBridgePeerInfo>(json, JsonOptions);
                if (peer is null || string.IsNullOrWhiteSpace(peer.AppId))
                {
                    TryDeleteFile(file);
                    continue;
                }

                if (!IsProcessAlive(peer.Pid))
                {
                    TryDeleteFile(file);
                    continue;
                }

                if (!includeSelf && string.Equals(peer.AppId, _appId, StringComparison.OrdinalIgnoreCase))
                    continue;

                results.Add(peer);
            }
            catch
            {
                // Ignore transient read/parse races.
            }
        }

        return results;
    }

    public Task<bool> SendAsync(string targetAppId, string topic, int timeoutMs = 500, CancellationToken ct = default) =>
        SendRawAsync(targetAppId, topic, null, timeoutMs, ct);

    public Task<bool> SendAsync<T>(string targetAppId, string topic, T? payload, int timeoutMs = 500, CancellationToken ct = default)
    {
        string? payloadJson = payload is null ? null : JsonSerializer.Serialize(payload, JsonOptions);
        return SendRawAsync(targetAppId, topic, payloadJson, timeoutMs, ct);
    }

    public async Task<int> BroadcastAsync<T>(string topic, T? payload, int timeoutMs = 400, CancellationToken ct = default)
    {
        var peers = DiscoverPeers(includeSelf: false);
        if (peers.Count == 0) return 0;

        string? payloadJson = payload is null ? null : JsonSerializer.Serialize(payload, JsonOptions);
        int delivered = 0;
        foreach (var peer in peers)
        {
            if (await SendToPipeAsync(peer.PipeName, topic, payloadJson, timeoutMs, ct).ConfigureAwait(false))
                delivered++;
        }
        return delivered;
    }

    public Task<int> BroadcastAsync(string topic, int timeoutMs = 400, CancellationToken ct = default) =>
        BroadcastAsync<object>(topic, null, timeoutMs, ct);

    public async Task PublishSharedThemeAsync(KinSharedThemeState state, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(_baseDirectory);
            string path = KinBridgePaths.SharedThemePath(_baseDirectory);
            WriteJsonAtomic(path, state);
        }
        catch
        {
            // Theme persistence failure must never crash the host app.
        }

        await BroadcastAsync(KinBridgeTopics.ThemeSync, state, 400, ct).ConfigureAwait(false);
    }

    public KinSharedThemeState? LoadSharedTheme()
    {
        try
        {
            string path = KinBridgePaths.SharedThemePath(_baseDirectory);
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<KinSharedThemeState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public async Task PublishPowerModeAsync(KinPowerModeState state, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(_baseDirectory);
            WriteJsonAtomic(KinBridgePaths.PowerModePath(_baseDirectory), state);
        }
        catch
        {
            // Power profile persistence failure must never crash the host app.
        }

        await BroadcastAsync(KinBridgeTopics.PowerModeSync, state, 400, ct).ConfigureAwait(false);
    }

    public KinPowerModeState? LoadPowerMode()
    {
        try
        {
            string path = KinBridgePaths.PowerModePath(_baseDirectory);
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<KinPowerModeState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static T? DeserializePayload<T>(KinBridgeMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.PayloadJson)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(message.PayloadJson, JsonOptions);
        }
        catch
        {
            return default;
        }
    }

    private Task<bool> SendRawAsync(string targetAppId, string topic, string? payloadJson, int timeoutMs, CancellationToken ct)
    {
        var peers = DiscoverPeers(includeSelf: true);
        var match = peers.FirstOrDefault(p => string.Equals(p.AppId, targetAppId, StringComparison.OrdinalIgnoreCase));
        string pipeName = match?.PipeName ?? KinBridgePaths.PipeName(_pipePrefix, targetAppId);
        return SendToPipeAsync(pipeName, topic, payloadJson, timeoutMs, ct);
    }

    private async Task<bool> SendToPipeAsync(string pipeName, string topic, string? payloadJson, int timeoutMs, CancellationToken ct)
    {
        if (_disposed || string.IsNullOrWhiteSpace(pipeName)) return false;

        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(Math.Max(50, timeoutMs));
            await client.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);

            var msg = new KinBridgeMessage(1, _appId, topic, payloadJson, DateTimeOffset.UtcNow);
            string line = JsonSerializer.Serialize(msg, CompactJsonOptions) + "\n";
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            await client.WriteAsync(bytes, timeoutCts.Token).ConfigureAwait(false);
            await client.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreateServerPipe();
                _listenerReady.Set();
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
                string? line;
                while (!ct.IsCancellationRequested && (line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var message = JsonSerializer.Deserialize<KinBridgeMessage>(line, JsonOptions);
                        if (message is not null && !string.IsNullOrWhiteSpace(message.Topic))
                        {
                            MessageReceived?.Invoke(this, message);
                        }
                    }
                    catch
                    {
                        // Ignore malformed messages from peers.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                try { PipeError?.Invoke(this, ex); } catch { }
                try { await Task.Delay(150, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private NamedPipeServerStream CreateServerPipe() =>
        new(
            _pipeName,
            PipeDirection.In,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private void WritePeerManifest()
    {
        try
        {
            var manifest = new KinBridgePeerInfo(
                _appId,
                _displayName,
                _version,
                Environment.ProcessId,
                _pipeName,
                _executablePath,
                _capabilities,
                DateTimeOffset.UtcNow);
            WriteJsonAtomic(KinBridgePaths.PeerManifestPath(_baseDirectory, _appId), manifest);
        }
        catch
        {
            // Ignore manifest write failure gracefully.
        }
    }

    private static void WriteJsonAtomic<T>(string path, T value)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        string json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(tmp, json, Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        if (pid == Environment.ProcessId) return true;
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _cts?.Cancel(); } catch { }
        _listenerReady.Set();
        _cts?.Dispose();
        _cts = null;
        _listenTask = null;
        _listenerReady.Dispose();

        TryDeleteFile(KinBridgePaths.PeerManifestPath(_baseDirectory, _appId));
    }
}
