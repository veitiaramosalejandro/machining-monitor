using System.Text.Json;

namespace MachiningMonitor.Contracts;

/// <summary>Creates complete, retry-stable snapshots for execution boundary events.</summary>
public static class LifecycleContexts
{

    /// <summary>
    /// Clones the current machining data, applies the boundary identity and timestamp, and sets
    /// Running/Machining at start or Idle/Idle at end.
    /// </summary>
    public static MachiningContext ForEvent(MachiningContext current, MachiningEvent item)
    {
        var next = JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(current, MachiningContractJson.Options), MachiningContractJson.Options)!;
        next.MachineId = item.MachineId; next.DriverSessionId = item.DriverSessionId;
        next.ContextId = item.ContextId ?? current.ContextId; next.ExecutionId = item.ExecutionId;
        next.Sequence = item.Sequence; next.OccurredAtUtc = item.OccurredAtUtc; next.Simulation = item.Simulation;
        var starting = item.Occurrence == EventOccurrence.ExecutionStarted;
        if (starting && !string.IsNullOrWhiteSpace(item.ProgramName)) next.ProgramName = item.ProgramName;
        next.MachineState = starting ? MachineState.Running : MachineState.Idle;
        next.MachineActivity = starting ? MachineActivity.Machining : MachineActivity.Idle;
        return next;
    }
}
