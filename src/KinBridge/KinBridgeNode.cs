using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace KinBridge;

public static class KinBridgePaths
{
    public const string DefaultPipePrefix = "CoreKin.KinBridge";
    public const string SensorPipeBaseName = "CoreKin.KinPulse.SensorV1";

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

    /// <summary>
    /// Per-user SID-scoped named pipe for KinPulse's CPU temperature sensor daemon.
    /// Avoids cross-user pipe collisions on Fast User Switching / RDP while allowing
    /// KinBar, KinPulse, and KinBridge of the same Windows user to share one name.
    /// </summary>
    public static string SensorPipeName(string? userSid = null)
    {
        try
        {
            string? sid = !string.IsNullOrWhiteSpace(userSid)
                ? userSid.Trim()
                : WindowsIdentity.GetCurrent().User?.Value;
            if (!string.IsNullOrWhiteSpace(sid))
            {
                byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sid));
                string tag = Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
                return $"{SensorPipeBaseName}.{tag}";
            }
        }
        catch
        {
            // Fall back to base pipe name if SID lookup fails.
        }
        return SensorPipeBaseName;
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
    private readonly SemaphoreSlim _clientSlots = new(8, 8);
    private const int MaxMessageBytes = 256 * 1024;
    private const int ClientReadTimeoutMs = 2000;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private volatile bool _disposed;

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
            string expectedPipe = KinBridgePaths.PipeName(_pipePrefix, peer.AppId);
            if (!string.Equals(peer.PipeName, expectedPipe, StringComparison.OrdinalIgnoreCase))
                continue;
            if (await SendToPipeAsync(expectedPipe, topic, payloadJson, timeoutMs, ct).ConfigureAwait(false))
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
        string expectedPipe = KinBridgePaths.PipeName(_pipePrefix, targetAppId);
        var peers = DiscoverPeers(includeSelf: true);
        var match = peers.FirstOrDefault(p => string.Equals(p.AppId, targetAppId, StringComparison.OrdinalIgnoreCase));
        if (match is not null && !string.Equals(match.PipeName, expectedPipe, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(false);
        return SendToPipeAsync(expectedPipe, topic, payloadJson, timeoutMs, ct);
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
        bool readySignaled = false;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            bool handedOff = false;
            try
            {
                server = CreateServerPipe();
                if (!readySignaled)
                {
                    readySignaled = true;
                    try { _listenerReady.Set(); } catch (ObjectDisposedException) { break; }
                }

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;

                if (!_clientSlots.Wait(0))
                {
                    // Drop excess concurrent connections cleanly rather than blocking accept loop.
                    continue;
                }

                var connectedPipe = server;
                handedOff = true;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientPipeAsync(connectedPipe, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        connectedPipe.Dispose();
                        try { _clientSlots.Release(); } catch (ObjectDisposedException) { }
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    try { PipeError?.Invoke(this, ex); } catch { }
                    try { await Task.Delay(150, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
            finally
            {
                if (!handedOff) server?.Dispose();
            }
        }
        if (!readySignaled)
        {
            try { _listenerReady.Set(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task HandleClientPipeAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(ClientReadTimeoutMs);
        byte[] buffer = new byte[4096];
        using var lineBuf = new MemoryStream(4096);

        try
        {
            while (!readCts.IsCancellationRequested)
            {
                int read = await server.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                if (read <= 0) break;

                int start = 0;
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] == (byte)'\n')
                    {
                        int segLen = i - start;
                        if (lineBuf.Length + segLen > MaxMessageBytes)
                            return; // Reject oversized line to prevent OOM.
                        lineBuf.Write(buffer, start, segLen);
                        DispatchMessageLine(lineBuf);
                        lineBuf.SetLength(0);
                        readCts.CancelAfter(ClientReadTimeoutMs);
                        start = i + 1;
                    }
                }

                if (start < read)
                {
                    int rem = read - start;
                    if (lineBuf.Length + rem > MaxMessageBytes)
                        return;
                    lineBuf.Write(buffer, start, rem);
                }
            }

            if (lineBuf.Length > 0 && lineBuf.Length <= MaxMessageBytes)
                DispatchMessageLine(lineBuf);
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void DispatchMessageLine(MemoryStream lineBuf)
    {
        if (lineBuf.Length == 0) return;
        try
        {
            string line = Encoding.UTF8.GetString(lineBuf.GetBuffer(), 0, (int)lineBuf.Length).TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) return;
            var message = JsonSerializer.Deserialize<KinBridgeMessage>(line, JsonOptions);
            if (message is not null && !string.IsNullOrWhiteSpace(message.Topic))
                MessageReceived?.Invoke(this, message);
        }
        catch
        {
            // Ignore malformed messages from peers.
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

    private void DeleteOwnPeerManifest()
    {
        string path = KinBridgePaths.PeerManifestPath(_baseDirectory, _appId);
        try
        {
            if (!File.Exists(path)) return;
            string json = File.ReadAllText(path);
            var peer = JsonSerializer.Deserialize<KinBridgePeerInfo>(json, JsonOptions);
            if (peer is not null && peer.Pid == Environment.ProcessId)
                File.Delete(path);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var cts = _cts;
        var listenTask = _listenTask;
        _cts = null;
        _listenTask = null;

        try { cts?.Cancel(); } catch { }
        try { _listenerReady.Set(); } catch { }
        try { listenTask?.Wait(500); } catch { }

        if (listenTask is null || listenTask.IsCompleted)
        {
            try { cts?.Dispose(); } catch { }
            try { _listenerReady.Dispose(); } catch { }
        }

        DeleteOwnPeerManifest();
    }
}
