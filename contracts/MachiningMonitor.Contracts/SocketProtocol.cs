// Module: SocketProtocol.cs
// Defines TCP v1 envelopes and read/write limits independently of the TLS transport.
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Versioned TCP envelope. RequestId correlates responses; payload identities remain unchanged across transports.</summary>
public sealed record SocketMessage(string Type, Guid RequestId, JsonElement Payload, int Version = 1)
{

    /// <summary>Serializes the payload using the same JSON rules as the HTTP contracts.</summary>
    public static SocketMessage Create(string type, Guid requestId, object payload) =>
        new(type, requestId, JsonSerializer.SerializeToElement(payload, payload.GetType(), payload is MachiningContext or MachiningEvent ? MachiningContractJson.Options : SocketProtocol.Json));
}

/// <summary>Frames messages in a byte stream even when the network fragments or combines reads.</summary>
public static class SocketProtocol
{
    public const int MaximumFrameBytes = 1024 * 1024;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = MachiningContextCompatibility.CreateResolver(),
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 64
    };

    // Four-byte unsigned big-endian length followed by UTF-8 JSON; never assume one read equals one frame.

    /// <summary>Reads a complete frame, checks the limit before allocating the body, and rejects unknown versions.</summary>
    public static async Task<SocketMessage> ReadAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var size = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (size is 0 or > MaximumFrameBytes) throw new InvalidDataException("Invalid TCP frame length.");
        var body = new byte[(int)size];
        await stream.ReadExactlyAsync(body, token);
        var message = JsonSerializer.Deserialize<SocketMessage>(body, Json) ?? throw new InvalidDataException("Missing TCP envelope.");
        if (message.Version != 1 || string.IsNullOrWhiteSpace(message.Type) || message.Type.Length > 64 || message.RequestId == Guid.Empty || message.Payload.ValueKind is JsonValueKind.Undefined)
            throw new InvalidDataException("Invalid TCP envelope or protocol version.");
        return message;
    }

    // The owner serializes writers so headers and bodies from different messages cannot interleave.

    /// <summary>Writes the length and body; the caller ensures mutual exclusion between concurrent writers.</summary>
    public static async Task WriteAsync(Stream stream, SocketMessage message, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length > MaximumFrameBytes) throw new InvalidDataException("TCP frame exceeds maximum size.");
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)body.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }
}
