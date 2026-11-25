using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Core;
using MachiningMonitor.Service.Persistence;

namespace MachiningMonitor.Service;

/// <summary>Preserves Service simulation initialization and delegates reusable context rules to Core.</summary>
public static class ContextProjection
{

    /// <summary>Validates a context patch using the shared context reducer.</summary>
    public static bool ValidPatch(JsonElement value) => MachiningContextReducer.ValidPatch(value);

    /// <summary>Reads a defined contract enum using the common numeric/name compatibility rules.</summary>
    public static bool TryEnum<T>(JsonElement? value, out T parsed) where T : struct, Enum => MachiningContextReducer.TryEnum(value, out parsed);

    /// <summary>Applies an atomic occurrence using the single shared context reducer.</summary>
    public static MachiningContext? Advance(MachiningContext current, MachiningEvent item) => MachiningContextReducer.Advance(current, item);

    /// <summary>Builds the initial execution context and preserves existing simulation materialization.</summary>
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
        var initial = start.Simulation == 1 ? (MachiningContext)SimulationData.Materialize(context) : context;
        return LifecycleContexts.ForEvent(initial, start);
    }

}
