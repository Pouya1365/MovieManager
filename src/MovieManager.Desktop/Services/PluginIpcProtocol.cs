using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MovieManager.Desktop.Services;

/// <summary>
/// Versioned authenticated IPC envelope. SessionId is fresh per host launch and Sequence is
/// strictly increasing within that session. The caller must bootstrap the 256-bit key through
/// a protected inherited handle or equivalent OS-protected channel.
/// </summary>
public static class PluginIpcProtocol
{
    public const int CurrentVersion = 2;
    public const int MaximumPayloadBytes = 64 * 1024;
    public const int AuthenticationTagBytes = 32;

    public static PluginIpcEnvelope Create(string messageType, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> sessionKey) =>
        Create(messageType, payload, sessionKey, Guid.NewGuid().ToString("N"), 1);

    public static PluginIpcEnvelope Create(
        string messageType, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> sessionKey,
        string sessionId, long sequence)
    {
        Validate(messageType, payload, sessionKey, sessionId, sequence);
        var tag = ComputeTag(CurrentVersion, messageType, sessionId, sequence, payload, sessionKey);
        return new PluginIpcEnvelope(CurrentVersion, messageType, sessionId, sequence,
            Convert.ToBase64String(payload), Convert.ToHexString(tag));
    }

    public static bool TryVerify(PluginIpcEnvelope? envelope, ReadOnlySpan<byte> sessionKey, out byte[] payload)
    {
        payload = [];
        if (envelope is null || envelope.Version != CurrentVersion ||
            string.IsNullOrWhiteSpace(envelope.MessageType) || envelope.MessageType.Length > 64 ||
            string.IsNullOrWhiteSpace(envelope.SessionId) || envelope.SessionId.Length != 32 ||
            envelope.Sequence < 1 || string.IsNullOrWhiteSpace(envelope.PayloadBase64) ||
            string.IsNullOrWhiteSpace(envelope.AuthenticationTagHex) || sessionKey.Length < 32)
            return false;

        try
        {
            var bytes = Convert.FromBase64String(envelope.PayloadBase64);
            var suppliedTag = Convert.FromHexString(envelope.AuthenticationTagHex);
            if (bytes.Length > MaximumPayloadBytes || suppliedTag.Length != AuthenticationTagBytes)
                return false;
            var expected = ComputeTag(envelope.Version, envelope.MessageType, envelope.SessionId,
                envelope.Sequence, bytes, sessionKey);
            if (!CryptographicOperations.FixedTimeEquals(expected, suppliedTag))
                return false;
            payload = bytes;
            return true;
        }
        catch (FormatException) { return false; }
    }

    private static void Validate(string messageType, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> sessionKey,
        string sessionId, long sequence)
    {
        if (string.IsNullOrWhiteSpace(messageType) || messageType.Length > 64)
            throw new ArgumentException("IPC message type must contain 1 to 64 characters.", nameof(messageType));
        if (payload.Length > MaximumPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payload), "IPC payload exceeds 64 KiB.");
        if (sessionKey.Length < 32)
            throw new ArgumentException("IPC session key must contain at least 256 bits.", nameof(sessionKey));
        if (sessionId is null || sessionId.Length != 32 || !Guid.TryParseExact(sessionId, "N", out _))
            throw new ArgumentException("IPC session ID must be a 128-bit GUID in N format.", nameof(sessionId));
        if (sequence < 1) throw new ArgumentOutOfRangeException(nameof(sequence));
    }

    private static byte[] ComputeTag(int version, string messageType, string sessionId, long sequence,
        ReadOnlySpan<byte> payload, ReadOnlySpan<byte> key)
    {
        var type = Encoding.UTF8.GetBytes(messageType);
        var session = Encoding.ASCII.GetBytes(sessionId);
        var input = new byte[sizeof(int) + sizeof(int) + type.Length + session.Length + sizeof(long) + payload.Length];
        var offset = 0;
        BitConverter.TryWriteBytes(input.AsSpan(offset, sizeof(int)), version); offset += sizeof(int);
        BitConverter.TryWriteBytes(input.AsSpan(offset, sizeof(int)), type.Length); offset += sizeof(int);
        type.CopyTo(input.AsSpan(offset)); offset += type.Length;
        session.CopyTo(input.AsSpan(offset)); offset += session.Length;
        BitConverter.TryWriteBytes(input.AsSpan(offset, sizeof(long)), sequence); offset += sizeof(long);
        payload.CopyTo(input.AsSpan(offset));
        return HMACSHA256.HashData(key, input);
    }
}

public sealed record PluginIpcEnvelope(
    int Version,
    string MessageType,
    string SessionId,
    long Sequence,
    string PayloadBase64,
    string AuthenticationTagHex);

/// <summary>Per-connection replay defense. A session accepts strictly increasing sequence numbers.</summary>
public sealed class PluginIpcReplayGuard
{
    private readonly string _sessionId;
    private long _lastSequence;

    public PluginIpcReplayGuard(string sessionId)
    {
        if (!Guid.TryParseExact(sessionId, "N", out _))
            throw new ArgumentException("Invalid IPC session ID.", nameof(sessionId));
        _sessionId = sessionId;
    }

    public bool TryAccept(PluginIpcEnvelope envelope)
    {
        if (envelope is null || !string.Equals(envelope.SessionId, _sessionId, StringComparison.Ordinal))
            return false;
        while (true)
        {
            var current = Interlocked.Read(ref _lastSequence);
            if (envelope.Sequence <= current) return false;
            if (Interlocked.CompareExchange(ref _lastSequence, envelope.Sequence, current) == current)
                return true;
        }
    }
}
