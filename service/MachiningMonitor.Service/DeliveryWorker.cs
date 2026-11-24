// Module: DeliveryWorker.cs
// Transfers durable local messages to SQL Server, retries failures, and maintains delivery diagnostics.
using MachiningMonitor.Service.Persistence;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Service;

/// <summary>Retries SQL delivery from the durable inbox; identity conflicts are retained for operator review.</summary>
public sealed class DeliveryWorker(LocalInbox inbox, SqlStore store, IOptions<IngestionOptions> options, DeliveryHealth health, ILogger<DeliveryWorker> logger) : BackgroundService
{

    /// <summary>Delivers pending batches until shutdown, marking committed messages stored and conflicting identities blocked.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var batch = inbox.Pending(options.Value.BatchSize);
                foreach (var message in batch)
                {
                    try
                    {
                        await store.StoreAsync(message, stoppingToken);
                        inbox.SetState(message.MessageId, "stored");
                        health.MarkSuccess();
                    }
                    catch (IdentityConflictException)
                    {
                        inbox.SetState(message.MessageId, "blocked");
                        logger.LogError("SQL identity conflict for message {MessageId}; message retained as blocked.", message.MessageId);
                    }
                }

                if (batch.Count == options.Value.BatchSize)
                    continue;
            }
            catch (OperationCanceledException)when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                health.MarkFailure();
                // Do not log connection strings, credentials, SQL text, or CNC payloads.
                logger.LogWarning("SQL delivery or local inbox access failed ({FailureType}); pending messages retained.", exception.GetType().Name);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(options.Value.DeliveryIntervalSeconds), stoppingToken);
            }
            catch (OperationCanceledException)when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}

/// <summary>Exposes delivery timestamps without leaking database connection details.</summary>
public sealed class DeliveryHealth
{
    private readonly object gate = new();
    private DateTimeOffset? success;
    private DateTimeOffset? failure;

    /// <summary>Records the UTC time of the latest confirmed SQL delivery.</summary>
    public void MarkSuccess()
    {
        lock (gate)
            success = DateTimeOffset.UtcNow;
    }

    /// <summary>Records the UTC time of the latest delivery or inbox access failure.</summary>
    public void MarkFailure()
    {
        lock (gate)
            failure = DateTimeOffset.UtcNow;
    }

    /// <summary>Returns a consistent, thread-safe snapshot of the delivery diagnostic timestamps.</summary>
    public object Snapshot()
    {
        lock (gate)
            return new
            {
                lastDeliveryAtUtc = success,
                lastFailureAtUtc = failure
            };
    }
}
