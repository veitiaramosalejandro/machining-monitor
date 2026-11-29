// Module: ClientContracts.cs
// Public configuration, durable delivery snapshots, notification records, and typed failures for Driver integration.
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MachiningMonitor.Driver.Client;

/// <summary>Configures one machine client. Credentials are provided in memory for each connection and never written to the queue.</summary>
public sealed class DriverClientOptions
{

    /// <summary>
    /// DNS name or IP of the service, without a URI scheme; also used as the TLS target identity.
    /// </summary>
    public required string Host { get; init; }

    /// <summary>
    /// Service TLS listening port; defaults to the shared Driver/device port 7443.
    /// </summary>
    public int Port { get; init; } = 7443;

    /// <summary>
    /// Permanent machine GUID authorized by the supplied device key, reused across executions and
    /// application restarts. Use Guid.Empty only with GlobalDeviceService explicitly enabled.
    /// </summary>
    public required Guid MachineId { get; init; }

    /// <summary>
    /// Stable local SQLite outbox directory belonging exclusively to this client/machine; reuse it to
    /// recover pending messages.
    /// </summary>
    public required string QueueDirectory { get; init; }

    /// <summary>
    /// Obtains the current machine device key for each authenticated connection without persisting that
    /// key in the outbox.
    /// </summary>
    public required Func<CancellationToken, ValueTask<string>> ApiKeyProvider { get; init; }

    /// <summary>Opts in to a global device-service hello and multi-machine classification events; ordinary Drivers remain machine-bound.</summary>
    public bool GlobalDeviceService { get; init; }

    /// <summary>Opts in to current machine-context snapshots on this connection.</summary>
    public bool ReceiveCurrentContext { get; init; }

    /// <summary>
    /// Optional explicit private-CA certificate used to validate the service in a controlled deployment.
    /// </summary>
    public string? TrustedCaCertificatePath { get; init; }

    /// <summary>
    /// Certificate revocation policy used during TLS validation; online checking is the default.
    /// </summary>
    public X509RevocationMode RevocationMode { get; init; } = X509RevocationMode.Online;

    /// <summary>
    /// Maximum wait for an individual protocol request/acknowledgment before retaining its message for
    /// retry.
    /// </summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Maximum time allowed for the transport connection and authentication attempt.
    /// </summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Interval between client keepalive operations used to detect an unresponsive service connection.
    /// </summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Initial lower bound for supervised reconnection backoff after a retryable transport failure.
    /// </summary>
    public TimeSpan MinimumRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Upper bound for reconnection backoff so repeated failures do not indefinitely postpone another
    /// attempt.
    /// </summary>
    public TimeSpan MaximumRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Maximum undelivered outbox capacity; producers must retain and retry new events if the queue is
    /// full.
    /// </summary>
    public int MaximumPendingMessages { get; init; } = 100000;

    /// <summary>
    /// Maximum retained recording-notification backlog awaiting application consumption/acknowledgment.
    /// </summary>
    public int MaximumPendingNotifications { get; init; } = 100000;

    /// <summary>Optional automatic consumer. Success acknowledges the durable notification; failure leaves it for retry.</summary>
    public Func<OperationNotification, CancellationToken, ValueTask>? NotificationHandler { get; init; }

    /// <summary>Optional best-effort live-data consumer; dataAck means received, not executed.</summary>
    public Func<DriverLiveData, CancellationToken, ValueTask>? DataHandler { get; init; }

    /// <summary>Rejects invalid configuration before acquiring the queue lease or starting network activity.</summary>
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Host.Contains("://", StringComparison.Ordinal) || Port is < 1 or > 65535 || (GlobalDeviceService ? MachineId != Guid.Empty : MachineId == Guid.Empty) || string.IsNullOrWhiteSpace(QueueDirectory) || ApiKeyProvider is null)
            throw new ArgumentException("Configure a host name, TCP port, machine GUID, queue directory, and credential provider.");
        if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(5) || ConnectTimeout <= TimeSpan.Zero || ConnectTimeout > TimeSpan.FromMinutes(5) || KeepAliveInterval < TimeSpan.FromMilliseconds(100) || KeepAliveInterval > TimeSpan.FromSeconds(30) || MinimumRetryDelay <= TimeSpan.Zero || MaximumRetryDelay < MinimumRetryDelay || MaximumRetryDelay > TimeSpan.FromMinutes(10) || MaximumPendingMessages < 1 || MaximumPendingNotifications < 1 || !Enum.IsDefined(RevocationMode))
            throw new ArgumentException("Invalid timeout, retry, certificate revocation, or capacity settings.");
    }
}

/// <summary>
/// Describes transport supervision, including a paused state that requires correcting a nonretryable
/// failure before resuming.
/// </summary>
/// <remarks>
/// Connected means TLS and machine authentication succeeded; it does not mean a CNC execution or media
/// recording has started.
/// </remarks>
public enum DriverConnectionState { Stopped, Connecting, Connected, Reconnecting, Paused, DeliveryBlocked }

/// <summary>
/// Distinguishes locally pending, service-delivered and blocked outbox messages; delivery does not imply
/// completed media capture.
/// </summary>
public enum DeliveryState { Pending, Delivered, Blocked }

/// <summary>Confirms durable local service acceptance, not physical recording startup or completion.</summary>
public sealed record DriverReceipt(Guid MessageId, string Status, bool Duplicate, DateTimeOffset ReceivedAtUtc);

/// <summary>
/// Returns the persisted execution, initial-context and start-message identities created by one atomic
/// lifecycle start.
/// </summary>
public sealed record RecordingStart(string ExecutionId, Guid ContextId, Guid StartMessageId);

/// <summary>
/// Exposes the durable start/end identities so shutdown and retries can reuse an existing outcome
/// instead of generating another boundary.
/// </summary>
/// <remarks>
/// Use the persisted EndMessageId during shutdown or retry. A previously queued completion must not be
/// replaced with a new abort, or vice versa.
/// </remarks>
public sealed record RecordingOperationSnapshot(string ExecutionId, Guid ContextId, Guid StartMessageId, Guid? EndMessageId, string? EndOccurrence);

/// <summary>
/// Retains the service status and field-level errors for a rejected message without replacing its
/// original payload.
/// </summary>
public sealed record ServiceRejection(int Code, Guid RequestId, string? Title, Dictionary<string, string[]>? Errors);

/// <summary>
/// Reports one outbox message state, attempts, rejection and eventual ingestion receipt.
/// </summary>
public sealed record DeliverySnapshot(Guid MessageId, DeliveryState State, int Attempts, int? ErrorCode, DriverReceipt? Receipt, ServiceRejection? Rejection = null);

/// <summary>
/// Carries a recording outcome with a per-execution cursor used for idempotent handling and
/// acknowledgment.
/// </summary>
/// <remarks>
/// Treat (MachineId, ExecutionId, Id) as the idempotency key. A callback can be replayed after
/// successful application handling but before its durable acknowledgment.
/// </remarks>
public sealed record OperationNotification(Guid MachineId, string ExecutionId, long Id, DateTimeOffset AtUtc, string State, string? Detail);

/// <summary>
/// Carries unsolicited service data, such as a current context or forwarded event, without promising
/// durable replay.
/// </summary>
/// <remarks>
/// Recording notifications and queued Driver messages have separate durable acknowledgment mechanisms.
/// This live stream does not automatically replay missed contexts or forwarded events after
/// reconnecting.
/// </remarks>
public sealed record DriverLiveData(Guid RequestId, JsonElement Payload);

/// <summary>
/// Combines the current connection state with the failure that explains a retry or paused connection.
/// </summary>
public sealed record DriverClientStatus(DriverConnectionState State, DriverClientException? Error = null);

/// <summary>Base failure exposed to Driver code without requiring error-message parsing.</summary>
public abstract class DriverClientException(string message, bool retryable, Exception? inner = null) : Exception(message, inner)
{
    public bool IsRetryable { get; } = retryable;
}

/// <summary>
/// Signals a retryable transport interruption while queued message identities remain available for
/// reconnection.
/// </summary>
public sealed class DriverTransportException(string message = "The Driver connection was interrupted.", Exception? inner = null) : DriverClientException(message, true, inner);

/// <summary>
/// Signals a retryable request timeout; absence of a receipt does not prove the service rejected the
/// message.
/// </summary>
public sealed class DriverTimeoutException(Exception? inner = null) : DriverClientException("The Driver request timed out.", true, inner);

/// <summary>
/// Pauses automatic delivery after TLS validation or authentication failure until configuration is
/// corrected.
/// </summary>
public sealed class DriverCertificateException(Exception? inner = null) : DriverClientException("TLS certificate validation or authentication failed. Correct the certificate configuration and resume the client.", false, inner);

/// <summary>
/// Reports an unexpected or inconsistent protocol response that requires intervention before delivery
/// resumes.
/// </summary>
public sealed class DriverProtocolException(string message = "The service returned an invalid protocol message.", Exception? inner = null) : DriverClientException(message, false, inner);

/// <summary>
/// Reports a retryable failure of the local durable store without treating pending messages as
/// discarded.
/// </summary>
public sealed class DriverStorageException(Exception? inner = null) : DriverClientException("The durable Driver store is unavailable. Queued messages have not been discarded.", true, inner);

/// <summary>
/// Reports exhausted outbox capacity so the producer retains the source event and retries enqueueing
/// later.
/// </summary>
public sealed class DriverQueueFullException() : DriverClientException("The durable Driver queue is full. Retain the source event and retry enqueueing later.", true);

/// <summary>
/// Preserves a recording notification for retry when application callback processing fails.
/// </summary>
public sealed class DriverNotificationHandlerException(Exception inner) : DriverClientException("The application's notification handler failed; the confirmation remains unread.", true, inner);

/// <summary>
/// Reports a live-data callback failure and identifies its request; live data has no durable replay
/// guarantee.
/// </summary>
public sealed class DriverLiveDataHandlerException(Guid requestId, Exception inner) : DriverClientException("The application's live-data handler failed. Generic service data has no durable replay guarantee.", false, inner)
{
    public Guid RequestId { get; } = requestId;
}

/// <summary>
/// Rejects opening a queue owned by another machine or already leased by another client.
/// </summary>
public sealed class DriverQueueIdentityException() : DriverClientException("The durable queue belongs to another machine or is already open by another client.", false);

/// <summary>
/// Rejects reuse of a message ID or source sequence with different content.
/// </summary>
public sealed class DriverMessageIdentityException() : DriverClientException("The message ID or source sequence already exists with different content.", false);

/// <summary>Structured service rejection. Only transient server errors are retried automatically.</summary>
public sealed class DriverServiceException(int code, Guid requestId, string? title = null, Dictionary<string, string[]>? errors = null)
    : DriverClientException($"The service rejected the request with code {code}.", code == 429 || code is >= 500 and <= 599)
{
    public int Code { get; } = code;
    public Guid RequestId { get; } = requestId;
    public string? Title { get; } = title;
    public Dictionary<string, string[]>? Errors { get; } = errors;
}

/// <summary>Signals a retained message that requires operator action; later messages remain behind it to preserve source order.</summary>
public sealed class DriverDeliveryBlockedException(Guid messageId, int code, ServiceRejection? rejection = null)
    : DriverClientException($"Delivery of message {messageId} is blocked by service code {code}.", false)
{
    public Guid MessageId { get; } = messageId;
    public int Code { get; } = code;
    public ServiceRejection? Rejection { get; } = rejection;
}
