using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Persistence;

namespace MachiningMonitor.Checks;

/// <summary>
/// Contains contract and context-projection checks for explicit simulated Driver requests and generated
/// readings.
/// </summary>
internal static partial class Program
{

    /// <summary>Checks production isolation, deterministic simulation, lifecycle, and program propagation.</summary>
    private static void CheckSimulation()
    {
        var context = Context();
        Check(ReferenceEquals(context, SimulationData.Materialize(context)), "Production contexts are never synthesized.");
        context.Simulation = 1;
        var generated = (MachiningContext)SimulationData.Materialize(context);
        Check(generated.ProgramName == context.ProgramName && generated.ContextId == context.ContextId, "Simulation preserves program and context identity.");
        Check(generated.Tool is not null && generated.ProgrammedFeedMmPerMin is not null, "Service creates context fields.");
        Check(JsonSerializer.Serialize(generated) == JsonSerializer.Serialize(SimulationData.Materialize(context)), "Context retries are deterministic.");
        var request = new MachiningEvent
        {
            EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId,
            Sequence = 2, OccurredAtUtc = At, ExecutionId = context.ExecutionId, ProgramName = context.ProgramName,
            Simulation = 1, Occurrence = EventOccurrence.FeedAdjusted
        };
        Check(ContractValidator.Validate(request).Count == 0, "Simulation request can omit value.");
        var result = (MachiningEvent)SimulationData.Materialize(request);
        Check(result.Value?.ValueKind is JsonValueKind.Number or JsonValueKind.String, "Service generates numeric or enum event data.");
        foreach (var occurrence in new[] { EventOccurrence.FeedAdjusted, EventOccurrence.SpindleAdjusted })
        {
            var adjustment = new MachiningEvent
            {
                EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId,
                Sequence = 10, OccurredAtUtc = At, ExecutionId = context.ExecutionId,
                Occurrence = occurrence, Simulation = 1, Value = JsonSerializer.SerializeToElement(120)
            };
            var reading = SimulationData.Reading(adjustment, generated)!;
            var baseline = occurrence == EventOccurrence.FeedAdjusted ? generated.ProgrammedFeedMmPerMin : generated.ProgrammedSpindleRpm;
            Check(reading.OccurredAtUtc == adjustment.OccurredAtUtc, "Adjustment and read value share the source instant.");
            Check(reading.EventId != adjustment.EventId && reading.DriverSessionId != adjustment.DriverSessionId, "Derived reading has collision-free identity.");
            Check(Math.Abs(reading.Value!.Value.GetDouble() - baseline!.Value * 1.2) < 0.000001, "Read value is programmed value times percentage.");
            Check(JsonSerializer.Serialize(reading) == JsonSerializer.Serialize(SimulationData.Reading(adjustment, generated)), "Reading retries are deterministic.");
        }
        var generatedOccurrences = new HashSet<EventOccurrence>();
        for (var i = 0; i < 200; i++)
        {
            var sampled = (MachiningEvent)SimulationData.Materialize(new MachiningEvent
            {
                EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId,
                Sequence = 100 + i, OccurredAtUtc = At, Occurrence = EventOccurrence.FeedAdjusted, Simulation = 1
            });
            generatedOccurrences.Add(sampled.Occurrence);
            if (sampled.Occurrence is EventOccurrence.MachineStateChanged or EventOccurrence.MachineActivityChanged)
            {
                var companions = SimulationData.LifecycleStatus(sampled);
                Check(companions.Length == 1, "Each intermediate status transition has an atomic companion.");
                var pair = new[] { sampled, companions[0] };
                var pairState = Enum.Parse<MachineState>(pair.Single(item => item.Occurrence == EventOccurrence.MachineStateChanged).Value!.Value.GetString()!);
                var pairActivity = Enum.Parse<MachineActivity>(pair.Single(item => item.Occurrence == EventOccurrence.MachineActivityChanged).Value!.Value.GetString()!);
                Check(pairState == MachineState.Running
                    ? pairActivity is MachineActivity.Machining or MachineActivity.WarmUp or MachineActivity.ToolChange or MachineActivity.ToolMeasurement
                    : pairActivity == MachineActivity.Idle, "Simulated state and activity are coherent.");
                Check(companions[0].OccurredAtUtc == sampled.OccurredAtUtc && companions[0].EventId != sampled.EventId, "Atomic companions share time, not identity.");
                Check(JsonSerializer.Serialize(companions) == JsonSerializer.Serialize(SimulationData.LifecycleStatus(sampled)), "Coherent transitions remain deterministic on retry.");
            }
            if (sampled.Occurrence is EventOccurrence.MachineStateChanged)
                Check(Enum.TryParse<MachineState>(sampled.Value!.Value.GetString(), out var state) && Enum.IsDefined(state), "Generated controller state is valid.");
            if (sampled.Occurrence is EventOccurrence.MachineActivityChanged)
                Check(Enum.TryParse<MachineActivity>(sampled.Value!.Value.GetString(), out var activity) && Enum.IsDefined(activity), "Generated activity is valid.");
            if (sampled.Occurrence is EventOccurrence.FeedAdjusted or EventOccurrence.SpindleAdjusted)
                Check(sampled.Value!.Value.GetDouble() is >= 0 and <= 150, "Simulated override stays within percentage range.");
        }
        Check(generatedOccurrences.Contains(EventOccurrence.MachineStateChanged) && generatedOccurrences.Contains(EventOccurrence.MachineActivityChanged), "Simulation covers both status columns.");
        Check(result.ProgramName == request.ProgramName && result.EventId == request.EventId, "Event identity and program preserved.");
        Check(MessageEnvelope.Create(result, "test").Payload == MessageEnvelope.Create(SimulationData.Materialize(request), "test").Payload, "Event retransmission remains identical.");
        var production = new MachiningEvent
        {
            EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId,
            Sequence = 3, OccurredAtUtc = At, ExecutionId = context.ExecutionId,
            Occurrence = EventOccurrence.ExecutionStarted, ProgramName = "REAL.NC"
        };
        Check(production.Simulation == 0 && ReferenceEquals(production, SimulationData.Materialize(production)), "Production is default and untouched.");
        Check(ContractValidator.Validate(production).Count == 0, "Production start needs no value.");
        Check(SimulationData.LifecycleStatus(production).Length == 0, "Production never synthesizes status changes.");
        var simulatedStart = new MachiningEvent
        {
            EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId,
            Sequence = 20, OccurredAtUtc = At, ExecutionId = context.ExecutionId, Simulation = 1,
            Occurrence = EventOccurrence.ExecutionStarted
        };
        var statusChanges = SimulationData.LifecycleStatus(simulatedStart);
        Check(statusChanges.Length == 0, "Starting data reception does not synthesize machine state or activity.");
        Check(SimulationData.LifecycleStatus(new MachiningEvent
        {
            EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId,
            Sequence = 21, OccurredAtUtc = At, ExecutionId = context.ExecutionId,
            Simulation = 1, Occurrence = EventOccurrence.ExecutionCompleted
        }).Length == 0,
            "Ending data reception does not synthesize machine state or activity.");
        // Verify the real recording exporter, without requiring a camera or audio source.
        var folder = Path.Combine(Path.GetTempPath(), "MachiningMonitor-Simulation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var journal = new MachiningMonitor.Service.Recording.RecordingJournal(
                Microsoft.Extensions.Options.Options.Create(new IngestionOptions { DataDirectory = folder }));
            var snapshot = new MachiningContext
            {
                ContextId = production.EventId, MachineId = production.MachineId,
                DriverSessionId = production.DriverSessionId, Sequence = 1, OccurredAtUtc = At,
                ExecutionId = production.ExecutionId, ProgramName = production.ProgramName
            };
            journal.SaveContext(snapshot);
            using (var inbox = new LocalInbox(Microsoft.Extensions.Options.Options.Create(new IngestionOptions { DataDirectory = folder })))
            {
                var first = MessageEnvelope.Create(request, "test");
                var second = MessageEnvelope.Create(production, "test");
                var accepted = inbox.AcceptManyAsync([first, second], CancellationToken.None).GetAwaiter().GetResult();
                Check(accepted.Length == 2 && !accepted[0].Duplicate && !accepted[1].Duplicate, "Batch stores both messages.");
                var retried = inbox.AcceptManyAsync([first, second], CancellationToken.None).GetAwaiter().GetResult();
                Check(retried.All(x => x.Duplicate), "Batch retries do not duplicate either event.");
                var ingestion = new IngestionService(inbox, journal);
                var client = new ApiClient { Name = "simulation-check", MachineIds = [context.MachineId] };
                for (var i = 0; i < 50; i++)
                {
                    var transitionRequest = new MachiningEvent
                    {
                        EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId,
                        Sequence = 1000 + i, OccurredAtUtc = At.AddSeconds(1 + i / 100.0), ExecutionId = context.ExecutionId,
                        Simulation = 1, Occurrence = EventOccurrence.FeedAdjusted
                    };
                    var transition = (MachiningEvent)SimulationData.Materialize(transitionRequest);
                    if (transition.Occurrence is not (EventOccurrence.MachineStateChanged or EventOccurrence.MachineActivityChanged)) continue;
                    var acceptedTransition = ingestion.ReceiveAsync(transitionRequest, client, CancellationToken.None).GetAwaiter().GetResult();
                    Check(acceptedTransition.Code == 202, "Ingestion accepts a coherent status transition.");
                    var companion = SimulationData.LifecycleStatus(transition).Single();
                    var primaryReceipt = inbox.Find(transition.EventId)!;
                    var companionReceipt = inbox.Find(companion.EventId)!;
                    Check(primaryReceipt is not null && companionReceipt is not null, "Both status events are durable before acknowledgment.");
                    journal.SaveMessage(primaryReceipt!.Message, production.ExecutionId!);
                    journal.SaveMessage(companionReceipt!.Message, production.ExecutionId!);
                    var retryTransition = ingestion.ReceiveAsync(transitionRequest, client, CancellationToken.None).GetAwaiter().GetResult();
                    Check(retryTransition.Receipt?.Duplicate == true, "Coherent status request is idempotent through ingestion.");
                }
                var conflict = MessageEnvelope.Create(new MachiningEvent
                {
                    EventId = Guid.NewGuid(), MachineId = production.MachineId, DriverSessionId = production.DriverSessionId,
                    Sequence = production.Sequence, OccurredAtUtc = At, Occurrence = EventOccurrence.ExecutionCompleted,
                    ExecutionId = production.ExecutionId
                }, "test");
                var uncommitted = MessageEnvelope.Create(new MachiningEvent
                {
                    EventId = Guid.NewGuid(), MachineId = production.MachineId, DriverSessionId = Guid.NewGuid(),
                    Sequence = 1, OccurredAtUtc = At, Occurrence = EventOccurrence.ExecutionStarted, ExecutionId = production.ExecutionId
                }, "test");
                try { inbox.AcceptManyAsync([uncommitted, conflict], CancellationToken.None).GetAwaiter().GetResult(); throw new InvalidOperationException("Conflict accepted"); }
                catch (IdentityConflictException) { Check(inbox.Find(uncommitted.MessageId) is null, "Batch conflict rolls back the first event."); }
            }
            journal.SaveMessage(MessageEnvelope.Create(production, "test"), production.ExecutionId!);
            foreach (var change in statusChanges)
                journal.SaveMessage(MessageEnvelope.Create(change, "service-simulation"), production.ExecutionId!);
            var recording = new MachiningMonitor.Service.Recording.ExecutionRecording
            {
                MachineId = production.MachineId, DriverSessionId = production.DriverSessionId,
                ExecutionId = production.ExecutionId!, StartEventId = production.EventId,
                DriverStartedAtUtc = At, Folder = folder, DurationSeconds = 10
            };
            MachiningMonitor.Service.Recording.RecordingArtifacts.Write(recording,
                new MachiningMonitor.Service.Recording.MachineRecordingConfiguration { Mode = "AUDIO" }, journal);
            using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "metadata.json")));
            using var contexts = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "contexts.json")));
            Check(metadata.RootElement.GetProperty("ProgramName").GetString() == "REAL.NC", "Program name exported to metadata.");
            Check(contexts.RootElement.GetProperty("contexts")[0].GetProperty("context").GetProperty("ProgramName").GetString() == "REAL.NC", "Program name exported to recording context.");
            using var events = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "events.json")));
            var exportedStatus = events.RootElement.GetProperty("annotations").EnumerateArray()
                .Where(item => item.GetProperty("occurrence").GetString() is "MachineStateChanged" or "MachineActivityChanged").ToArray();
            Check(exportedStatus.Count(item => item.GetProperty("timestamp_seconds").GetDouble() == 0) == 2, "Both initial status changes reach the PowerShell timeline at zero.");
            var transitionGroups = exportedStatus.Where(item => item.GetProperty("timestamp_seconds").GetDouble() > 0)
                .GroupBy(item => item.GetProperty("timestamp_seconds").GetDouble()).ToArray();
            Check(transitionGroups.Length > 0, "Intermediate status transitions are exported for PowerShell.");
            foreach (var group in transitionGroups)
            {
                Check(group.Count() == 2, "Each PowerShell timestamp contains both status dimensions.");
                var stateValue = group.Single(item => item.GetProperty("occurrence").GetString() == "MachineStateChanged").GetProperty("value").GetString();
                var activityValue = group.Single(item => item.GetProperty("occurrence").GetString() == "MachineActivityChanged").GetProperty("value").GetString();
                Check(stateValue == "Running" ? activityValue is "Machining" or "WarmUp" or "ToolChange" or "ToolMeasurement" : activityValue == "Idle", "Exported state/activity pair is coherent.");
            }
        }
        finally { Directory.Delete(folder, true); }
        Check(ContractValidator.Validate(new MachiningEvent
        {
            EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId,
            Sequence = 4, OccurredAtUtc = At, Simulation = 2, Occurrence = EventOccurrence.FeedAdjusted
        }).ContainsKey("Simulation"), "Invalid simulation modes are rejected.");
    }
}
