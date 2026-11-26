using System.Net;
using System.Text;
using MachiningMonitor.Contracts;
using MachiningMonitor.DriverIntegration;

// Exercise the integration class without using a CNC or external service.

/// <summary>
/// Verifies sample Driver execution identity and lifecycle payloads against a recording HTTP handler.
/// </summary>
internal static class DriverFlowChecks
{

    /// <summary>Verifies the minimal Driver client&apos;s start, stop and retry identities through an isolated fake HTTP transport.</summary>
    public static async Task Run()
    {
        // Summary: Stops this isolated test scenario when its expected behavior is not observed.
        static void Check(bool ok)
        {
            if (!ok)
                throw new Exception("Driver flow check failed.");
        }

        var handler = new CaptureService();
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://test.invalid")
        };
        long sequence = 1;
        // Summary: Creates a fresh valid execution context for an independent simulated Driver run.
        MachiningContext Context() => new()
        {
            MachineId = Guid.NewGuid(),
            MachineName = "SolidSET resource",
            ContextId = Guid.NewGuid(),
            DriverSessionId = Guid.NewGuid(),
            Sequence = 1,
            OccurredAtUtc = DateTimeOffset.UtcNow,
            ExecutionId = Guid.NewGuid().ToString("N")
        };
        var recording = new RecordingExecution(client, Context(), () => ++sequence);
        try
        {
            await recording.StartAsync();
            throw new Exception("Expected a transient POST failure.");
        }
        catch (HttpRequestException)
        {
        }

        handler.States.Enqueue(null);
        handler.States.Enqueue("recording");
        Check((await recording.StartAsync()).State == "recording");
        Check(handler.StartBodies.Count == 2 && handler.StartBodies[0] == handler.StartBodies[1]);
        handler.States.Enqueue("stopping");
        handler.States.Enqueue("completed");
        Check((await recording.StopAsync()).State == "completed" && sequence == 3);
        var aborted = new RecordingExecution(client, Context(), () => ++sequence);
        handler.States.Enqueue("recording");
        await aborted.StartAsync();
        handler.States.Enqueue("aborted");
        Check((await aborted.StopAsync(true)).State == "aborted");
        var disabled = new RecordingExecution(client, Context(), () => ++sequence);
        handler.States.Enqueue("disabled");
        try
        {
            await disabled.StartAsync();
            throw new Exception("Expected disabled capture failure.");
        }
        catch (InvalidOperationException error)when (error.Message.Contains("disabled"))
        {
        }

        var cancelled = new RecordingExecution(client, Context(), () => ++sequence);
        handler.States.Enqueue("starting");
        using (var token = new CancellationTokenSource(50))
        {
            try
            {
                await cancelled.StartAsync(token.Token);
                throw new Exception("Expected cancelled polling.");
            }
            catch (OperationCanceledException)when (token.IsCancellationRequested)
            {
            }
        }

        handler.States.Enqueue("completed");
        Check((await cancelled.StopAsync()).State == "completed");
        Console.WriteLine("PASS: Driver start/end confirmation, stable retry identities, transient 404, abort, terminal failure and cancellation followed by explicit end.");
    }

    /// <summary>
    /// Captures sample HTTP requests and returns controlled service responses for identity/lifecycle
    /// assertions.
    /// </summary>
    private sealed class CaptureService : HttpMessageHandler
    {
        public readonly Queue<string?> States = new();
        public readonly List<string> StartBodies = new();

        /// <summary>Records fake Driver requests and supplies controlled lifecycle responses to verify retry behavior without a real CNC.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
            {
                var state = States.Dequeue();
                return state is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"state\":\"" + state + "\"}", Encoding.UTF8, "application/json")
                };
            }

            var body = await request.Content!.ReadAsStringAsync(token);
            if (body.Contains("ExecutionStarted"))
            {
                StartBodies.Add(body);
                if (StartBodies.Count == 1)
                    return new(HttpStatusCode.ServiceUnavailable);
            }

            return new(HttpStatusCode.Accepted);
        }
    }
}
