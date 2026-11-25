using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Core;

/// <summary>Adapts v366 file events to the same typed context reducer used by the Service.</summary>
public static class RecordingTimeline
{

    /// <summary>Builds ordered view snapshots without duplicating occurrence rules in JavaScript.</summary>
    public static JsonArray Build(string identity, JsonObject initial, JsonArray annotations)
    {
        var machine = Guid.TryParse(initial["MachineId"]?.ToString(), out var existing) && existing != Guid.Empty ? existing : StableGuid(identity + ":machine");
        var session = StableGuid(identity + ":session");
        var packet = new PlaybackAnalysisRequest(machine, session, identity, "", "", DateTimeOffset.MaxValue, 1, 0,
            JsonSerializer.SerializeToElement(initial), []);
        var current = PlaybackContextMapper.Map(packet, DateTimeOffset.UnixEpoch);
        var result = new JsonArray();
        JsonObject? previousView = null, previousContract = null;
        void Append(double position)
        {
            var view = initial.DeepClone().AsObject();
            Merge(view, RecordingContextAdapter.ToLegacy(current, machine));
            var contract = JsonSerializer.SerializeToNode(current, MachiningContractJson.Options)!.AsObject();
            var checkpoint = result.Count % 128 == 0;
            result.Add(checkpoint ? new JsonObject { ["position"] = position, ["context"] = view.DeepClone(), ["contract"] = contract.DeepClone() } :
                new JsonObject { ["position"] = position, ["contextChanges"] = Difference(previousView!, view), ["contractChanges"] = Difference(previousContract!, contract) });
            previousView = view; previousContract = contract;
        }
        Append(0);
        long sequence = 1;
        foreach (var annotation in annotations.OfType<JsonObject>().OrderBy(a => RecordingValue.Number(a["timestamp_seconds"]))
            .ThenBy(a => a["created_at_utc"]?.ToString(), StringComparer.Ordinal).ThenBy(a => a["id"]?.ToString(), StringComparer.Ordinal))
        {
            if (!Enum.TryParse<EventOccurrence>(annotation["occurrence"]?.ToString(), true, out var occurrence) || occurrence == EventOccurrence.Unknown) continue;
            var position = RecordingValue.Number(annotation["timestamp_seconds"]);
            var item = new MachiningEvent { MachineId = machine, DriverSessionId = session, ExecutionId = identity,
                EventId = StableGuid(annotation["id"]!.ToString()), Sequence = ++sequence,
                OccurredAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(position), Occurrence = occurrence,
                Value = annotation["value"] is null ? null : JsonSerializer.SerializeToElement(annotation["value"]) };
            var next = MachiningContextReducer.Advance(current, item);
            if (next is null) continue;
            current = next; Append(position);
        }
        return result;
    }

    /// <summary>Materializes a bounded checkpoint and its following deltas for one playback position.</summary>
    public static JsonObject At(JsonArray projections, double position)
    {
        var index = projections.Count - 1;
        while (index > 0 && RecordingValue.Number(projections[index]!["position"]) > position) index--;
        var checkpoint = index;
        while (checkpoint > 0 && projections[checkpoint]!["context"] is null) checkpoint--;
        var result = projections[checkpoint]!.DeepClone().AsObject();
        for (var item = checkpoint + 1; item <= index; item++)
        {
            Merge(result["context"]!.AsObject(), projections[item]!["contextChanges"]!.AsObject());
            Merge(result["contract"]!.AsObject(), projections[item]!["contractChanges"]!.AsObject());
        }
        return result;
    }

    /// <summary>Encodes only changed context fields between periodic complete checkpoints.</summary>
    private static JsonObject Difference(JsonObject previous, JsonObject current)
    {
        var result = new JsonObject();
        foreach (var field in current)
            if (field.Value is JsonObject nested && previous[field.Key] is JsonObject old)
            { var changes = Difference(old, nested); if (changes.Count > 0) result[field.Key] = changes; }
            else if (!JsonNode.DeepEquals(previous[field.Key], field.Value)) result[field.Key] = field.Value?.DeepClone();
        return result;
    }

    /// <summary>Preserves unrecognized legacy fields while applying canonical context field values.</summary>
    private static void Merge(JsonObject target, JsonObject changes)
    {
        foreach (var field in changes)
            if (field.Value is JsonObject nested && target[field.Key] is JsonObject current) Merge(current, nested);
            else target[field.Key] = field.Value?.DeepClone();
    }

    /// <summary>Creates stable view identities without changing the stored recording metadata.</summary>
    private static Guid StableGuid(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value))[..16]);
}
