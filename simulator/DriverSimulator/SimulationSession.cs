// Module: SimulationSession.cs
// Preserves context and event identities across HTTP and TCP TLS, including retries.
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace DriverSimulator;
// One execution, with stable request identities even when the user retries after a timeout.
public sealed class SimulationSession : IDisposable
{
    private readonly HttpClient client;
    private readonly DriverSocketClient? sockets;
    /// <summary>Delivers unsolicited service data to the UI without interpreting it as CNC commands.</summary>
    public event Action<string>? SocketDataReceived;
    /// <summary>Publishes only service-issued notifications, never states inferred from polling or local timers.</summary>
    public event Action<SimulationNotification>? ServiceNotificationReceived;
    /// <summary>Identifies how service confirmations reach this simulator session.</summary>
    public string TransportName => sockets is null ? "HTTP/HTTPS" : "TCP/TLS";
    // Requests are serialized in memory: retries preserve IDs, sequence and original timestamps. A production Driver needs a durable disk queue.
    private readonly string contextJson;
    private string? startJson;
    private string? endJson;
    private bool contextAccepted;
    private long notificationCursor;
    public bool NotificationsSupported { get; private set; } = true;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // ExecutionId links context, start, end and status queries. DriverSessionId identifies the Driver session; ContextId identifies its snapshot.
    public string ExecutionId { get; } = Guid.NewGuid().ToString("N");

    private readonly Guid session = Guid.NewGuid();
    private readonly Guid context = Guid.NewGuid();
    public Guid Machine { get; }
    public string ProgramName { get; }
    public bool StartAttempted { get; private set; }
    public bool StartAccepted { get; private set; }
    public bool EndAccepted { get; private set; }
    public bool RecordingTerminated { get; private set; }
    // Finished controls the UI: end HTTP acceptance OR a terminal state. EndAccepted does not prove that FFmpeg has closed the media files.
    public bool Finished => EndAccepted || RecordingTerminated;
    public DateTimeOffset? StartedAt { get; private set; }

    // One instance per program execution. Validate the machine key; HTTPS uses the normal system certificate validation.

    /// <summary>Prepares an execution and selects HTTP/HTTPS or TLS sockets from the address scheme.</summary>
    public SimulationSession(string address, Guid machine, string key, string program, string machineName = "")
    {
        // Keep the same event identities after uncertain deliveries so retries cannot create duplicate executions.
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "tls") || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath is not ("/" or "/recording"))
            throw new ArgumentException("Indique https://localhost:7243 ou tls://localhost:7443.");
        Machine = machine;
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
        if (uri.Scheme == "tls") sockets = new DriverSocketClient(uri.Host, uri.Port > 0 ? uri.Port : 7443, key, machine, ExecutionId, Environment.GetEnvironmentVariable("MACHININGMONITOR_TLS_CA"));
        ProgramName = program.Trim();
        contextJson = JsonSerializer.Serialize(SimulatedContext.Create(Machine, ProgramName, session, context, ExecutionId, DateTimeOffset.UtcNow, machineName), Json);
    }

    // Create an execution event with the context IDs. Web JSON uses camelCase; Contracts enum converters emit names such as ExecutionStarted.

    /// <summary>Serializes an execution event linked to this context and Driver session with the supplied occurrence and sequence.</summary>
    private string Event(EventOccurrence occurrence, long sequence) => JsonSerializer.Serialize(new MachiningEvent { EventId = Guid.NewGuid(), MachineId = Machine, DriverSessionId = session, Sequence = sequence, OccurredAtUtc = DateTimeOffset.UtcNow, ExecutionId = ExecutionId, ContextId = context, Category = EventCategory.Execution, Occurrence = occurrence }, Json);
    // POST to the context or event ingestion endpoint. A 2xx response confirms HTTP acceptance, not physical capture startup or finalization.

    /// <summary>Sends the immutable payload through the selected transport and requires durable acceptance acknowledgment.</summary>
    private async Task Send(string route, string json)
    {
        if (sockets is not null)
        {
            // The TCP envelope adds correlation; the inner contract preserves the original IDs, sequences, and timestamps.
            try
            {
                var reply = await sockets.RequestAsync(route == "contexts" ? "context" : "event", JsonSerializer.Deserialize<JsonElement>(json));
                if (reply.Type != "receipt") throw new IOException("Missing durable socket receipt.");
                return;
            }
            catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
            { throw new HttpRequestException(error.Message, error); }
        }
        // A successful POST confirms ingestion only; separate status polling confirms actual media capture.
        using var response = await client.PostAsync("/api/v6/" + route, new StringContent(json, Encoding.UTF8, "application/json"));
        if (response.IsSuccessStatusCode)
            return;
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

    // Start button: send context first (Sequence=1), then ExecutionStarted (Sequence=2). Keep the session if a response is lost.

    /// <summary>Sends the context and start event in order while retaining acceptance state for safe retries.</summary>
    public async Task StartAsync()
    {
        // Reuse cached payloads after a lost response; do not allocate another execution just to retry a request.
        if (Finished)
            throw new InvalidOperationException("Esta execução já foi terminada.");
        if (StartAccepted)
            return;
        if (!contextAccepted)
        {
            await Send("contexts", contextJson);
            contextAccepted = true;
        }

        // ??= creates the event only once: retries send the exact same EventId, timestamp and body.
        startJson ??= Event(EventOccurrence.ExecutionStarted, 2);
        StartAttempted = true;
        await Send("events", startJson);
        StartAccepted = true;
        StartedAt ??= DateTimeOffset.UtcNow;
    }

    // Stop button: send ExecutionCompleted (Sequence=3) for the same execution, even if the start response was lost after a timeout.

    /// <summary>Sends the matching program-end event without changing its identity between attempts.</summary>
    public async Task StopAsync()
    {
        if (Finished)
            return;
        if (!StartAttempted)
            throw new InvalidOperationException("Ainda não foi enviado um início de execução.");
        // This simulator sends a normal end. For an actual abort use ExecutionAborted with the same execution identity; do not send both as normal ends.
        endJson ??= Event(EventOccurrence.ExecutionCompleted, 3);
        await Send("events", endJson);
        EndAccepted = true;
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
                var socketResponse = await sockets.RequestAsync("status", new { executionId = ExecutionId });
                var value = socketResponse.Payload.GetProperty("execution");
                var status = value.ValueKind == JsonValueKind.Null ? null : value.Deserialize<ExecutionStatus>(Json);
                if (status?.State is "completed" or "aborted" or "failed" or "interrupted" or "disabled" or "missed" or "conflict" or "ended_without_start") RecordingTerminated = true;
                return status;
            }
            catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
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
            while (sockets.TryReceive(out var message))
            {
                if (message!.Type == "data") SocketDataReceived?.Invoke(message.Payload.GetRawText());
                else if (message.Type == "notification")
                {
                    var item = message.Payload.GetProperty("notification").Deserialize<SimulationNotification>(Json)!;
                    if (item.Id > notificationCursor) { result.Add(item); notificationCursor = item.Id; }
                }
            }
            sockets.SetNotificationCursor(notificationCursor);
            return PublishServiceNotifications(result);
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
    public void Dispose() { sockets?.Dispose(); client.Dispose(); }
}

// Service status DTO. DurationSeconds comes from the service; the window timer does not measure actual media duration.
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
public sealed class SimulationNotification
{
    public long Id { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public string State { get; set; } = "";
    public string? Detail { get; set; }
}

// History page. This implementation derives the cursor from received IDs and uses HasMore to request the next page.
public sealed class NotificationPage
{
    public List<SimulationNotification>? Items { get; set; }
    public long NextCursor { get; set; }
    public bool HasMore { get; set; }
}
