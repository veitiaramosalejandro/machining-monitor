using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Persistence;

namespace MachiningMonitor.Service;

/// <summary>Rebuilds one execution's context deterministically from its ordered occurrences.</summary>
public static class ContextProjection
{
    private static readonly HashSet<string> PatchFields = typeof(MachiningContext).GetProperties()
        .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
        .Where(name => name is not ("schemaVersion" or "simulation" or "contextId" or "machineId" or
            "driverSessionId" or "sequence" or "occurredAtUtc" or "executionId"))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool ValidPatch(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var patch = JsonNode.Parse(value.GetRawText())!.AsObject();
        if (patch.Count == 0 || patch.Any(field => !PatchFields.Contains(field.Key))) return false;
        try
        {
            var sample = new MachiningContext
            {
                ContextId = Guid.NewGuid(), MachineId = Guid.NewGuid(), DriverSessionId = Guid.NewGuid(),
                Sequence = 1, OccurredAtUtc = DateTimeOffset.UtcNow
            };
            var node = JsonSerializer.SerializeToNode(sample, MessageEnvelope.Json)!.AsObject();
            foreach (var field in patch) node[field.Key] = field.Value?.DeepClone();
            return node.Deserialize<MachiningContext>(MessageEnvelope.Json) is not null;
        }
        catch (JsonException) { return false; }
    }

    public static MachiningContext Initial(MachiningEvent start)
    {
        if (start.Occurrence != EventOccurrence.ExecutionStarted || start.Value is not { ValueKind: JsonValueKind.Object })
            throw new ArgumentException("ExecutionStarted requires an initial context.");
        var context = start.Value.Value.Deserialize<MachiningContext>(MessageEnvelope.Json)
            ?? throw new ArgumentException("The initial context is invalid.");
        context.MachineId = start.MachineId;
        context.DriverSessionId = start.DriverSessionId;
        context.ContextId = start.ContextId ?? start.EventId;
        context.ExecutionId = start.ExecutionId;
        context.Sequence = start.Sequence;
        context.OccurredAtUtc = start.OccurredAtUtc;
        context.Simulation = start.Simulation;
        return start.Simulation == 1 ? (MachiningContext)SimulationData.Materialize(context) : context;
    }

    public static bool TryEnum<T>(JsonElement? value, out T parsed) where T : struct, Enum
    {
        parsed = default;
        if (value is null) return false;
        try { parsed = value.Value.Deserialize<T>(MachiningContractJson.Options); return Enum.IsDefined(parsed); }
        catch (JsonException) { return false; }
    }

    public static MachiningContext? Advance(MachiningContext current, MachiningEvent item)
    {
        if (item.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
            return null;
        if (item.MachineId != current.MachineId || item.DriverSessionId != current.DriverSessionId || item.ExecutionId != current.ExecutionId)
            return null;
        var next = JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(current, MessageEnvelope.Json), MessageEnvelope.Json)!;
        var value = item.Value;
        double? Number() => value is { ValueKind: JsonValueKind.Number } number && number.TryGetDouble(out var parsed) && double.IsFinite(parsed) ? parsed : null;
        switch (item.Occurrence)
        {
            case EventOccurrence.FeedAdjusted:
                next.FeedOverridePercent = Number();
                next.AdjustedFeedMmPerMin = next.ProgrammedFeedMmPerMin * Number() / 100;
                break;
            case EventOccurrence.SpindleAdjusted:
                next.SpindleOverridePercent = Number();
                next.AdjustedSpindleRpm = next.ProgrammedSpindleRpm * Number() / 100;
                break;
            case EventOccurrence.ActualFeedRateChanged: next.ActualFeedMmPerMin = Number(); break;
            case EventOccurrence.ActualSpindleSpeedChanged: next.ActualSpindleRpm = Number(); break;
            case EventOccurrence.SPowerChanged: next.SPowerPercent = Number(); break;
            case EventOccurrence.WPowerChanged: next.WPowerPercent = Number(); break;
            case EventOccurrence.ToolUsageTimeChanged: next.ToolUsageTimeMinutes = Number(); break;
            case EventOccurrence.AlarmRaised: next.MachineState = MachineState.Alarm; break;
            case EventOccurrence.AlarmCleared: next.MachineState = null; break;
            case EventOccurrence.MachineStateChanged:
                if (TryEnum<MachineState>(value, out var state)) next.MachineState = state;
                else return null;
                break;
            case EventOccurrence.MachineActivityChanged:
                if (TryEnum<MachineActivity>(value, out var activity)) next.MachineActivity = activity;
                else return null;
                break;
            case EventOccurrence.QualityClassificationChanged:
                if (TryEnum<QualityClassification>(value, out var quality)) next.QualityClassification = quality;
                else return null;
                break;
            case EventOccurrence.ContextChanged or EventOccurrence.ToolChange or EventOccurrence.ToolMeasurement:
                if (value is not { ValueKind: JsonValueKind.Object }) return null;
                var patch = JsonNode.Parse(value.Value.GetRawText())!.AsObject();
                if (patch.Count == 0 || patch.Any(field => !PatchFields.Contains(field.Key))) return null;
                var node = JsonSerializer.SerializeToNode(next, MessageEnvelope.Json)!.AsObject();
                foreach (var field in patch) node[field.Key] = field.Value?.DeepClone();
                next = node.Deserialize<MachiningContext>(MessageEnvelope.Json)!;
                break;
            default: return null;
        }
        if (item.Occurrence is EventOccurrence.FeedAdjusted or EventOccurrence.SpindleAdjusted or EventOccurrence.ActualFeedRateChanged or
            EventOccurrence.ActualSpindleSpeedChanged or EventOccurrence.SPowerChanged or EventOccurrence.WPowerChanged or EventOccurrence.ToolUsageTimeChanged && Number() is null)
            return null;
        next.ContextId = item.EventId;
        next.Sequence = item.Sequence;
        next.OccurredAtUtc = item.OccurredAtUtc;
        return next;
    }
}
