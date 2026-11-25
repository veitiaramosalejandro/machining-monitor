// Module: MessageEnvelope.cs
// Canonicalizes transport payloads and attaches immutable identity, receipt metadata, and a deduplication hash.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service.Persistence;

/// <summary>Stores an immutable, canonical contract payload together with delivery and source metadata.</summary>
public sealed class MessageEnvelope
{
    public int SchemaVersion { get; set; } = 6;
    public Guid MessageId { get; set; }
    public string Kind { get; set; } = "";
    public Guid MachineId { get; set; }
    public Guid DriverSessionId { get; set; }
    public long Sequence { get; set; }
    public string? ExecutionId { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; }
    public string ClientName { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public string Payload { get; set; } = "";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = MachiningContextCompatibility.CreateResolver(),
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        ,DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Serializes a validated contract canonically, hashes its payload, and adds receipt time and authenticated client metadata.</summary>
    public static MessageEnvelope Create(object contract, string clientName)
    {
        var json = JsonSerializer.Serialize(contract, contract.GetType(), MachiningContractJson.Options);
        var result = new MessageEnvelope
        {
            Payload = json,
            PayloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),
            ClientName = clientName,
            ReceivedAtUtc = DateTimeOffset.UtcNow
        };
        if (contract is MachiningContext context)
        {
            result.SchemaVersion = context.SchemaVersion;
            result.MessageId = context.ContextId;
            result.Kind = "context";
            result.MachineId = context.MachineId;
            result.DriverSessionId = context.DriverSessionId;
            result.Sequence = context.Sequence;
            result.ExecutionId = context.ExecutionId;
            result.OccurredAtUtc = context.OccurredAtUtc;
        }
        else
        {
            var item = (MachiningEvent)contract;
            result.SchemaVersion = item.SchemaVersion;
            result.MessageId = item.EventId;
            result.Kind = "event";
            result.MachineId = item.MachineId;
            result.DriverSessionId = item.DriverSessionId;
            result.Sequence = item.Sequence;
            result.ExecutionId = item.ExecutionId;
            result.OccurredAtUtc = item.OccurredAtUtc;
        }

        return result;
    }

    /// <summary>Recognizes identical payloads across optional-field additions without rewriting the original stored message or hash.</summary>
    public bool HasEquivalentPayload(MessageEnvelope other)
    {
        if (Kind != other.Kind)
            return false;
        if (PayloadHash == other.PayloadHash)
            return true;
        try
        {
            var type = Kind == "context" ? typeof(MachiningContext) : typeof(MachiningEvent);
            var original = JsonSerializer.Serialize(JsonSerializer.Deserialize(Payload, type, Json), type, Json);
            var incoming = JsonSerializer.Serialize(JsonSerializer.Deserialize(other.Payload, type, Json), type, Json);
            return string.Equals(original, incoming, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
