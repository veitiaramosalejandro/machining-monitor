using System.Collections.Concurrent;
// Module: IngestionService.cs
// Shared HTTP/TCP acceptance rules: validate, authorize, and persist before acknowledging the Driver.
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Persistence;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using MachiningMonitor.Service.Recording;

namespace MachiningMonitor.Service;

/// <summary>Transport-independent result; the HTTP adapter preserves the public v65 receipts.</summary>
public sealed record IngestionResult(int Code, string? Title = null, MessageReceipt? Receipt = null, Dictionary<string, string[]>? Errors = null);

/// <summary>Identical authorization and durable acceptance for HTTP and TLS sockets.</summary>
public sealed class IngestionService(LocalInbox inbox, RecordingJournal journal)
{

    private readonly ConcurrentDictionary<Guid, (Guid Session, string Execution, long Sequence, bool Active, DateTimeOffset Received)> liveExecutions = new();

    /// <summary>Requires a start accepted in this service lifetime, rather than an unfinished historical journal row.</summary>
    public bool IsExecutionActive(MachiningContext context) => context.ExecutionId is { } execution &&
        liveExecutions.TryGetValue(context.MachineId, out var state) && state.Active && state.Execution == execution && state.Session == context.DriverSessionId;

    /// <summary>Applies the same permissions and duplicate detection even when a retry changes transport.</summary>
    public async Task<IngestionResult> ReceiveAsync(object contract, ApiClient client, CancellationToken token)
    {
        if (client.DeviceRole == "Quality" && contract is not MachiningEvent { Occurrence: EventOccurrence.QualityClassificationChanged })
            return new(403, "The control device can send only quality classification events.");
        if (client.DeviceRole != "Quality" && !client.CanConfigureRecording && contract is MachiningEvent { Occurrence: EventOccurrence.QualityClassificationChanged })
            return new(403, "Quality classification requires the control device key.");
        if (client.DeviceRole == "Quality" && contract is MachiningEvent quality)
        {
            if (!ApiSecurity.CanAccess(client, quality.MachineId)) return new(403, "This device is not authorized for the requested machine.");
            if (quality.Simulation != 0) return new(400, "Classification devices must send real classification values.");
            var current = journal.LatestContext(quality.MachineId, DateTimeOffset.UtcNow);
            // Retries retain their immutable payload and can be acknowledged after execution completion.
            if (inbox.Find(quality.EventId) is null && (current is null || !IsExecutionActive(current) || current.ExecutionId != quality.ExecutionId ||
                journal.Find(quality.MachineId, quality.ExecutionId ?? "")?.DriverEndedAtUtc is not null))
                return new(409, "There is no matching active execution for this quality event.");
        }
        var errors = ContractValidator.Validate(contract);
        if (errors.Count > 0) return new(400, "Invalid contract.", Errors: errors);
        var envelope = MessageEnvelope.Create(contract, client.Name);
        if (!ApiSecurity.CanAccess(client, envelope.MachineId)) return new(403, "This client is not authorized for the requested machine.");
        // Only explicit simulation requests are expanded; stable identities make expansion retry-safe.
        contract = SimulationData.Materialize(contract);
        envelope = MessageEnvelope.Create(contract, client.Name);
        try
        {
            // AcceptAsync returns only after the local commit: a lost response can be retried with the same ID.
            MessageEnvelope[] messages = [envelope];
            // Boundary status events are separate atomic messages, committed with the lifecycle request.
            if (contract is MachiningEvent lifecycle)
                messages = [envelope, .. SimulationData.LifecycleStatus(lifecycle).Select(item => MessageEnvelope.Create(item, "service-simulation"))];
            if (contract is MachiningEvent { Simulation: 1, Occurrence: EventOccurrence.SpindleAdjusted or EventOccurrence.FeedAdjusted } adjustment)
            {
                var context = adjustment.ContextId is { } contextId && inbox.Find(contextId) is { Message.Kind: "context" } receipt
                    ? JsonSerializer.Deserialize<MachiningContext>(receipt.Message.Payload, MessageEnvelope.Json)
                    : journal.Context(adjustment.MachineId, adjustment.DriverSessionId, adjustment.OccurredAtUtc, adjustment.ContextId);
                if (context is null || SimulationData.Reading(adjustment, context) is not { } reading)
                    return new(503, "The simulation context is not available yet; retry this event.");
                messages = [envelope, MessageEnvelope.Create(reading, "service-simulation")];
            }
            var result = (await inbox.AcceptManyAsync(messages, token))[0];
            if (result.State == "blocked") return new(409, "This message is blocked by an SQL identity conflict.");
            // Duplicate starts from an earlier lifetime must never reactivate an old execution.
            // Sequence comparison also handles concurrent start/end acknowledgments returning out of order.
            if (!result.Duplicate && contract is MachiningEvent boundary && boundary.ExecutionId is { } execution &&
                boundary.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
            {
                var transition = (Session: boundary.DriverSessionId, Execution: execution, Sequence: boundary.Sequence,
                    Active: boundary.Occurrence == EventOccurrence.ExecutionStarted, Received: result.Message.ReceivedAtUtc);
                // Keep only the latest transition per machine. A delayed end from an
                // older Driver session cannot terminate a newer production execution.
                liveExecutions.AddOrUpdate(boundary.MachineId, transition, (_, previous) =>
                    previous.Session == transition.Session
                        ? previous.Sequence < transition.Sequence && (transition.Active || previous.Execution == transition.Execution) ? transition : previous
                        : transition.Active && previous.Received <= transition.Received ? transition : previous);
            }
            return new(result.State == "stored" ? 200 : 202, Receipt: new(result.Message.MessageId, result.State, result.Duplicate, result.Message.ReceivedAtUtc));
        }
        catch (IdentityConflictException) { return new(409, "The message identifier or source sequence has already been used with different content."); }
        catch (InboxFullException) { return new(503, "The local inbox is full. Retain this message and retry later."); }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        { return new(503, "Durable local storage is unavailable. Retain this message and retry later."); }
    }
}
