# Reusable Driver client — v69

Reference `driver/MachiningMonitor.Driver.Client/MachiningMonitor.Driver.Client.csproj` from the real Driver. The library targets **.NET 10**, references the shared contracts, and carries its SQLite dependency transitively. The simulator uses this same library for TLS; its HTTP path remains available.

Use `PersistentDriverClient` for new integrations. `DriverSocketClient` in the contracts project remains a legacy, stateless protocol reference; it does not provide the durable supervisor described here.

## Configure once and receive without polling the socket

```csharp
await using var client = new PersistentDriverClient(new DriverClientOptions
{
    Host = "machine-monitor.example.local", // DNS name from the server certificate; no scheme or port.
    Port = 7443,
    MachineId = machineId,
    QueueDirectory = queueDirectory,
    ApiKeyProvider = cancellationToken => ReadDriverKeyAsync(cancellationToken),
    NotificationHandler = async (notification, cancellationToken) =>
    {
        // Apply business changes idempotently and durably before returning.
        await HandleRecordingStateAsync(notification, cancellationToken);
    },
    DataHandler = async (message, cancellationToken) =>
    {
        // This is unsolicited service data, not necessarily a response to a Driver request.
        await HandleServiceDataAsync(message, cancellationToken);
    }
});
client.Start();
```

`ReadDriverKeyAsync`, `HandleRecordingStateAsync`, and `HandleServiceDataAsync` are application integration points. A complete compilable console example is in `examples/CompleteDriverUsage/Program.cs`.

The client opens TCP/TLS, validates certificates and host names, authenticates using the machine's **Driver key**, reads continuously, correlates responses, responds to heartbeats, and reconnects without waiting for another application request. No administrative API key is needed in the Driver.

The key provider is called for every connection, allowing credentials to be rotated without writing them to the queue. Custom CA trust is optional and restricted to this client; certificate revocation defaults to `Online`. The simulator's explicit private-CA laboratory mode retains its existing `NoCheck` policy. Production integrations should configure trust/revocation intentionally rather than bypassing validation.

Callbacks run outside the network reader, on a worker thread. A UI must marshal them to its owner thread and await completion; see `SimulationSession.DispatchToOwnerAsync`. Keep callbacks bounded and respect cancellation. Do not dispose the client from inside its own callback: request shutdown from the application's owner instead.

## Start, finish, abort, and send events

```csharp
// Create the snapshot from actual machine data, not from simulator data.
var context = new MachiningContext
{
    MachineId = machineId,
    DriverSessionId = driverSessionId,
    ContextId = Guid.NewGuid(),
    Sequence = client.AllocateSequence(driverSessionId),
    OccurredAtUtc = DateTimeOffset.UtcNow,
    ExecutionId = executionId,
    ProgramName = programName
    // Fill other applicable contract fields from the CNC.
};

// Atomically persists context + generated ExecutionStarted, subscribes to this execution,
// then waits for their service acceptance receipts.
RecordingStart start = await client.StartRecordingAsync(context, cancellationToken);

// Existing typed adjustment, measurement, alarm, or other events can use the same client.
DriverReceipt receipt = await client.SendEventAsync(machiningEvent, cancellationToken);

// Call when the actual source operation occurs. Choose normal completion OR abort.
DriverReceipt end = await client.StopRecordingAsync(executionId, actualEndUtc, cancellationToken);
// Alternatively: await client.AbortRecordingAsync(executionId, actualAbortUtc, cancellationToken);
```

These calls do not send instructions to the CNC. They report program lifecycle and machining events to MachiningMonitor, which controls its configured recording sources.

`StartRecordingAsync` requires a snapshot associated with an `ExecutionId`. The generated start event uses that snapshot's UTC occurrence time, so build the snapshot for the actual start rather than reusing an old snapshot. The library remembers the start/end identities: repeating the same start context or the same kind of end reuses the original messages, even across process restarts. A changed context under the same high-level execution or changing an existing normal end into an abort is rejected locally.

The Driver owns real machine facts and source identity. Preserve its stable `MachineId`, its execution convention, the `DriverSessionId`, and actual UTC times. Serialize operations for one machine in source order. If several producer threads allocate sequences, serialize **allocate/build/enqueue** together with the high-level operations. `AllocateSequence` reserves persistent values shared with generated start/end events; unused reservations only create gaps. Do not mix an unrelated sequence counter with this allocator.

## Local commit versus service acceptance versus recording state

| API/result | What it guarantees |
| --- | --- |
| `EnqueueContext`, `EnqueueEvent` | Contract committed to local SQLite |
| `StartRecording`, `StopRecording`, `AbortRecording` | High-level operation committed locally; generated IDs returned |
| `WaitForDeliveryAsync` / high-level `Async` methods | Matching service receipt received and saved locally |
| Notification `recording` | Service reports recording in progress |
| Notification `completed` | Service reports recording completion |

Cancellation of a waiting caller **does not remove an operation already queued**. Use a timeout appropriate for the application and inspect `GetDelivery(id)` afterward; do not generate replacement IDs just because a wait expired. A receipt does not guarantee SQL delivery or physical media startup/finalization.

The client sends unfinished rows in commit order. When the process restarts, create a client with the **same queue directory and machine**, configure handlers, and call `Start()`. Recovery does not require calling start/end again. The application should retain its own execution metadata if it needs to rediscover a particular operation or continue its business workflow.

## Unsolicited service notifications and data

`GetRecordingOperation(executionId)` restores the client's remembered context/start/end message IDs after a restart. Combine it with `GetDelivery(id)` to inspect acceptance without generating another operation. The application still owns its machine/job workflow and the meaning of its execution identifiers.

The connection is full duplex. The service can send recording notifications and generic `data` while the Driver has no request in flight.

Recording notifications are committed locally before application delivery. The callback receives `MachineId`, `ExecutionId`, `Id`, `AtUtc`, `State`, and `Detail`. Successful completion acknowledges the cursor and removes that unread notification atomically. Exceptions retain the notification and trigger another callback attempt; inspect `NotificationProcessingError`. Business side effects must be idempotent by `(MachineId, ExecutionId, Id)`: a crash after the effect but before acknowledgment can repeat it. This is **at least once**, not exactly once.

If the application prefers manual consumption, omit `NotificationHandler`, use `ReadNotifications(executionId)`, then call `AcknowledgeNotification(executionId, id)` after successful processing. Acknowledgments must be in order for that execution. Reading does not acknowledge. Automatic and manual consumption cannot be mixed for the same notification queue.

For generic service data, use `DataHandler` or, without it, `TryReceiveData`. The service has no durable outgoing queue for generic data; the client buffers it in bounded memory and sends `dataAck` on reception. This is not an execution acknowledgment. Handler failure is exposed as `DriverLiveDataHandlerException`; arbitrary live data is not replayed durably.

Protocol v1 allows **one active execution subscription per connection**. `StartRecording` selects its execution; `Subscribe(executionId)` can change it explicitly. On reconnection, the latest subscription and application-acknowledged cursor are restored. Unread notifications already stored for older executions remain available and automatic callbacks process them too. To receive later server notifications for an older execution, subscribe to it again. Keep the prior subscription until its required final confirmation before switching to a new execution.

## Typed errors and recovery

| Type | Action |
| --- | --- |
| `DriverTransportException`, `DriverTimeoutException` | Supervisor reconnects and retries automatically |
| `DriverServiceException` code 429 or 5xx | Supervisor retries with capped exponential backoff and jitter |
| Permanent ingestion rejection, such as 400/403/409 | Row becomes `Blocked`; later rows wait behind it |
| `DriverDeliveryBlockedException` | Inspect `Code` and `Rejection` / `GetDelivery(id).Rejection` |
| Authentication 401, `DriverCertificateException`, `DriverProtocolException` | Connection pauses; correct cause and call `Resume()` |
| `DriverStorageException` | Retain source data when enqueue fails; background storage failures are retried |
| `DriverQueueFullException` | No new row committed; the caller must retain that source event and retry enqueueing |
| `DriverMessageIdentityException` | Same ID/sequence was reused with different content; correct source logic |
| `DriverQueueIdentityException` | Wrong machine or another client/process already owns this queue |

`DriverServiceException` exposes `Code`, `RequestId`, `Title`, `Errors`, and `IsRetryable`; no message parsing is required. Permanent rejections retain structured details in the durable snapshot. After correcting authorization or the service-side cause, explicitly call `RetryBlockedMessage(id)`; it preserves payload and queue position. If the original payload itself is invalid, retrying it unchanged will fail again: inspect/fix the producer and resolve the retained queue deliberately rather than silently dropping it. This version does not expose a destructive API for discarding or rewriting blocked contracts.

`Status` and `StatusChanged` expose connection state; handler failures never stop the delivery supervisor. These diagnostic callbacks run on a worker thread and should be short. `NotificationProcessingError` independently exposes application-consumer failures. Do not log keys, raw credential-provider values, or sensitive payloads.

## Durable storage and lifecycle

The store uses SQLite WAL and `synchronous=FULL`, with a process lease in `driver.lock`. One client owns one machine queue directory. Close via `await client.DisposeAsync()` before opening that directory in another process. `StopAsync` terminates background workers without deleting queued rows; create a new client instance to restart a stopped client.

Store the directory on reliable local writable storage and restrict its permissions to the Driver account and administrators. It contains unencrypted machining payloads and notification details; it contains no API key or TLS private key. Back up a stopped queue as a whole, including any WAL files. Do not delete it while pending/blocked contracts remain.

Capacity limits cover pending/blocked outgoing rows and unread notifications. Delivered receipts are retained by default. `PurgeDeliveredBefore` removes only older delivered rows not referenced by the high-level operation history; pending/blocked rows are never purged. High-level operation metadata and its referenced receipts remain to preserve idempotent start/end calls. Monitor storage growth and choose receipt retention intentionally.

The queue is bound to a machine, not a server storage epoch. If the service's ProgramData/history is deliberately reset, notification IDs can restart; plan a coordinated cursor/queue transition rather than silently reusing an old cursor. Do not clear outstanding outgoing events as part of that transition.

## Build and validate

```powershell
dotnet build driver/MachiningMonitor.Driver.Client -c Release -m:1
dotnet build examples/CompleteDriverUsage -c Release -m:1
dotnet run --project tests/MachiningMonitor.Checks -- --persistent-only
```

Example execution: configure `apiKey` directly in the settings block at the start of `examples/CompleteDriverUsage/Program.cs`. This example does not require an environment variable. Use the machine's Driver key, not the administrative key.

```powershell
dotnet run --project examples/CompleteDriverUsage -- SERVER MACHINE_GUID C:\DriverData\MachiningQueue
# Recover existing pending operations without creating a new program execution:
dotnet run --project examples/CompleteDriverUsage -- SERVER MACHINE_GUID C:\DriverData\MachiningQueue --recover-only
```

The example reports a real recording lifecycle to the configured service. It does not operate the CNC. Do not use the example's invented program/context fields as production machine data.
