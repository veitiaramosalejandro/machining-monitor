// Module: SimulationSession.cs
// Preserves context and event identities across HTTP and TCP TLS, including retries.
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Driver.Client;
using System.Security.Cryptography;
using System.Collections.Concurrent;

namespace DriverSimulator;
// One service connection can carry sequential executions; each run preserves its request identities on retry.

/// <summary>
/// Owns the simulator&apos;s service connection and retry-stable execution/event identities while
/// exposing received context and recording confirmations to the UI.
/// </summary>
public sealed class SimulationSession : IDisposable
{
    private readonly HttpClient client;
    private readonly PersistentDriverClient? sockets;
    private readonly SynchronizationContext? ownerContext = SynchronizationContext.Current;
    private readonly ConcurrentQueue<SimulationNotification> confirmedNotifications = new();
    private readonly HashSet<(string Execution, long Id)> displayedNotifications = new();

    /// <summary>Delivers unsolicited service data to the UI without interpreting it as CNC commands.</summary>
    public event Action<string>? SocketDataReceived;

    /// <summary>Notifies the editor after receiving a matching current context from the service.</summary>
    public event Action? CurrentContextUpdated;

    /// <summary>Publishes only service-issued notifications, never states inferred from polling or local timers.</summary>
    public event Action<SimulationNotification>? ServiceNotificationReceived;

    /// <summary>Publishes the service ingestion receipt for every context or event accepted by either transport.</summary>
    public event Action<SimulationEventReceipt>? EventReceiptReceived;

    /// <summary>Identifies how service confirmations reach this simulator session.</summary>
    public string TransportName => sockets is null ? "HTTP/HTTPS" : "TCP/TLS";
    // HTTP retains immutable payloads in memory; TLS also commits them to the reusable client's durable outbox.
    private string contextJson;
    private MachiningEvent? pendingStart;
    private MachiningEvent? pendingEnd;
    private long notificationCursor;
    private long nextEventSequence = 10;
    public bool NotificationsSupported { get; private set; } = true;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // ExecutionId links context, start, end and status queries. DriverSessionId identifies the Driver session; ContextId identifies its snapshot.
    public string ExecutionId { get; private set; } = Guid.NewGuid().ToString("N");

    private Guid session = Guid.NewGuid();
    private Guid context = Guid.NewGuid();
    public Guid Machine { get; }
    public string ProgramName { get; private set; }

    /// <summary>
    /// Optional work order for the next initial context; null retains legacy simulation defaults,
    /// while an explicitly empty value remains empty and is not replaced by the program name.
    /// </summary>
    public string? Work { get; private set; }
    private readonly string machineName;
    public bool StartAttempted { get; private set; }
    public bool StartAccepted { get; private set; }
    public bool EndAccepted { get; private set; }
    public bool RecordingTerminated { get; private set; }
    // Finished controls the UI: end HTTP acceptance OR a terminal state. EndAccepted does not prove that FFmpeg has closed the media files.
    public bool Finished => EndAccepted;
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public bool ExecutionFinished { get; private set; }
    public event Action<string>? ConnectionStatusChanged;

    // One connection can carry successive executions; each run has its own context and event identities.

    /// <summary>
    /// Creates the persistent TLS simulator connection and prepares its initial program and work order.
    /// </summary>
    public SimulationSession(string address, Guid machine, string key, string program, string machineName = "",string? work=null)
    {
        // Keep the same event identities after uncertain deliveries so retries cannot create duplicate executions.
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "tls" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
            throw new ArgumentException("Indique o endereço TCP/TLS do serviço, por exemplo tls://localhost:7443.");
        Machine = machine;
        this.machineName = machineName;
        if (Machine == Guid.Empty)
            throw new ArgumentException("Indique o identificador da máquina.");
        if (key.Length is < 32 or > 1024 || key.Any(char.IsWhiteSpace))
            throw new ArgumentException("Introduza a chave do Driver desta máquina.");
        if (string.IsNullOrWhiteSpace(program) || program.Length > 256)
            throw new ArgumentException("Indique um nome de programa até 256 caracteres.");
        client = new HttpClient
        {
            BaseAddress = uri.Scheme == "tls" ? new Uri("https://localhost:7243") : new Uri(uri.GetLeftPart(UriPartial.Authority)),
            Timeout = TimeSpan.FromSeconds(10)
        };
        // Use the machine Driver key, not the administrative key. Never log this header.
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        // Socket mode does not use the HTTP client for data or status; the key is sent only after the TLS handshake.
        if (uri.Scheme == "tls")
        {
            // A stable per-user, endpoint, and machine directory lets the next process recover unfinished deliveries.
            var queueRoot = Environment.GetEnvironmentVariable("DRIVERSIMULATOR_QUEUE_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MachiningMonitor", "DriverSimulator", "queues");
            var endpoint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{uri.Host.ToLowerInvariant()}:{uri.Port}:{machine:D}")));
            var caPath = Environment.GetEnvironmentVariable("MACHININGMONITOR_TLS_CA");
            // Reuse the legacy queue when free; other instances get independent
            // persistent slots rather than failing on the first queue lease.
            for(var slot=0; ; slot++)
            {
            try
            {
            sockets = new PersistentDriverClient(new DriverClientOptions
            {
                Host = uri.Host, Port = uri.Port > 0 ? uri.Port : 7443, MachineId = machine,
                QueueDirectory = slot==0?Path.Combine(queueRoot,endpoint):Path.Combine(queueRoot,endpoint,"instance-"+slot), ApiKeyProvider = _ => ValueTask.FromResult(key),
                TrustedCaCertificatePath = caPath, ReceiveCurrentContext = true,
                NotificationHandler = async (notification, token) =>
                {
                    var item = new SimulationNotification { Id = notification.Id, AtUtc = notification.AtUtc, State = notification.State, Detail = notification.Detail, ExecutionId = notification.ExecutionId };
                    // Complete UI/application handling before the shared client acknowledges its durable confirmation.
                    await DispatchToOwnerAsync(() =>
                    {
                        // A failed durable acknowledgment can replay a successfully displayed callback in this same UI session.
                        var identity = (notification.ExecutionId, notification.Id);
                        if (displayedNotifications.Contains(identity)) return;
                        ServiceNotificationReceived?.Invoke(item);
                        displayedNotifications.Add(identity);
                        if (notification.ExecutionId == ExecutionId) confirmedNotifications.Enqueue(item);
                    }, token).ConfigureAwait(false);
                },
                DataHandler = async (data, token) => await DispatchToOwnerAsync(() => {
                    if(data.Payload.TryGetProperty("kind",out var kind)&&kind.GetString()=="context"&&data.Payload.TryGetProperty("context",out var payload)) {
                        var incoming=AnalysisContextJson.Read(payload);
                        var previous=CurrentContext;
                        if(incoming.MachineId==Machine&&incoming.DriverSessionId==session&&incoming.ExecutionId==ExecutionId&&incoming.OccurredAtUtc>=previous.OccurredAtUtc){
                            contextJson=JsonSerializer.Serialize(incoming,Json);CurrentContextUpdated?.Invoke();
                        }
                    } else SocketDataReceived?.Invoke(data.Payload.GetRawText());
                }, token).ConfigureAwait(false),
                // The explicit private-CA laboratory mode retains the v66 simulator policy; the library defaults to online revocation.
                RevocationMode = string.IsNullOrWhiteSpace(caPath) ? System.Security.Cryptography.X509Certificates.X509RevocationMode.Online : System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
            });
            break;
            }
            catch(DriverQueueIdentityException) when(slot<255) { }
            }
            sockets.Subscribe(ExecutionId);
            sockets.StatusChanged += state => ownerContext?.Post(_ => ConnectionStatusChanged?.Invoke(state.State.ToString() + (state.Error is null ? "" : ": " + state.Error.Message)), null);
            sockets.Start();
        }
        ProgramName = program.Trim();
        Work=work?.Trim();
        contextJson = JsonSerializer.Serialize(SimulatedContext.Create(Machine, ProgramName, session, context, ExecutionId, DateTimeOffset.UtcNow, machineName,Work), Json);
    }

    // POST to the context or event ingestion endpoint. A 2xx response confirms HTTP acceptance, not physical capture startup or finalization.

    /// <summary>Sends the immutable payload through the selected transport and requires durable acceptance acknowledgment.</summary>
    private async Task Send(string route, string json)
    {
        if (sockets is not null)
        {
            // The TCP envelope adds correlation; the inner contract preserves the original IDs, sequences, and timestamps.
            try
            {
                var id = route == "contexts" ? sockets.EnqueueContext(JsonSerializer.Deserialize<MachiningContext>(json, Json)!) : sockets.EnqueueEvent(JsonSerializer.Deserialize<MachiningEvent>(json, Json)!);
                // A bounded UI wait does not cancel durable delivery; the supervisor continues retrying in the background.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var receipt = await sockets.WaitForDeliveryAsync(id, timeout.Token);
                await DispatchToOwnerAsync(() => EventReceiptReceived?.Invoke(new SimulationEventReceipt(route, receipt.MessageId, receipt.Status, receipt.Duplicate, receipt.ReceivedAtUtc)), CancellationToken.None);
                return;
            }
            catch (OperationCanceledException error) { throw new TaskCanceledException("A confirmação ainda não chegou. A mensagem permanece na fila persistente.", error); }
            catch (DriverClientException error)
            { throw new HttpRequestException(error.Message, error); }
        }
        // A successful POST confirms ingestion only; separate status polling confirms actual media capture.
        using var response = await client.PostAsync("/api/v6/" + route, new StringContent(json, Encoding.UTF8, "application/json"));
        if (response.IsSuccessStatusCode)
        {
            var receipt = await response.Content.ReadFromJsonAsync<SimulationEventReceipt>(Json);
            if (receipt is not null)
                EventReceiptReceived?.Invoke(receipt with { Route = route });
            return;
        }
        string? title = null;
        try
        {
            title = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString();
        }
        catch (Exception error)when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
        }

        throw new HttpRequestException($"Pedido recusado ({(int)response.StatusCode}). {title ?? response.ReasonPhrase}", null, response.StatusCode);
    }

    /// <summary>Sends a generated machining event and exposes the service receipt to the simulator UI.</summary>
    public Task<SimulationEventReceipt> SendOccurrenceAsync(EventOccurrence occurrence, string notes, JsonElement? value = null)
        => SendOccurrenceCoreAsync(occurrence, notes, value, allowPendingStart: false);

    /// <summary>
    /// Builds or reuses an immutable occurrence, queues its lifecycle companions and updates local state
    /// only after acceptance; shutdown can queue an end behind an unacknowledged start.
    /// </summary>
    private async Task<SimulationEventReceipt> SendOccurrenceCoreAsync(EventOccurrence occurrence, string notes, JsonElement? value, bool allowPendingStart)
    {
        if (occurrence == EventOccurrence.ExecutionStarted && ExecutionFinished)
            PrepareExecution(ProgramName);
        if (occurrence == EventOccurrence.ExecutionStarted && StartAccepted)
            throw new InvalidOperationException("A execução atual já foi iniciada.");
        if (occurrence != EventOccurrence.ExecutionStarted && ((!StartAccepted && !allowPendingStart) || ExecutionFinished || Finished))
            throw new InvalidOperationException("Envie primeiro o evento Início de execução.");
        if (occurrence == EventOccurrence.QualityClassificationChanged) throw new ArgumentException("A classificação é enviada pelo dispositivo de classificação.");
        if (occurrence == EventOccurrence.Unknown)
            throw new ArgumentException("Escolha um evento.");

        if (value is { } supplied) EventValueRules.Validate(occurrence, supplied);
        var occurredAt = DateTimeOffset.UtcNow;
        var sequence = nextEventSequence;
        var item = occurrence == EventOccurrence.ExecutionStarted && pendingStart is not null ? pendingStart :
            occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted && pendingEnd is not null ? pendingEnd : new MachiningEvent
        {
            SchemaVersion = 7,
            EventId = Guid.NewGuid(), MachineId = Machine, DriverSessionId = session,
            Sequence = sequence = sockets is not null ? sockets.AllocateSequence(session) : nextEventSequence++, OccurredAtUtc = occurredAt,
            ExecutionId = ExecutionId, ContextId = context,
            ProgramName = ProgramName, Simulation = occurrence == EventOccurrence.ExecutionStarted ? 1 : 0,
            Occurrence = occurrence,
            Value = occurrence == EventOccurrence.ExecutionStarted ? InitialValue(sequence, occurredAt) : occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted ? null : value?.Clone() ?? SampleValue(occurrence),
            Notes = notes.Trim()
        };
        if (occurrence == EventOccurrence.ExecutionStarted) { pendingStart = item; StartAttempted = true; }
        if (occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted) pendingEnd = item;
        var json = JsonSerializer.Serialize(item, Json);
        if (sockets is not null)
        {
            var id = sockets.EnqueueEvent(item);
            nextEventSequence = Math.Max(nextEventSequence, item.Sequence + (item.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted ? 3 : 1));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var receipt = await sockets.WaitForDeliveryAsync(id, timeout.Token);
            var mapped = new SimulationEventReceipt("events", receipt.MessageId, receipt.Status, receipt.Duplicate, receipt.ReceivedAtUtc, item.Occurrence, item.Value?.Clone());
            await DispatchToOwnerAsync(() => EventReceiptReceived?.Invoke(mapped), CancellationToken.None);
            ConfirmOccurrence(item);
            return mapped;
        }


        var statusChanges = LifecycleEvents.StatusChanges(item, item.Sequence + 1, item.Sequence + 2);
        if (statusChanges.Length > 0) nextEventSequence = Math.Max(nextEventSequence, item.Sequence + 3);
        using var response = await client.PostAsync("/api/v6/events", new StringContent(json, Encoding.UTF8, "application/json"));
        response.EnsureSuccessStatusCode();
        var httpReceipt = await response.Content.ReadFromJsonAsync<SimulationEventReceipt>(Json)
            ?? throw new JsonException("O serviço não devolveu o recibo do evento.");
        var result = httpReceipt with { Route = "events", Occurrence = item.Occurrence, Value = item.Value?.Clone() };
        EventReceiptReceived?.Invoke(result);
        foreach (var status in statusChanges)
        {
            using var statusResponse = await client.PostAsync("/api/v6/events", new StringContent(JsonSerializer.Serialize(status, MachiningContractJson.Options), Encoding.UTF8, "application/json"));
            statusResponse.EnsureSuccessStatusCode();
            var statusReceipt = await statusResponse.Content.ReadFromJsonAsync<SimulationEventReceipt>(Json) ?? throw new JsonException("Missing status receipt.");
            EventReceiptReceived?.Invoke(statusReceipt with { Route = "events", Occurrence = status.Occurrence, Value = status.Value?.Clone() });
        }
        ConfirmOccurrence(item);
        return result;
    }

    /// <summary>Uses the manual lifecycle path, including its two status events.
    /// Uncertain deliveries reuse the same persisted identities on retry.</summary>
    public async Task CompleteBeforeCloseAsync()
    {
        if (!StartAttempted) return;
        // In TLS mode even an unacknowledged start is durably queued. Queue its end
        // immediately behind it, so an offline close cannot leave a recovered start
        // without its matching end. Manual event validation remains unchanged.
        if (!StartAccepted && sockets is null) await SendOccurrenceAsync(EventOccurrence.ExecutionStarted, "");
        if (!ExecutionFinished)
            await SendOccurrenceCoreAsync(pendingEnd?.Occurrence ?? EventOccurrence.ExecutionCompleted, "Fecho do DriverSimulator", null, allowPendingStart: sockets is not null && StartAttempted);
        // Wait for all three ingestion receipts, independent of Analyzer snapshots.
        // A timeout leaves queued messages available for the next connection.
        if(sockets is not null) {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            if(pendingEnd is not null)await sockets.WaitForLifecycleDeliveryAsync(pendingEnd.EventId,timeout.Token);
        }
    }

    /// <summary>Returns a detached snapshot for initializing the event value editor.</summary>
    public MachiningContext CurrentContext => JsonSerializer.Deserialize<MachiningContext>(contextJson, Json)!;

    /// <summary>
    /// Builds the initial execution context using the start event&apos;s identity, sequence and
    /// timestamp, with Running/Machining boundary status.
    /// </summary>
    private JsonElement InitialValue(long sequence, DateTimeOffset occurredAt)
    {
        var initial = JsonSerializer.Deserialize<MachiningContext>(contextJson, Json)!;
        initial.ContextId = context; initial.MachineId = Machine; initial.DriverSessionId = session; initial.ExecutionId = ExecutionId;
        initial.Simulation = 1;
        initial.Sequence = sequence;
        initial.OccurredAtUtc = occurredAt;
        initial.MachineState = MachineState.Running;
        initial.MachineActivity = MachineActivity.Machining;
        return JsonSerializer.SerializeToElement(initial, Json);
    }

    /// <summary>
    /// Advances the local projected context and execution flags after the service accepts an occurrence.
    /// </summary>
    private void ConfirmOccurrence(MachiningEvent item)
    {
        var previous = JsonSerializer.Deserialize<MachiningContext>(contextJson, Json)!;
        var next = MachiningMonitor.Core.MachiningContextReducer.Advance(previous, item);
        if (next is not null) contextJson = JsonSerializer.Serialize(next, Json);
        if (item.Occurrence == EventOccurrence.ExecutionStarted)
        { StartedAt = item.OccurredAtUtc; StartAccepted = true; }
        else if (item.Occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
        {
            EndedAt = item.OccurredAtUtc;
            EndAccepted = true;
            ExecutionFinished = true;
        }
    }

    /// <summary>
    /// Allocates a new execution context and resets per-run retry/notification state before sending
    /// another CNC program start.
    /// </summary>
    /// <remarks>
    /// Omitting work preserves the previous work-order setting. Pass an empty string to clear it;
    /// neither operation changes the independently supplied program name.
    /// </remarks>
    public void PrepareExecution(string program,string? work=null)
    {
        if (StartAccepted && !ExecutionFinished)
            throw new InvalidOperationException("Termine ou aborte a execução atual antes de iniciar outra.");
        if (string.IsNullOrWhiteSpace(program) || program.Length > 256)
            throw new ArgumentException("Indique um nome de programa até 256 caracteres.");
        ProgramName = program.Trim();
        Work=work?.Trim()??Work;
        ExecutionId = Guid.NewGuid().ToString("N");
        session = Guid.NewGuid(); context = Guid.NewGuid(); nextEventSequence = 10;
        contextJson = JsonSerializer.Serialize(SimulatedContext.Create(Machine, ProgramName, session, context, ExecutionId, DateTimeOffset.UtcNow, machineName,Work), Json);
        pendingStart = null; pendingEnd = null; StartAttempted = false; StartAccepted = false;
        EndAccepted = false; RecordingTerminated = false; ExecutionFinished = false;
        StartedAt = null; EndedAt = null; notificationCursor = 0; displayedNotifications.Clear();
        sockets?.Subscribe(ExecutionId);
    }

    /// <summary>
    /// Provides a typed sample value for an occurrence when the operator has not supplied an explicit
    /// value.
    /// </summary>
    private static JsonElement? SampleValue(EventOccurrence occurrence) => occurrence switch
    {
        EventOccurrence.SpindleAdjusted or EventOccurrence.FeedAdjusted => JsonSerializer.SerializeToElement(Random.Shared.Next(50, 151)),
        EventOccurrence.ActualSpindleSpeedChanged => JsonSerializer.SerializeToElement(Random.Shared.Next(500, 5001)),
        EventOccurrence.ActualFeedRateChanged => JsonSerializer.SerializeToElement(Random.Shared.Next(100, 1501)),
        EventOccurrence.SPowerChanged or EventOccurrence.WPowerChanged => JsonSerializer.SerializeToElement(Random.Shared.Next(0, 101)),
        EventOccurrence.ToolUsageTimeChanged => JsonSerializer.SerializeToElement(Random.Shared.Next(0, 1001)),

        EventOccurrence.MachineStateChanged => JsonSerializer.SerializeToElement(MachineState.Running),
        EventOccurrence.MachineActivityChanged => JsonSerializer.SerializeToElement(MachineActivity.Machining),
        EventOccurrence.ToolChange => JsonSerializer.SerializeToElement(new { tool = "T" + Random.Shared.Next(1, 21).ToString("00") }),
        EventOccurrence.ToolMeasurement => JsonSerializer.SerializeToElement(new { toolHeightMm = Random.Shared.Next(35, 76) }),
        EventOccurrence.ContextChanged => JsonSerializer.SerializeToElement(new { @operator = "Operador " + Random.Shared.Next(1, 5) }),
        _ => null
    };

    /// <summary>Compatibility helper for console/tests; sends only the start occurrence.</summary>
    public async Task StartAsync() => await SendOccurrenceAsync(EventOccurrence.ExecutionStarted, "");

    // Stopping data transmission does not assert that the program execution completed.

    /// <summary>Stops this simulator's data transmission without creating a machining occurrence.</summary>
    public async Task StopAsync() => await SendOccurrenceAsync(EventOccurrence.ExecutionCompleted, "");

    /// <summary>Marshals shared-client callbacks to the simulator UI without blocking the network reader or acknowledging before handling.</summary>
    private async Task DispatchToOwnerAsync(Action action, CancellationToken token)
    {
        if (ownerContext is null || SynchronizationContext.Current == ownerContext) { token.ThrowIfCancellationRequested(); action(); return; }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ownerContext.Post(_ =>
        {
            try { token.ThrowIfCancellationRequested(); action(); completion.TrySetResult(); }
            catch (Exception error) { completion.TrySetException(error); }
        }, null);
        await completion.Task.WaitAsync(token).ConfigureAwait(false);
    }

    // Poll the actual state: recording confirms capture; completed/aborted/failed/etc. are terminal. A 404 may be transient.

    /// <summary>Fetches the actual recording lifecycle for this machine and execution, allowing for an initial missing journal entry.</summary>
    public async Task<ExecutionStatus?> StatusAsync()
    {
        if (sockets is not null)
        {
            // The same connection retrieves the actual state without using the HTTP endpoint.
            try
            {
                var value = await sockets.GetExecutionStatusAsync(ExecutionId);
                var status = value?.Deserialize<ExecutionStatus>(Json);
                if (status?.State is "completed" or "aborted" or "failed" or "interrupted" or "disabled" or "missed" or "conflict" or "ended_without_start") RecordingTerminated = true;
                return status;
            }
            catch (DriverClientException error)
            { throw new HttpRequestException(error.Message, error); }
        }
        using var response = await client.GetAsync("/api/recording/execution/" + Uri.EscapeDataString(Machine.ToString("D")) + "/" + Uri.EscapeDataString(ExecutionId));
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var record = await response.Content.ReadFromJsonAsync<ExecutionStatus>(Json);
        if (record?.State is "completed" or "aborted" or "failed" or "interrupted" or "disabled" or "missed" or "conflict" or "ended_without_start")
            RecordingTerminated = true;
        return record;
    }

    // Incremental execution history: after is the last consumed Id. Advance the cursor only after reading the pages in this call.

    /// <summary>Reads new recording notifications after the last acknowledged cursor and maps them into simulator log entries.</summary>
    public async Task<List<SimulationNotification>> NotificationsAsync()
    {
        // Advance the cursor from service-issued notification identifiers so periodic polling does not repeatedly display old messages.
        var result = new List<SimulationNotification>();
        var cursor = notificationCursor;
        if (sockets is not null)
        {
            // Drain the queue in the UI context: the network reader never writes directly to controls.
            // The cursor advances only after consuming notifications; reconnection may repeat previously seen IDs.
            // Callbacks already process and acknowledge incoming data; this queue only refreshes the current execution panel.
            while (confirmedNotifications.TryDequeue(out var item)) result.Add(item);
            return result;
        }
        if (!NotificationsSupported)
            return result;
        for (var page = 0; page < 10; page++)
        {
            using var response = await client.GetAsync("/api/recording/notifications/" + Uri.EscapeDataString(Machine.ToString("D")) + "/" + Uri.EscapeDataString(ExecutionId) + "?after=" + cursor + "&limit=100");
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return result;
            response.EnsureSuccessStatusCode();
            var batch = (await response.Content.ReadFromJsonAsync<NotificationPage>(Json))!;
            // An older service may return no notification page. Keep status polling usable.
            if (batch.Items is null)
            {
                NotificationsSupported = false;
                return result;
            }

            foreach (var item in batch.Items.OrderBy(item => item.Id))
                if (item.Id > cursor)
                {
                    result.Add(item);
                    cursor = item.Id;
                }

            if (!batch.HasMore)
                break;
            if (batch.Items.Count == 0)
                break;
        }

        notificationCursor = cursor;
        return PublishServiceNotifications(result);
    }

    /// <summary>Notifies the UI once per consumed service notification; the transport cursor filters replayed IDs.</summary>
    private List<SimulationNotification> PublishServiceNotifications(List<SimulationNotification> notifications)
    {
        foreach (var notification in notifications)
            ServiceNotificationReceived?.Invoke(notification);
        return notifications;
    }

    /// <summary>Releases HTTP and TLS without fabricating an end event for an execution still in progress.</summary>
    public void Dispose() { sockets?.DisposeAsync().AsTask().GetAwaiter().GetResult(); client.Dispose(); }
}

// Service status DTO. DurationSeconds comes from the service; the window timer does not measure actual media duration.

/// <summary>
/// Describes the service-reported capture state and timing shown for the current simulator execution.
/// </summary>
public sealed class ExecutionStatus
{
    public Guid MachineId { get; set; }
    // ExecutionId links context, start, end and status queries. DriverSessionId identifies the Driver session; ContextId identifies its snapshot.
    public string ExecutionId { get; set; } = "";
    public string State { get; set; } = "";
    public string? Detail { get; set; }
    public double DurationSeconds { get; set; }
}

// Notification ordered by Id: use State for logic and Detail for display/diagnostics, never parse prose as a protocol.

/// <summary>
/// Carries a recording outcome and cursor received from the service rather than inferred from the local
/// simulator timer.
/// </summary>
public sealed class SimulationNotification
{
    public string? ExecutionId { get; set; }
    public long Id { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public string State { get; set; } = "";
    public string? Detail { get; set; }
}

// History page. This implementation derives the cursor from received IDs and uses HasMore to request the next page.

/// <summary>
/// Groups service recording notifications with the cursor needed to request the next page.
/// </summary>
public sealed class NotificationPage
{
    public List<SimulationNotification>? Items { get; set; }
    public long NextCursor { get; set; }
    public bool HasMore { get; set; }
}

// Durable ingestion receipt returned by the service for a context or event message.

/// <summary>
/// Combines the service ingestion receipt with the actual occurrence/value used for concise simulator
/// acknowledgment logging.
/// </summary>
public sealed record SimulationEventReceipt(
    string? Route,
    Guid MessageId,
    string Status,
    bool Duplicate,
    DateTimeOffset ReceivedAtUtc,
    EventOccurrence? Occurrence = null,
    JsonElement? Value = null);
