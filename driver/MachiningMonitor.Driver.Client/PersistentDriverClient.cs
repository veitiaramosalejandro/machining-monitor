// Module: PersistentDriverClient.cs
// Supervises automatic TLS reconnection and ordered durable delivery independently of Driver event generation.
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Driver.Client;

/// <summary>Reusable durable TLS client; ordinary Drivers are machine-bound, while explicit global device-service clients can classify authorized machines.</summary>
public sealed class PersistentDriverClient : IAsyncDisposable
{
    private readonly DriverClientOptions options;
    private readonly DriverStore store;
    private readonly object lifecycle = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Channel<DriverLiveData> liveData = Channel.CreateBounded<DriverLiveData>(256);
    private Task? worker;
    private Task? dispatcher;
    private Task? disposal;
    private DriverClientException? processingError;
    private TlsSession? session;
    private DriverClientStatus status = new(DriverConnectionState.Stopped);
    private int paused;
    private bool disposed;
    public DriverClientStatus Status => Volatile.Read(ref status);
    public DriverClientException? NotificationProcessingError => Volatile.Read(ref processingError);

    /// <summary>Runs on a worker thread. UI consumers must marshal updates; handler failures do not interrupt delivery.</summary>
    public event Action<DriverClientStatus>? StatusChanged;

    /// <summary>Opens the durable queue immediately so enqueueing is safe before starting network activity.</summary>
    public PersistentDriverClient(DriverClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options); options.Validate();
        this.options = options; store = new DriverStore(options);
    }

    /// <summary>Starts one supervisor. Connection recovery continues even when no new events are being generated.</summary>
    public void Start()
    {
        lock (lifecycle)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (stopping.IsCancellationRequested) throw new InvalidOperationException("Create a new client to restart a stopped supervisor.");
            worker ??= Task.Run(() => RunAsync(stopping.Token));
            dispatcher ??= Task.Run(() => DispatchAsync(stopping.Token));
        }
    }

    /// <summary>Commits an immutable context snapshot; successful return means locally queued, not remotely accepted.</summary>
    public Guid EnqueueContext(MachiningContext context) => store.Enqueue(context);

    /// <summary>Commits an immutable event, retaining its identity and source sequence through retries and process restarts.</summary>
    public Guid EnqueueEvent(MachiningEvent item) => store.Enqueue(item);

    /// <summary>Reserves the next source sequence for caller-created contexts/events using this same machine queue.</summary>
    public long AllocateSequence(Guid driverSessionId) => store.AllocateSequence(driverSessionId);

    /// <summary>Queues one start occurrence containing the initial context; returning means locally persisted.</summary>
    public RecordingStart StartRecording(MachiningContext context) => store.StartRecording(context);

    /// <summary>Queues and waits for service acceptance of the start occurrence, not physical recording startup.</summary>
    public async Task<RecordingStart> StartRecordingAsync(MachiningContext context, CancellationToken token = default)
    {
        var operation = StartRecording(context);
        await WaitForDeliveryAsync(operation.StartMessageId, token).ConfigureAwait(false);
        return operation;
    }

    /// <summary>Queues the normal end once; retries preserve its generated identity and original UTC occurrence time.</summary>
    public Guid StopRecording(string executionId, DateTimeOffset occurredAtUtc) { ValidateExecution(executionId); return store.EndRecording(executionId, EventOccurrence.ExecutionCompleted, occurredAtUtc); }

    /// <summary>Queues an abort once; a previously queued normal end cannot be changed into an abort.</summary>
    public Guid AbortRecording(string executionId, DateTimeOffset occurredAtUtc) { ValidateExecution(executionId); return store.EndRecording(executionId, EventOccurrence.ExecutionAborted, occurredAtUtc); }

    /// <summary>Waits for acceptance of a normal end. Actual finalization is reported separately through service notifications.</summary>
    public Task<DriverReceipt> StopRecordingAsync(string executionId, DateTimeOffset occurredAtUtc, CancellationToken token = default) => WaitForDeliveryAsync(StopRecording(executionId, occurredAtUtc), token);

    /// <summary>Waits for acceptance of an abort without fabricating a successful completion.</summary>
    public Task<DriverReceipt> AbortRecordingAsync(string executionId, DateTimeOffset occurredAtUtc, CancellationToken token = default) => WaitForDeliveryAsync(AbortRecording(executionId, occurredAtUtc), token);

    /// <summary>Waits for a queued lifecycle boundary AND its two automatically generated
    /// status events. These are ingestion receipts, independent of Analyzer/context delivery
    /// and media finalization. Cancellation leaves every pending message durably queued.</summary>
    public async Task WaitForLifecycleDeliveryAsync(Guid boundaryMessageId, CancellationToken token = default)
    {
        await WaitForDeliveryAsync(boundaryMessageId, token).ConfigureAwait(false);
        await WaitForDeliveryAsync(LifecycleEvents.StatusEventId(boundaryMessageId, EventOccurrence.MachineStateChanged), token).ConfigureAwait(false);
        await WaitForDeliveryAsync(LifecycleEvents.StatusEventId(boundaryMessageId, EventOccurrence.MachineActivityChanged), token).ConfigureAwait(false);
    }

    /// <summary>Queues and waits for service acceptance of an application event; cancellation leaves it queued.</summary>
    public Task<DriverReceipt> SendEventAsync(MachiningEvent item, CancellationToken token = default) => WaitForDeliveryAsync(EnqueueEvent(item), token);

    /// <summary>Inspects queued, delivered, or blocked state without requiring a network connection.</summary>
    public DeliverySnapshot? GetDelivery(Guid messageId) => store.Find(messageId);

    /// <summary>Looks up the durable start/end identities of an execution without creating any new source messages.</summary>
    public RecordingOperationSnapshot? GetRecordingOperation(string executionId) { ValidateExecution(executionId); return store.RecordingOperation(executionId); }

    /// <summary>Waits for a durable matching service receipt. Cancelling the wait never removes the queued message.</summary>
    public async Task<DriverReceipt> WaitForDeliveryAsync(Guid messageId, CancellationToken token = default)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var snapshot = store.Find(messageId) ?? throw new KeyNotFoundException("The message is not in this queue.");
            if (snapshot.State == DeliveryState.Delivered) return snapshot.Receipt ?? throw new DriverStorageException();
            if (snapshot.State == DeliveryState.Blocked) throw new DriverDeliveryBlockedException(messageId, snapshot.ErrorCode ?? 400, snapshot.Rejection);
            if (Volatile.Read(ref paused) != 0 && Status.State == DriverConnectionState.Paused && Status.Error is { } error) throw error;
            await Task.Delay(100, token).ConfigureAwait(false);
        }
    }

    /// <summary>Changes and persists the single active service subscription. Unread notifications from prior executions remain available.</summary>
    public void Subscribe(string executionId)
    {
        ValidateExecution(executionId); store.Subscribe(executionId);
    }

    /// <summary>Reads persisted unread confirmations; reading does not advance their cursor.</summary>
    public IReadOnlyList<OperationNotification> ReadNotifications(string executionId, int limit = 100)
    {
        if (options.NotificationHandler is not null) throw new InvalidOperationException("Choose automatic callbacks or manual notification consumption, not both.");
        ValidateExecution(executionId);
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        return store.Notifications(executionId, limit);
    }

    /// <summary>Call only after application processing has succeeded. A crash before acknowledgment intentionally causes replay.</summary>
    public void AcknowledgeNotification(string executionId, long id)
    {
        if (options.NotificationHandler is not null) throw new InvalidOperationException("The configured callback owns notification acknowledgment.");
        ValidateExecution(executionId); if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id)); store.Acknowledge(executionId, id);
    }

    /// <summary>Retrieves best-effort live data separately from durable recording confirmations.</summary>
    public bool TryReceiveData(out DriverLiveData? data)
    {
        if (options.DataHandler is not null) throw new InvalidOperationException("The configured callback owns live-data consumption.");
        return liveData.Reader.TryRead(out data);
    }

    /// <summary>Retries a retained permanent rejection only after the application/operator has corrected its cause.</summary>
    public void RetryBlockedMessage(Guid messageId) { store.Retry(messageId); Resume(); }

    /// <summary>Allows another authentication/TLS/protocol attempt after correcting configuration or credentials.</summary>
    public void Resume()
    {
        ObjectDisposedException.ThrowIf(disposed, this); Interlocked.Exchange(ref paused, 0);
        if (Status.State == DriverConnectionState.Paused) SetStatus(DriverConnectionState.Reconnecting);
    }

    /// <summary>Explicit retention control. Pending and blocked contracts are never removed.</summary>
    public int PurgeDeliveredBefore(DateTimeOffset before) => store.Purge(before);

    /// <summary>Queries a current recording snapshot without placing the query in the durable event queue.</summary>
    public async Task<JsonElement?> GetExecutionStatusAsync(string executionId, CancellationToken token = default)
    {
        ValidateExecution(executionId);
        var connection = Volatile.Read(ref session) ?? throw new DriverTransportException("The Driver is not connected yet.");
        var reply = await connection.RequestAsync("status", new { executionId }, token).ConfigureAwait(false);
        if (reply.Type != "status" || !reply.Payload.TryGetProperty("execution", out var value) || value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw new DriverProtocolException();
        return value.ValueKind == JsonValueKind.Null ? null : value.Clone();
    }

    /// <summary>Validates execution identifiers before persisting or sending subscription/query state.</summary>
    private static void ValidateExecution(string execution)
    {
        if (string.IsNullOrWhiteSpace(execution) || execution.Length > 256) throw new ArgumentException("Execution IDs must contain 1 to 256 characters.", nameof(execution));
    }

    /// <summary>Updates diagnostic state without exposing credentials or allowing an observer to stop the supervisor.</summary>
    private void SetStatus(DriverConnectionState state, DriverClientException? error = null)
    {
        var next = new DriverClientStatus(state, error); var previous = Status;
        if (previous.State == next.State && previous.Error?.GetType() == error?.GetType() && previous.Error?.Message == error?.Message) return;
        Volatile.Write(ref status, next);
        if (StatusChanged is { } handlers)
            foreach (Action<DriverClientStatus> handler in handlers.GetInvocationList())
                try { handler(next); } catch (Exception) { /* Diagnostic observers must not affect durable delivery. */ }
    }

    /// <summary>Stores scoped confirmations before exposing them and bounds non-durable live-data memory.</summary>
    private void Receive(SocketMessage message)
    {
        if (message.Type == "data")
        {
            if (!liveData.Writer.TryWrite(new(message.RequestId, message.Payload.Clone()))) throw new DriverTransportException("The live-data consumer is too slow.");
            return;
        }
        var payload = message.Payload;
        var machine = payload.GetProperty("machineId").GetGuid();
        var execution = payload.GetProperty("executionId").GetString()!;
        ValidateExecution(execution);
        var item = payload.GetProperty("notification");
        var id = item.GetProperty("id").GetInt64(); var at = item.GetProperty("atUtc").GetDateTimeOffset(); var state = item.GetProperty("state").GetString();
        var detail = item.TryGetProperty("detail", out var value) ? value.GetString() : null;
        if (machine != options.MachineId || id <= 0 || at == default || string.IsNullOrWhiteSpace(state) || state.Length > 64) throw new DriverProtocolException("The service notification identity is invalid.");
        store.Receive(new(machine, execution, id, at, state, detail));
    }

    /// <summary>Runs application callbacks outside the network reader; notification failures retain durable data for retry.</summary>
    private async Task DispatchAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (options.NotificationHandler is { } handler)
                        foreach (var notification in store.AllNotifications())
                        {
                            await handler(notification, token).ConfigureAwait(false);
                            store.Acknowledge(notification.ExecutionId, notification.Id);
                        }
                    if (options.DataHandler is { } dataHandler)
                        while (liveData.Reader.TryRead(out var data))
                            try { await dataHandler(data, token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                            catch (Exception error) { throw new DriverLiveDataHandlerException(data.RequestId, error); }
                    Volatile.Write(ref processingError, null);
                    await Task.Delay(100, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error)
                {
                    Volatile.Write(ref processingError, error is DriverClientException typed ? typed : new DriverNotificationHandlerException(error));
                    await Task.Delay(options.MinimumRetryDelay, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>Reconnects with capped exponential backoff and jitter; authentication/certificate/protocol failures require explicit resume.</summary>
    private async Task RunAsync(CancellationToken token)
    {
        var failures = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (Volatile.Read(ref paused) != 0) { await Task.Delay(200, token).ConfigureAwait(false); continue; }
                try
                {
                    SetStatus(failures == 0 ? DriverConnectionState.Connecting : DriverConnectionState.Reconnecting);
                    await using var connection = await TlsSession.ConnectAsync(options, Receive, token).ConfigureAwait(false);
                    Volatile.Write(ref session, connection);
                    string? subscribed = null;
                    var keepAlive = Stopwatch.StartNew();
                    while (!token.IsCancellationRequested)
                    {
                        if (connection.HasEnded) throw connection.Failure;
                        var subscription = store.Subscription();
                        if (subscription is { } requested && requested.Execution != subscribed)
                        {
                            var reply = await connection.RequestAsync("subscribe", new { executionId = requested.Execution, after = requested.Cursor }, token).ConfigureAwait(false);
                            if (reply.Type != "subscribed" || reply.Payload.GetProperty("executionId").GetString() != requested.Execution) throw new DriverProtocolException();
                            subscribed = requested.Execution;
                        }
                        var next = store.Head();
                        if (next?.State == DeliveryState.Blocked)
                            SetStatus(DriverConnectionState.DeliveryBlocked, new DriverDeliveryBlockedException(next.Id, next.ErrorCode ?? 400, next.Rejection));
                        else
                        {
                            SetStatus(DriverConnectionState.Connected);
                            if (next is not null)
                            {
                                store.Attempt(next.Id);
                                try
                                {
                                    var reply = await connection.RequestAsync(next.Kind, JsonSerializer.Deserialize<JsonElement>(next.Payload), token).ConfigureAwait(false);
                                    var receipt = ValidateReceipt(reply, next.Id);
                                    store.Delivered(next.Id, receipt); failures = 0;
                                }
                                catch (DriverServiceException error) when (!error.IsRetryable && error.Code != 401)
                                { store.Block(next.Id, error); SetStatus(DriverConnectionState.DeliveryBlocked, error); }
                                continue;
                            }
                        }
                        if (keepAlive.Elapsed >= options.KeepAliveInterval)
                        {
                            var reply = await connection.RequestAsync("ping", new { }, token).ConfigureAwait(false);
                            if (reply.Type != "pong") throw new DriverProtocolException();
                            keepAlive.Restart(); failures = 0;
                        }
                        await Task.Delay(100, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error)
                {
                    var typed = TlsSession.ConvertFailure(error);
                    if (!typed.IsRetryable)
                    {
                        Interlocked.Exchange(ref paused, 1); SetStatus(DriverConnectionState.Paused, typed);
                    }
                    else
                    {
                        SetStatus(DriverConnectionState.Reconnecting, typed);
                        var exponential = options.MinimumRetryDelay.TotalMilliseconds * Math.Pow(2, Math.Min(failures++, 20));
                        var delay = Math.Min(options.MaximumRetryDelay.TotalMilliseconds, exponential) * (0.8 + Random.Shared.NextDouble() * 0.2);
                        await Task.Delay(TimeSpan.FromMilliseconds(delay), token).ConfigureAwait(false);
                    }
                }
                finally { Volatile.Write(ref session, null); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { SetStatus(DriverConnectionState.Stopped); }
    }

    /// <summary>Rejects malformed or mismatched receipts instead of silently removing an unconfirmed contract.</summary>
    private static DriverReceipt ValidateReceipt(SocketMessage reply, Guid expected)
    {
        try
        {
            if (reply.Type != "receipt" || reply.Payload.GetProperty("code").GetInt32() is not (200 or 202)) throw new DriverProtocolException();
            var receipt = reply.Payload.GetProperty("receipt").Deserialize<DriverReceipt>(SocketProtocol.Json);
            if (receipt is null || receipt.MessageId != expected || receipt.ReceivedAtUtc == default || string.IsNullOrWhiteSpace(receipt.Status)) throw new DriverProtocolException("The receipt does not match the queued contract.");
            return receipt;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new DriverProtocolException(inner: error); }
    }

    /// <summary>Stops network work while leaving every unconfirmed or blocked row available for the next process.</summary>
    public async Task StopAsync(CancellationToken token = default)
    {
        Task? task;
        lock (lifecycle) { if (!stopping.IsCancellationRequested) stopping.Cancel(); task = worker is null ? dispatcher : dispatcher is null ? worker : Task.WhenAll(worker, dispatcher); }
        if (task is not null) await task.WaitAsync(token).ConfigureAwait(false);
    }

    /// <summary>Waits for shutdown before releasing the durable queue lease; no queued rows are deleted.</summary>
    public ValueTask DisposeAsync()
    {
        lock (lifecycle) return new ValueTask(disposal ??= DisposeCoreAsync());
    }

    /// <summary>Shares the same completion task between concurrent disposal callers.</summary>
    private async Task DisposeCoreAsync()
    {
        disposed = true;
        await StopAsync().ConfigureAwait(false);
        store.Dispose(); stopping.Dispose();
    }
}
