// Module: ContractValidator.cs
// Validates the shared context contract and the reduced atomic event contract.
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service;

/// <summary>
/// Validates complete contexts and atomic events before durable acceptance, independently of HTTP or TLS
/// transport.
/// </summary>
public static class ContractValidator
{

    /// <summary>
    /// Returns field-level contract errors without mutating the message; an empty result permits
    /// authorization and durable acceptance to proceed.
    /// </summary>
    public static Dictionary<string, string[]> Validate(object message)
    {
        var errors = new Dictionary<string, string[]>();
        void Error(string field, string text) => errors[field] = [text];
        if (message is MachiningContext context)
        {
            if (context.Simulation is not (0 or 1)) Error("Simulation", "Use 0 for production or 1 for simulation.");
            if (context.SchemaVersion != 6) Error("SchemaVersion", "Only context schema version 6 is supported.");
            if (context.Strategy is { } strategy && !Enum.IsDefined(strategy)) Error("Strategy", "Use a defined MachiningStrategy value.");
            if (context.ContextId == Guid.Empty) Error("ContextId", "A non-empty context identifier is required.");
            ValidateCommon(context.MachineId, context.DriverSessionId, context.Sequence, context.OccurredAtUtc, context.ExecutionId, Error);
            return errors;
        }

        if (message is not MachiningEvent item)
        {
            Error("Message", "Unsupported message type.");
            return errors;
        }
        if (item.SchemaVersion != 7) Error("SchemaVersion", "Only atomic event schema version 7 is supported.");
        if (item.EventId == Guid.Empty) Error("EventId", "A non-empty event identifier is required.");
        if (item.ContextId == Guid.Empty) Error("ContextId", "Use null or a non-empty context identifier.");
        ValidateCommon(item.MachineId, item.DriverSessionId, item.Sequence, item.OccurredAtUtc, item.ExecutionId, Error);
        if (item.Simulation is not (0 or 1)) Error("Simulation", "Use 0 for production or 1 for simulation.");
        if (item.ProgramName is { Length: > 512 }) Error("ProgramName", "ProgramName must not exceed 512 characters.");
        if (!Enum.IsDefined(item.Occurrence) || item.Occurrence == EventOccurrence.Unknown)
            Error("Occurrence", "A concrete occurrence is required.");
        if (item.Occurrence == EventOccurrence.ExecutionStarted)
        {
            if (item.Value is not { ValueKind: JsonValueKind.Object }) Error("Value", "ExecutionStarted requires an initial context object.");
            else
            {
                try
                {
                    var initial = JsonSerializer.Deserialize<MachiningContext>(item.Value.Value.GetRawText(), Persistence.MessageEnvelope.Json);
                    if (initial is null || initial.MachineId != item.MachineId || initial.DriverSessionId != item.DriverSessionId ||
                        initial.ExecutionId != item.ExecutionId || initial.ContextId != item.ContextId || initial.Sequence != item.Sequence ||
                        initial.OccurredAtUtc != item.OccurredAtUtc || initial.Simulation != item.Simulation ||
                        Validate(initial).Count != 0)
                        Error("Value", "The initial context must match the start event identities and sequence.");
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException)
                { Error("Value", "The initial context is invalid."); }
            }
        }
        // Legacy completion markers remain valid; a new complete final snapshot must match its envelope.
        if (item.Occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted &&
            item.Value is { ValueKind: JsonValueKind.Object } finalValue && finalValue.TryGetProperty("contextId", out _))
        {
            try
            {
                var final = finalValue.Deserialize<MachiningContext>(MachiningContractJson.Options);
                if (final is null || final.MachineId != item.MachineId || final.DriverSessionId != item.DriverSessionId ||
                    final.ExecutionId != item.ExecutionId || final.ContextId != item.ContextId || final.Sequence != item.Sequence ||
                    final.OccurredAtUtc != item.OccurredAtUtc || final.Simulation != item.Simulation || Validate(final).Count != 0 ||
                    final.MachineState != MachineState.Idle || final.MachineActivity != MachineActivity.Idle)
                    Error("Value", "The final context must match the end event and contain both Idle values.");
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            { Error("Value", "The final context is invalid."); }
        }
        if (item.Occurrence is EventOccurrence.ContextChanged or EventOccurrence.ToolChange or EventOccurrence.ToolMeasurement &&
            item.Value is not { ValueKind: JsonValueKind.Object }) Error("Value", "This occurrence requires a context patch object.");
        else if (item.Occurrence is EventOccurrence.ContextChanged or EventOccurrence.ToolChange or EventOccurrence.ToolMeasurement &&
            item.Value is { } patch && !ContextProjection.ValidPatch(patch)) Error("Value", "The context patch is invalid.");
        var needsValue = item.Occurrence is not (EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted or EventOccurrence.ToolChange or EventOccurrence.ToolMeasurement or EventOccurrence.AlarmRaised or EventOccurrence.AlarmCleared);
        if (item.Simulation == 0 && needsValue && (item.Value is null || item.Value.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null))
            Error("Value", "An atomic event value is required.");
        if (item.Simulation == 0 && item.Value is not null)
        {
            if (item.Occurrence == EventOccurrence.MachineStateChanged && !ContextProjection.TryEnum<MachineState>(item.Value, out _)) Error("Value", "Invalid machine state.");
            if (item.Occurrence == EventOccurrence.MachineActivityChanged && !ContextProjection.TryEnum<MachineActivity>(item.Value, out _)) Error("Value", "Invalid machine activity.");
            if (item.Occurrence == EventOccurrence.QualityClassificationChanged && !ContextProjection.TryEnum<QualityClassification>(item.Value, out _)) Error("Value", "Invalid quality classification.");
        }
        if (item.Notes is { Length: > 8192 }) Error("Notes", "Notes must not exceed 8192 characters.");
        // Adjustments are override percentages, not spindle rpm or feed units.
        if (item.Simulation == 0 && item.Occurrence is EventOccurrence.SpindleAdjusted or EventOccurrence.FeedAdjusted)
        {
            if (item.Value is not { ValueKind: JsonValueKind.Number } percent || !percent.TryGetDouble(out var number) ||
                !double.IsFinite(number) || number < 0 || number > 150)
                Error("Value", "An adjustment must be a numeric percentage between 0 and 150; 100 means programmed value.");
        }
        if (item.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted or EventOccurrence.QualityClassificationChanged)
            if (string.IsNullOrWhiteSpace(item.ExecutionId)) Error("ExecutionId", "ExecutionId is required for this occurrence.");
        return errors;
    }

    /// <summary>
    /// Checks machine/session identity, positive source sequence, UTC observation time and execution
    /// identifier constraints shared by contexts and events.
    /// </summary>
    private static void ValidateCommon(Guid machine, Guid session, long sequence, DateTimeOffset occurredAt, string? execution, Action<string, string> error)
    {
        if (machine == Guid.Empty) error("MachineId", "A non-empty machine GUID is required.");
        if (session == Guid.Empty) error("DriverSessionId", "A non-empty session identifier is required.");
        if (sequence <= 0) error("Sequence", "Sequence must be positive.");
        if (occurredAt == default || occurredAt.Offset != TimeSpan.Zero) error("OccurredAtUtc", "A UTC timestamp with zero offset is required.");
        if (execution is { Length: > 256 }) error("ExecutionId", "ExecutionId must not exceed 256 characters.");
    }
}
