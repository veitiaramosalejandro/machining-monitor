// Module: IngestionService.cs
// Shared HTTP/TCP acceptance rules: validate, authorize, and persist before acknowledging the Driver.
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Persistence;
using Microsoft.Data.Sqlite;

namespace MachiningMonitor.Service;

/// <summary>Transport-independent result; the HTTP adapter preserves the public v65 receipts.</summary>
public sealed record IngestionResult(int Code, string? Title = null, MessageReceipt? Receipt = null, Dictionary<string, string[]>? Errors = null);

/// <summary>Identical authorization and durable acceptance for HTTP and TLS sockets.</summary>
public sealed class IngestionService(LocalInbox inbox)
{
    /// <summary>Applies the same permissions and duplicate detection even when a retry changes transport.</summary>
    public async Task<IngestionResult> ReceiveAsync(object contract, ApiClient client, CancellationToken token)
    {
        var errors = ContractValidator.Validate(contract);
        if (errors.Count > 0) return new(400, "Invalid contract.", Errors: errors);
        var envelope = MessageEnvelope.Create(contract, client.Name);
        if (!ApiSecurity.CanAccess(client, envelope.MachineId)) return new(403, "This client is not authorized for the requested machine.");
        if (contract is MachiningEvent { ClassificationSource: { } source } && !client.QualitySources.Contains(source))
            return new(403, "This client is not authorized for this quality assessment source.");
        try
        {
            // AcceptAsync returns only after the local commit: a lost response can be retried with the same ID.
            var result = await inbox.AcceptAsync(envelope, token);
            if (result.State == "blocked") return new(409, "This message is blocked by an SQL identity conflict.");
            return new(result.State == "stored" ? 200 : 202, Receipt: new(result.Message.MessageId, result.State, result.Duplicate, result.Message.ReceivedAtUtc));
        }
        catch (IdentityConflictException) { return new(409, "The message identifier or source sequence has already been used with different content."); }
        catch (InboxFullException) { return new(503, "The local inbox is full. Retain this message and retry later."); }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        { return new(503, "Durable local storage is unavailable. Retain this message and retry later."); }
    }
}
