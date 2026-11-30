using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service;

/// <summary>Projects isolated playback snapshots and occurrences onto the same device frames as live Drivers.</summary>
internal sealed class PlaybackDeviceDelivery
{
    private MachiningContext? previous;
    private long packetSequence;
    private long eventSequence;
    private bool completed;
    private bool lifecycleEndSent;

    /// <summary>Queues one accepted timeline packet once, independently of Analyzer retries and readiness.</summary>
    public void Deliver(DriverSocketServer? devices, MachiningContext context, long sequence, JsonElement[] events, bool final = false)
    {
        if (completed || sequence <= packetSequence) return;
        var initial = previous is null;
        // Refresh the current snapshot on each new packet so a newly connected
        // device, or one whose playback option was enabled, receives current data.
        devices?.SendControlDeviceData(context.MachineId, JsonSerializer.SerializeToElement(new { kind = "context", context }, SocketProtocol.Json), true);
        void Event(EventOccurrence occurrence, JsonElement? value, string identity)
        {
            var item = new MachiningEvent { EventId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(context.DriverSessionId+":"+identity))[..16]),
                MachineId = context.MachineId, DriverSessionId = context.DriverSessionId, Sequence = ++eventSequence,
                OccurredAtUtc = context.OccurredAtUtc, ExecutionId = context.ExecutionId, ProgramName = context.ProgramName,
                Simulation = context.Simulation, ContextId = context.ContextId, Occurrence = occurrence, Value = value, Notes = "RecordingManager playback" };
            devices?.SendControlDeviceData(context.MachineId, JsonSerializer.SerializeToElement(new { kind = "event", @event = item }, SocketProtocol.Json), true);
        }
        if (initial) Event(EventOccurrence.ExecutionStarted, JsonSerializer.SerializeToElement(context, SocketProtocol.Json), "start");
        var stateSent = false; var activitySent = false; var index = 0;
        foreach (var source in events)
        {
            index++;
            if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty("occurrence", out var label)) continue;
            EventOccurrence occurrence;
            if (label.ValueKind == JsonValueKind.String) { if (!Enum.TryParse(label.GetString(), true, out occurrence)) continue; }
            else if (label.ValueKind == JsonValueKind.Number && label.TryGetInt32(out var number)) occurrence = (EventOccurrence)number; else continue;
            if (!Enum.IsDefined(occurrence) || occurrence is EventOccurrence.Unknown or EventOccurrence.ExecutionStarted) continue;
            if (occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
            {
                if (!lifecycleEndSent) { Event(occurrence, null, sequence+":recorded-end"); lifecycleEndSent = true; }
                continue;
            }
            JsonElement? value = source.TryGetProperty("value", out var raw) ? raw.Clone() : null;
            if (occurrence == EventOccurrence.MachineStateChanged)
            {
                if (value is { ValueKind: JsonValueKind.String } text)
                {
                    if (!Enum.TryParse<MachineState>(text.GetString(), true, out var state) || !Enum.IsDefined(state)) continue;
                    value = JsonSerializer.SerializeToElement(state, SocketProtocol.Json);
                }
                else if (value is not {} numberValue || numberValue.ValueKind != JsonValueKind.Number || !numberValue.TryGetInt32(out var numberState) || !Enum.IsDefined((MachineState)numberState)) continue;
                stateSent = true;
            }
            if (occurrence == EventOccurrence.MachineActivityChanged)
            {
                if (value is { ValueKind: JsonValueKind.String } text)
                {
                    if (!Enum.TryParse<MachineActivity>(text.GetString(), true, out var activity) || !Enum.IsDefined(activity)) continue;
                    value = JsonSerializer.SerializeToElement(activity, SocketProtocol.Json);
                }
                else if (value is not {} numberValue || numberValue.ValueKind != JsonValueKind.Number || !numberValue.TryGetInt32(out var numberActivity) || !Enum.IsDefined((MachineActivity)numberActivity)) continue;
                activitySent = true;
            }
            Event(occurrence, value, sequence+":recorded:"+index);
        }
        if (final && !lifecycleEndSent) { Event(EventOccurrence.ExecutionCompleted, null, "end"); lifecycleEndSent = true; }
        if (!stateSent && (initial || previous!.MachineState != context.MachineState)) Event(EventOccurrence.MachineStateChanged, JsonSerializer.SerializeToElement(context.MachineState, SocketProtocol.Json), sequence+":state");
        if (!activitySent && (initial || previous!.MachineActivity != context.MachineActivity)) Event(EventOccurrence.MachineActivityChanged, JsonSerializer.SerializeToElement(context.MachineActivity, SocketProtocol.Json), sequence+":activity");
        if (final) completed = true;
        previous = context; packetSequence = sequence;
    }
}
