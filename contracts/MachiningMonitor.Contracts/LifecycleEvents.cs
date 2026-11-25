using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MachiningMonitor.Contracts;

/// <summary>Creates stable atomic boundary status events alongside complete lifecycle contexts; redundant values do not generate another context.</summary>
public static class LifecycleEvents
{

    /// <summary>Uses the boundary timestamp; increasing source sequences order the simultaneous events.</summary>
    public static MachiningEvent[] StatusChanges(MachiningEvent boundary, long stateSequence, long activitySequence)
    {
        if (boundary.Occurrence is not (EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)) return [];
        var starting = boundary.Occurrence == EventOccurrence.ExecutionStarted;
        MachiningEvent Change(EventOccurrence occurrence, long sequence, object value) => new()
        {
            EventId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("lifecycle-status-v1:" + boundary.EventId + ":" + occurrence))[..16]),
            MachineId = boundary.MachineId, DriverSessionId = boundary.DriverSessionId,
            Sequence = sequence, OccurredAtUtc = boundary.OccurredAtUtc,
            ExecutionId = boundary.ExecutionId, ContextId = boundary.ContextId, ProgramName = boundary.ProgramName,
            // These are definite boundary values, not requests for randomly generated simulation data.
            Simulation = 0, Occurrence = occurrence,
            Value = JsonSerializer.SerializeToElement(value, value.GetType(), MachiningContractJson.Options),
            Notes = "Lifecycle status: " + boundary.Occurrence
        };
        return [Change(EventOccurrence.MachineStateChanged, stateSequence, starting ? MachineState.Running : MachineState.Idle),
            Change(EventOccurrence.MachineActivityChanged, activitySequence, starting ? MachineActivity.Machining : MachineActivity.Idle)];
    }
}
