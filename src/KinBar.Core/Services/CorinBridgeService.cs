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
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);

                _state = CorinConnectionState.Connected;
                _activePulse = true;
                _lastMessage = "Corin linked";
                PublishStatus();

                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(server, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

                while (!ct.IsCancellationRequested && server.IsConnected)
                {
                    string? line = await reader.ReadLineAsync(ct);
                    if (line is null)
                    {
                        break;
                    }

                    HandleIncomingLine(line, writer);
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
