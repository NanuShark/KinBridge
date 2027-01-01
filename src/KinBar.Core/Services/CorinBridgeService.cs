using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using KinBar.Core.Models;

namespace KinBar.Core.Services;

/// <summary>
/// Opt-in local named-pipe bridge for linking KinBar with Corin.
/// Strictly OFF by default: zero pipes, threads, or listeners exist until SetEnabled(true) is called.
/// </summary>
public sealed class CorinBridgeService : IDisposable
{
    public const string DefaultPipeName = "CoreKin.KinBar.Corin.v1";

    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;
    private bool _enabled;
    private CorinConnectionState _state = CorinConnectionState.Disabled;
    private bool _activePulse;
    private string? _lastMessage;

    public string PipeName => _pipeName;
    public bool IsEnabled => _enabled;

    public CorinStatusSnapshot CurrentStatus => new(
        _state,
        BuildStatusText(),
        _activePulse,
        _lastMessage,
        _pipeName);

    public event EventHandler<CorinStatusSnapshot>? StatusChanged;

    public CorinBridgeService(string? pipeName = null)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName;
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed || _enabled == enabled)
        {
            return;
        }

        _enabled = enabled;
        if (enabled)
        {
            StartListener();
        }
        else
        {
            StopListener();
        }
    }

    public async Task TriggerLocalTestPulseAsync(TimeSpan? duration = null)
    {
        if (!_enabled || _disposed)
        {
            return;
        }

        _activePulse = true;
        _lastMessage = "Local Constellation edge-pulse preview";
        PublishStatus();

        await Task.Delay(duration ?? TimeSpan.FromSeconds(4));

        if (!_disposed && _enabled && _state != CorinConnectionState.Connected)
        {
            _activePulse = false;
            PublishStatus();
        }
    }

    private void StartListener()
    {
        StopListener();
        _cts = new CancellationTokenSource();
        _state = CorinConnectionState.Listening;
        _activePulse = false;
        _lastMessage = $"Waiting on \\\\.\\pipe\\{_pipeName}";
        PublishStatus();

        CancellationToken ct = _cts.Token;
        _listenTask = Task.Run(() => ListenLoopAsync(ct), ct);
    }

    private void StopListener()
    {
        if (_cts is not null)
        {
            try
            {
                _cts.Cancel();
            }
            catch
            {
            }
            _cts.Dispose();
            _cts = null;
        }

        _listenTask = null;
        _state = CorinConnectionState.Disabled;
        _activePulse = false;
        _lastMessage = null;
        PublishStatus();
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(ct);

                _state = CorinConnectionState.Connected;
                _activePulse = true;
                _lastMessage = "Corin linked";
                PublishStatus();

                using var writer = new StreamWriter(server, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };
                var lineBuf = new MemoryStream(1024);
                byte[] chunk = new byte[4096];
                const int maxLineBytes = 64 * 1024;

                while (!ct.IsCancellationRequested && server.IsConnected)
                {
                    int read = await server.ReadAsync(chunk, ct);
                    if (read <= 0) break;
                    int start = 0;
                    for (int i = 0; i < read; i++)
                    {
                        if (chunk[i] == (byte)'\n')
                        {
                            int seg = i - start;
                            if (lineBuf.Length + seg > maxLineBytes) return;
                            lineBuf.Write(chunk, start, seg);
                            string line = Encoding.UTF8.GetString(lineBuf.GetBuffer(), 0, (int)lineBuf.Length).TrimEnd('\r');
                            lineBuf.SetLength(0);
                            HandleIncomingLine(line, writer);
                            start = i + 1;
                        }
                    }
                    if (start < read)
                    {
                        int rem = read - start;
                        if (lineBuf.Length + rem > maxLineBytes) return;
                        lineBuf.Write(chunk, start, rem);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Transient pipe reset — pause briefly before listening again.
                try
                {
                    await Task.Delay(500, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            if (!ct.IsCancellationRequested && _enabled)
            {
                _state = CorinConnectionState.Listening;
                _activePulse = false;
                _lastMessage = "Corin disconnected — listening";
                PublishStatus();
            }
        }
    }

    private void HandleIncomingLine(string line, StreamWriter writer)
    {
        try
        {
            CorinBridgeMessage? msg = JsonSerializer.Deserialize<CorinBridgeMessage>(line);
            if (msg is null)
            {
                return;
            }

            switch (msg.Type.ToLowerInvariant())
            {
                case "handshake":
                    _state = CorinConnectionState.Connected;
                    _activePulse = true;
                    _lastMessage = msg.Payload ?? "Handshake OK";
                    writer.WriteLine(JsonSerializer.Serialize(new CorinBridgeMessage("ack", "KinBar v1 ready", DateTime.UtcNow)));
                    break;
                case "pulse":
                    _activePulse = !string.Equals(msg.Payload, "off", StringComparison.OrdinalIgnoreCase);
                    _lastMessage = _activePulse ? "Constellation pulse active" : "Pulse cleared";
                    break;
                case "status":
                    _lastMessage = msg.Payload ?? "Connected";
                    break;
                case "disconnect":
                    _state = CorinConnectionState.Listening;
                    _activePulse = false;
                    _lastMessage = "Disconnected cleanly";
                    break;
                default:
                    _lastMessage = msg.Payload ?? msg.Type;
                    break;
            }

            PublishStatus();
        }
        catch
        {
            // Ignore malformed client frames.
        }
    }

    private string BuildStatusText() => _state switch
    {
        CorinConnectionState.Connected => "Connected",
        CorinConnectionState.Listening => _activePulse ? "Pulse" : "Listening",
        _ => "Standalone"
    };

    private void PublishStatus()
    {
        StatusChanged?.Invoke(this, CurrentStatus);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _enabled = false;
        StopListener();
    }
}
