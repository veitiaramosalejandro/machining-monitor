using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.DriverIntegration;

/// <summary>Sends one CNC program execution's context, start and end, and confirms the actual recording state.</summary>
/// <remarks>
/// Keep one instance per program execution and call its methods sequentially; this class is not thread-safe.
/// MachineId is the permanent resource GUID, while ExecutionId identifies this particular program run.
/// Reuse this instance after an uncertain HTTP response: cached messages preserve IDs, sequences and timestamps.
/// Cached state is held only in memory. A production Driver must persist its outgoing messages before sending
/// and recover them after restart. The class does not control the CNC or start/stop FFmpeg directly.
/// </remarks>
public sealed class RecordingExecution
{
    /// <summary>Uses camelCase JSON properties; enum converters are supplied by the shared contracts.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Caller-owned HTTP connection settings and authentication; this class does not dispose the client.</summary>
    private readonly HttpClient http;

    /// <summary>Immutable snapshot linking the permanent machine, Driver session, context and program execution.</summary>
    private readonly MachiningContext context;

    /// <summary>Caller-provided counter shared with every message producer in the same machine/Driver session.</summary>
    private readonly Func<long> nextSequence;

    /// <summary>Context serialized once so uncertain deliveries can be retried with identical content.</summary>
    private readonly string contextJson;

    /// <summary>Start event cached on the first attempt; null means no start event has been prepared.</summary>
    private string? startJson;

    /// <summary>End event cached on the first stop attempt; preparing it prevents restarting this execution.</summary>
    private string? endJson;

    /// <summary>True only after the context POST returned success; says nothing about actual media capture.</summary>
    private bool contextAccepted;

    /// <summary>Records a start attempt even if its acknowledgment is lost, permitting a subsequent end request.</summary>
    private bool startAttempted;

    /// <summary>Fixes normal completion versus abortion for all retries of this execution's end.</summary>
    private bool? abortedEnd;

    /// <summary>Prepares a client for an existing, valid context belonging to one program execution.</summary>
    /// <param name = "http">Reusable client with the service origin as BaseAddress, a finite request timeout and the machine Driver key in X-Api-Key. HTTPS certificates must be trusted.</param>
    /// <param name = "context">Actual CNC snapshot with a permanent MachineId, distinct ExecutionId, non-empty ContextId/DriverSessionId, positive Sequence and actual UTC timestamp. MachineName may change independently of MachineId.</param>
    /// <param name = "nextSequence">Returns the next positive sequence after the context's sequence. Share it across all producers in this Driver session and preserve delivery order.</param>
    /// <exception cref = "ArgumentException">The machine GUID is empty or the program execution identifier is missing.</exception>
    /// <remarks>The caller creates identities and supplies actual machine values. The constructor serializes the context but sends no request.</remarks>
    public RecordingExecution(HttpClient http, MachiningContext context, Func<long> nextSequence)
    {
        this.http = http;
        this.context = context;
        this.nextSequence = nextSequence;
        if (context.MachineId == Guid.Empty)
            throw new ArgumentException("MachineId must be the permanent machine GUID from the service or SolidSET.");
        if (string.IsNullOrWhiteSpace(context.ExecutionId))
            throw new ArgumentException("ExecutionId is required.");
        contextJson = JsonSerializer.Serialize(context, Json);
    }

    /// <summary>Sends the context and ExecutionStarted, then waits for the service to report recording.</summary>
    /// <param name = "token">Cancels local HTTP work and polling. Cancellation does not send an end event or stop a remote capture.</param>
    /// <returns>The service status observed with State equal to recording, rather than merely an HTTP acknowledgment.</returns>
    /// <exception cref = "InvalidOperationException">An end event already exists, the status request is rejected, or a different terminal recording state is observed.</exception>
    /// <exception cref = "HttpRequestException">The POST fails or is rejected. Authentication/validation failures must be corrected; transient failures can be retried on this instance.</exception>
    /// <exception cref = "TimeoutException">Recording was not confirmed within the polling deadline.</exception>
    /// <exception cref = "OperationCanceledException">The caller cancels, or the individual POST reaches the HTTP client's timeout.</exception>
    /// <remarks>
    /// Invoke when the CNC actually starts its program. Context acceptance is remembered; an unconfirmed context
    /// is resent unchanged. The start JSON is created once, so repeating this method does not create a new event.
    /// The status wait lasts up to 60 seconds after the POST succeeds. A lost response does not prove rejection.
    /// Do not block reception of CNC end events while awaiting confirmation; cancel and await this call before
    /// sending an end on the same instance if the program finishes first.
    /// </remarks>
    public async Task<RecordingStatus> StartAsync(CancellationToken token = default)
    {
        if (endJson is not null)
            throw new InvalidOperationException("This execution already has an end event.");
        if (!contextAccepted)
        {
            // Remember acceptance only after a successful response; uncertain delivery is retried with identical JSON.
            await PostAsync("contexts", contextJson, token);
            contextAccepted = true;
        }

        // Allocate the event once. Retrying changes neither EventId nor Sequence, so the service can deduplicate it.
        startJson ??= CreateEvent(EventOccurrence.ExecutionStarted);
        startAttempted = true;
        await PostAsync("events", startJson, token);
        // HTTP acceptance is not proof of media: the worker still has to validate sources and start FFmpeg.
        return await WaitAsync("recording", TimeSpan.FromSeconds(60), token);
    }

    /// <summary>Sends normal completion or abortion for this execution and waits for its matching terminal state.</summary>
    /// <param name = "aborted">False sends ExecutionCompleted and expects completed; true sends ExecutionAborted and expects aborted. Do not change this choice on a retry.</param>
    /// <param name = "token">Cancels the local request/wait only. Use a fresh, non-cancelled token when ending after a cancelled start wait.</param>
    /// <returns>Confirmed completed/aborted status. Inspect Detail for partial failures; completion alone does not guarantee every source was recorded.</returns>
    /// <exception cref = "InvalidOperationException">No start was attempted, the end type changes, the status request is rejected, or an unexpected terminal state is observed.</exception>
    /// <exception cref = "HttpRequestException">The end POST fails or returns a non-success status.</exception>
    /// <exception cref = "TimeoutException">Finalization was not confirmed within the polling deadline.</exception>
    /// <exception cref = "OperationCanceledException">The caller cancels, or the individual POST reaches the HTTP client's timeout.</exception>
    /// <remarks>
    /// Call at the actual CNC end/abort using the same instance as the start. Start need not have been confirmed:
    /// after an uncertain start response the server may already be capturing. The end is cached once and retried
    /// unchanged. The status wait lasts up to 180 seconds after POST acceptance and includes media finalization.
    /// If the wait fails, retain the execution and reconcile/retry; never invent a second execution to stop the first.
    /// </remarks>
    public async Task<RecordingStatus> StopAsync(bool aborted = false, CancellationToken token = default)
    {
        if (!startAttempted)
            throw new InvalidOperationException("No start request has been attempted.");
        if (abortedEnd.HasValue && abortedEnd.Value != aborted)
            throw new InvalidOperationException("Do not change the end type when retrying.");
        // Once chosen, normal completion versus abortion cannot change during an uncertain-delivery retry.
        abortedEnd = aborted;
        endJson ??= CreateEvent(aborted ? EventOccurrence.ExecutionAborted : EventOccurrence.ExecutionCompleted);
        await PostAsync("events", endJson, token);
        return await WaitAsync(aborted ? "aborted" : "completed", TimeSpan.FromSeconds(180), token);
    }

    /// <summary>Builds a single execution event linked to the same machine, session, context and program run.</summary>
    /// <param name = "occurrence">ExecutionStarted, ExecutionCompleted or ExecutionAborted as selected by the public operation.</param>
    /// <returns>Serialized JSON containing a new EventId, the next shared sequence and the first-call UTC timestamp.</returns>
    /// <remarks>Called only when preparing the cached event. Invoke public operations promptly at the CNC event time; retries must not regenerate this payload.</remarks>
    private string CreateEvent(EventOccurrence occurrence) => JsonSerializer.Serialize(new MachiningEvent { EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId, ContextId = context.ContextId, ExecutionId = context.ExecutionId, Sequence = nextSequence(), OccurredAtUtc = DateTimeOffset.UtcNow, Category = EventCategory.Execution, Occurrence = occurrence }, Json);

    /// <summary>Submits one pre-serialized context/event and checks HTTP acceptance.</summary>
    /// <param name = "route">Ingestion resource name: contexts or events.</param>
    /// <param name = "json">Previously cached body; retries must reuse these exact bytes and identities.</param>
    /// <param name = "token">Cancels the HTTP operation, without undoing anything already accepted remotely.</param>
    /// <exception cref = "HttpRequestException">Network failure or non-success response, including authentication, validation, conflict or server errors.</exception>
    /// <remarks>No automatic POST retry is performed here. The Driver owns retry/backoff and durable delivery. A successful POST does not confirm recording state.</remarks>
    private async Task PostAsync(string route, string json, CancellationToken token)
    {
        using var response = await http.PostAsync("/api/v6/" + route, new StringContent(json, Encoding.UTF8, "application/json"), token);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Polls the execution status until the expected state, an incompatible terminal state, cancellation or timeout.</summary>
    /// <param name = "expected">State required by the caller: recording, completed or aborted.</param>
    /// <param name = "timeout">Total polling budget, separate from the POST duration and inclusive of polling delays/requests.</param>
    /// <param name = "token">External cancellation; caller cancellation is propagated rather than converted to a timeout.</param>
    /// <returns>The actual status returned by the service when its State matches expected.</returns>
    /// <exception cref = "InvalidOperationException">Unexpected terminal state, empty successful response, or non-transient HTTP rejection.</exception>
    /// <exception cref = "TimeoutException">The local polling budget expires. Remote recording may still be active.</exception>
    /// <exception cref = "OperationCanceledException">The caller cancels the wait.</exception>
    /// <remarks>
    /// Polls approximately once per second. Initial 404, rate limiting, server errors and network/request-timeout
    /// failures are retried within the budget. Other HTTP rejections fail immediately. Malformed JSON is surfaced
    /// rather than treated as a successful status. URI-escaped identifiers prevent path characters from changing
    /// the route. This method only observes status; it never starts or stops the remote capture.
    /// </remarks>
    private async Task<RecordingStatus> WaitAsync(string expected, TimeSpan timeout, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        var path = "/api/recording/execution/" + Uri.EscapeDataString(context.MachineId.ToString("D")) + "/" + Uri.EscapeDataString(context.ExecutionId!);
        try
        {
            while (true)
            {
                try
                {
                    using var response = await http.GetAsync(path, deadline.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        var status = await response.Content.ReadFromJsonAsync<RecordingStatus>(Json, deadline.Token) ?? throw new InvalidOperationException("Empty status response.");
                        if (status.State == expected)
                            return status;
                        if (status.State is "completed" or "aborted" or "failed" or "interrupted" or "disabled" or "missed" or "conflict" or "ended_without_start")
                            throw new InvalidOperationException($"Expected {expected}; actual state: {status.State}. {status.Detail}");
                    }
                    else if (response.StatusCode != HttpStatusCode.NotFound && response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500)
                        throw new InvalidOperationException($"Status request rejected: HTTP {(int)response.StatusCode}.");
                }
                catch (HttpRequestException)
                {
                } // Retry transient GET errors within the polling deadline.
                catch (OperationCanceledException)when (!deadline.IsCancellationRequested)
                {
                }

                await Task.Delay(1000, deadline.Token);
            }
        }
        catch (OperationCanceledException)when (!token.IsCancellationRequested)
        {
            // A local timeout does not stop capture or prove that the POST was rejected.
            throw new TimeoutException($"Recording state '{expected}' was not confirmed. Keep this execution and check the service.");
        }
    }
}

/// <summary>Fields of the service status response needed by the minimal Driver integration.</summary>
/// <remarks>Use State for lifecycle decisions and Detail for display/diagnostics; do not parse translated prose as protocol.</remarks>
public sealed class RecordingStatus
{
    /// <summary>Service lifecycle state, such as starting, recording, stopping, completed, aborted or failed.</summary>
    public string State { get; set; } = "";

    /// <summary>Optional diagnostic text, including partial source failures even when completion succeeds.</summary>
    public string? Detail { get; set; }

    /// <summary>Recorded duration in seconds reported by the service; this is not the Driver's HTTP wait duration.</summary>
    public double DurationSeconds { get; set; }
}
