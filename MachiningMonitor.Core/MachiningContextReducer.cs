using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Core;

/// <summary>Rebuilds one execution's context deterministically from its ordered occurrences.</summary>
public static class MachiningContextReducer
{
    
    /// <summary>Exposes the canonical editable field names without duplicating patch rules in user interfaces.</summary>
    public static IReadOnlySet<string> AllowedPatchFields => PatchFields;
    private static readonly HashSet<string> PatchFields = typeof(MachiningContext).GetProperties()
        .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
        .Where(name => name is not ("schemaVersion" or "simulation" or "contextId" or "machineId" or
            "driverSessionId" or "sequence" or "occurredAtUtc" or "executionId"))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Checks that a partial context contains only supported fields and valid contract values.</summary>
    public static bool ValidPatch(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var patch = JsonNode.Parse(value.GetRawText())!.AsObject();
        var hadSuspended = patch.Any(field=>MachiningContextCompatibility.IsSuspended(field.Key));
        MachiningContextCompatibility.RemoveSuspended(patch);
        if (patch.Count == 0) return hadSuspended;
        if (patch.Any(field => !PatchFields.Contains(field.Key))) return false;
        try
        {
            var sample = new MachiningContext
            {
                ContextId = Guid.NewGuid(), MachineId = Guid.NewGuid(), DriverSessionId = Guid.NewGuid(),
                Sequence = 1, OccurredAtUtc = DateTimeOffset.UtcNow
            };
            var node = JsonSerializer.SerializeToNode(sample, MachiningContractJson.Options)!.AsObject();
            foreach (var field in patch) node[field.Key] = field.Value?.DeepClone();
            return node.Deserialize<MachiningContext>(MachiningContractJson.Options) is not null;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Reads a defined contract enum from a named or numeric JSON value.</summary>
    public static bool TryEnum<T>(JsonElement? value, out T parsed) where T : struct, Enum
    {
        parsed = default;
        if (value is null) return false;
        try { parsed = value.Value.Deserialize<T>(MachiningContractJson.Options); return Enum.IsDefined(parsed); }
        catch (JsonException) { return false; }
    }

    /// <summary>Advances validated events; quality events may use an independent authorized device session within the same machine and execution.</summary>
    public static MachiningContext? Advance(MachiningContext current, MachiningEvent item)
    {
        if (item.MachineId != current.MachineId || (item.DriverSessionId != current.DriverSessionId && item.Occurrence != EventOccurrence.QualityClassificationChanged) || item.ExecutionId != current.ExecutionId)
            return null;
        if (item.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
        {
            if (item.Value is not { ValueKind: JsonValueKind.Object } snapshot || !snapshot.TryGetProperty("contextId", out _)) return null;
            try
            {
                // Completion is a lifecycle transition, not a replacement of machining values.
                // In simulation the Driver never possessed the Service-generated full context.
                var context = item.Occurrence == EventOccurrence.ExecutionStarted
                    ? snapshot.Deserialize<MachiningContext>(MachiningContractJson.Options) : current;
                if (context is null) return null;
                var boundary = LifecycleContexts.ForEvent(context, item);
                // Derived final snapshots need their own journal identity, as with ordinary events.
                // The envelope's ContextId still identifies the Driver snapshot it refers to.
                if (item.Occurrence != EventOccurrence.ExecutionStarted) boundary.ContextId = item.EventId;
                return boundary;
            }
            catch (JsonException) { return null; }
        }
        var next = JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(current, MachiningContractJson.Options), MachiningContractJson.Options)!;
        var value = item.Value;
        double? Number() => value is { ValueKind: JsonValueKind.Number } number && number.TryGetDouble(out var parsed) && double.IsFinite(parsed) ? parsed : null;
        switch (item.Occurrence)
        {
            case EventOccurrence.FeedAdjusted:
                next.FeedOverridePercent = Number();
                // Suspended with MachiningContext.AdjustedFeedMmPerMin:
                // next.AdjustedFeedMmPerMin = next.ProgrammedFeedMmPerMin * Number() / 100;
                break;
            case EventOccurrence.SpindleAdjusted:
                next.SpindleOverridePercent = Number();
                // Suspended with MachiningContext.AdjustedSpindleRpm:
                // next.AdjustedSpindleRpm = next.ProgrammedSpindleRpm * Number() / 100;
                break;
            case EventOccurrence.ActualFeedRateChanged: next.ActualFeedMmPerMin = Number(); break;
            case EventOccurrence.ActualSpindleSpeedChanged: next.ActualSpindleRpm = Number(); break;
            case EventOccurrence.SPowerChanged: next.SPowerPercent = Number(); break;
            case EventOccurrence.WPowerChanged: next.WPowerPercent = Number(); break;
            case EventOccurrence.ToolUsageTimeChanged: next.ToolUsageTimeMinutes = Number(); break;
            case EventOccurrence.AlarmRaised: next.MachineState = MachineState.Alarm; break;
            case EventOccurrence.AlarmCleared: next.MachineState = null; break;
            case EventOccurrence.MachineStateChanged:
                if (TryEnum<MachineState>(value, out var state)) { if (current.MachineState == state) return null; next.MachineState = state; }
                else return null;
                break;
            case EventOccurrence.MachineActivityChanged:
                if (TryEnum<MachineActivity>(value, out var activity)) { if (current.MachineActivity == activity) return null; next.MachineActivity = activity; }
                else return null;
                break;
            case EventOccurrence.QualityClassificationChanged:
                if (TryEnum<QualityClassification>(value, out var quality)) next.QualityClassification = quality;
                else return null;
                break;
            case EventOccurrence.ContextChanged or EventOccurrence.ToolChange or EventOccurrence.ToolMeasurement:
                if (value is not { ValueKind: JsonValueKind.Object }) return null;
                var patch = JsonNode.Parse(value.Value.GetRawText())!.AsObject();
                MachiningContextCompatibility.RemoveSuspended(patch);
                if (patch.Count == 0 || patch.Any(field => !PatchFields.Contains(field.Key))) return null;
                var node = JsonSerializer.SerializeToNode(next, MachiningContractJson.Options)!.AsObject();
                foreach (var field in patch) node[field.Key] = field.Value?.DeepClone();
                next = node.Deserialize<MachiningContext>(MachiningContractJson.Options)!;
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
