// Module: ClientContracts.cs
// Public configuration, durable delivery snapshots, notification records, and typed failures for Driver integration.
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MachiningMonitor.Driver.Client;

/// <summary>Configures one machine client. Credentials are provided in memory for each connection and never written to the queue.</summary>
public sealed class DriverClientOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = 7443;
    public required Guid MachineId { get; init; }
    public required string QueueDirectory { get; init; }
    public required Func<CancellationToken, ValueTask<string>> ApiKeyProvider { get; init; }
    /// <summary>Opts in to current machine-context snapshots on this connection.</summary>
    public bool ReceiveCurrentContext { get; init; }
    public string? TrustedCaCertificatePath { get; init; }
    public X509RevocationMode RevocationMode { get; init; } = X509RevocationMode.Online;
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan MinimumRetryDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaximumRetryDelay { get; init; } = TimeSpan.FromSeconds(30);
    public int MaximumPendingMessages { get; init; } = 100000;
    public int MaximumPendingNotifications { get; init; } = 100000;

    /// <summary>Optional automatic consumer. Success acknowledges the durable notification; failure leaves it for retry.</summary>
    public Func<OperationNotification, CancellationToken, ValueTask>? NotificationHandler { get; init; }

    /// <summary>Optional best-effort live-data consumer; dataAck means received, not executed.</summary>
    public Func<DriverLiveData, CancellationToken, ValueTask>? DataHandler { get; init; }

    /// <summary>Rejects invalid configuration before acquiring the queue lease or starting network activity.</summary>
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Host.Contains("://", StringComparison.Ordinal) || Port is < 1 or > 65535 || MachineId == Guid.Empty || string.IsNullOrWhiteSpace(QueueDirectory) || ApiKeyProvider is null)
            throw new ArgumentException("Configure a host name, TCP port, machine GUID, queue directory, and credential provider.");
        if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(5) || ConnectTimeout <= TimeSpan.Zero || ConnectTimeout > TimeSpan.FromMinutes(5) || KeepAliveInterval < TimeSpan.FromMilliseconds(100) || KeepAliveInterval > TimeSpan.FromSeconds(30) || MinimumRetryDelay <= TimeSpan.Zero || MaximumRetryDelay < MinimumRetryDelay || MaximumRetryDelay > TimeSpan.FromMinutes(10) || MaximumPendingMessages < 1 || MaximumPendingNotifications < 1 || !Enum.IsDefined(RevocationMode))
            throw new ArgumentException("Invalid timeout, retry, certificate revocation, or capacity settings.");
    }
}

public enum DriverConnectionState { Stopped, Connecting, Connected, Reconnecting, Paused, DeliveryBlocked }
public enum DeliveryState { Pending, Delivered, Blocked }

/// <summary>Confirms durable local service acceptance, not physical recording startup or completion.</summary>
public sealed record DriverReceipt(Guid MessageId, string Status, bool Duplicate, DateTimeOffset ReceivedAtUtc);
public sealed record RecordingStart(string ExecutionId, Guid ContextId, Guid StartMessageId);
public sealed record RecordingOperationSnapshot(string ExecutionId, Guid ContextId, Guid StartMessageId, Guid? EndMessageId, string? EndOccurrence);
public sealed record ServiceRejection(int Code, Guid RequestId, string? Title, Dictionary<string, string[]>? Errors);
public sealed record DeliverySnapshot(Guid MessageId, DeliveryState State, int Attempts, int? ErrorCode, DriverReceipt? Receipt, ServiceRejection? Rejection = null);
public sealed record OperationNotification(Guid MachineId, string ExecutionId, long Id, DateTimeOffset AtUtc, string State, string? Detail);
public sealed record DriverLiveData(Guid RequestId, JsonElement Payload);
public sealed record DriverClientStatus(DriverConnectionState State, DriverClientException? Error = null);

/// <summary>Base failure exposed to Driver code without requiring error-message parsing.</summary>
public abstract class DriverClientException(string message, bool retryable, Exception? inner = null) : Exception(message, inner)
{
    public bool IsRetryable { get; } = retryable;
}

public sealed class DriverTransportException(string message = "The Driver connection was interrupted.", Exception? inner = null) : DriverClientException(message, true, inner);
public sealed class DriverTimeoutException(Exception? inner = null) : DriverClientException("The Driver request timed out.", true, inner);
public sealed class DriverCertificateException(Exception? inner = null) : DriverClientException("TLS certificate validation or authentication failed. Correct the certificate configuration and resume the client.", false, inner);
public sealed class DriverProtocolException(string message = "The service returned an invalid protocol message.", Exception? inner = null) : DriverClientException(message, false, inner);
public sealed class DriverStorageException(Exception? inner = null) : DriverClientException("The durable Driver store is unavailable. Queued messages have not been discarded.", true, inner);
public sealed class DriverQueueFullException() : DriverClientException("The durable Driver queue is full. Retain the source event and retry enqueueing later.", true);
public sealed class DriverNotificationHandlerException(Exception inner) : DriverClientException("The application's notification handler failed; the confirmation remains unread.", true, inner);
public sealed class DriverLiveDataHandlerException(Guid requestId, Exception inner) : DriverClientException("The application's live-data handler failed. Generic service data has no durable replay guarantee.", false, inner)
{
    public Guid RequestId { get; } = requestId;
}
public sealed class DriverQueueIdentityException() : DriverClientException("The durable queue belongs to another machine or is already open by another client.", false);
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
