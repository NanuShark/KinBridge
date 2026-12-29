namespace KinBar.Core.Models;

public enum CorinConnectionState
{
    Disabled = 0,
    Listening = 1,
    Connected = 2
}

public sealed record CorinBridgeMessage(
    string Type,
    string? Payload,
    DateTime TimestampUtc);

public sealed record CorinStatusSnapshot(
    CorinConnectionState State,
    string StatusText,
    bool ActivePulse,
    string? LastMessage,
    string PipeName);
