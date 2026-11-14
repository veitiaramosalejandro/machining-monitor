// Module: Program.cs
// Sends a sample CNC context and execution sequence over HTTP, retaining request identities during bounded retries.
using System.Net;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace DriverSimulator;
internal static class ConsoleSimulation
{
    // Arguments: URL, machine, duration in seconds and program. Read the key from MACHININGMONITOR_API_KEY, not a command-line argument.

    /// <summary>Runs command-line simulation using the same event and status client as the desktop simulator.</summary>
    public static async Task<int> Run(string[] args)
    {
        // Parse actual connection settings, send a program lifecycle and report the observed service state before exiting.
        var baseUrl = args.ElementAtOrDefault(0) ?? "https://localhost:7243";
        if (!Guid.TryParse(args.ElementAtOrDefault(1), out var machine) || machine == Guid.Empty)
        {
            Console.Error.WriteLine("Provide the machine GUID as the second argument.");
            return 1;
        }

        var holdSeconds = 20;
        if (args.Length > 2 && (!int.TryParse(args[2], out holdSeconds) || holdSeconds is < 1 or > 3600))
        {
            Console.Error.WriteLine("The optional third argument is the recording duration in seconds (1-3600).");
            return 1;
        }

        var programName = args.ElementAtOrDefault(3)?.Trim() ?? "SIMULATION.NC";
        if (string.IsNullOrWhiteSpace(programName) || programName.Length > 256)
        {
            Console.Error.WriteLine("Program name must contain 1-256 characters.");
            return 1;
        }

        var key = Environment.GetEnvironmentVariable("MACHININGMONITOR_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            Console.Error.WriteLine("Set MACHININGMONITOR_API_KEY before running the simulator.");
            return 1;
        }

        if (baseUrl.StartsWith("tls://", StringComparison.OrdinalIgnoreCase))
        {
            // The TCP test uses the same session as the UI, receives push messages, and keeps the connection open during execution.
            // The short period after completion allows the final service notification to be observed.
            using var simulation = new SimulationSession(baseUrl, machine, key, programName, args.ElementAtOrDefault(4) ?? "");
            simulation.SocketDataReceived += data => Console.WriteLine("TCP service data: " + data);
            await simulation.StartAsync();
            Console.WriteLine("TCP context and start durably accepted. Waiting for service notifications/data.");
            for (var second = 0; second < holdSeconds + 5; second++)
            {
                if (second == holdSeconds) await simulation.StopAsync();
                // Polling keeps connection recovery and lifecycle state current; only actual service messages are logged.
                await simulation.StatusAsync();
                foreach (var item in await simulation.NotificationsAsync()) Console.WriteLine(SimulatorLog.ServiceConfirmation(simulation.TransportName, item));
                await Task.Delay(1000);
            }
            return 0;
        }
        using var client = new HttpClient
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        // These IDs are shared by the entire simulation. A real Driver keeps DriverSessionId for its session and increments Sequence across messages.
        var session = Guid.NewGuid();
        var execution = Guid.NewGuid().ToString("N");
        var contextId = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var messages = new List<(string Path, object Payload)>
        {
            ("contexts", SimulatedContext.Create(machine, programName, session, contextId, execution, at, args.ElementAtOrDefault(4) ?? ""))
        };
        // Adds a sample occurrence to the shared simulation session, applying any occurrence-specific payload fields.
        // Summary: Builds or submits a test CNC execution event while retaining the scenario's machine and sequence linkage.
        void Event(long sequence, EventCategory category, EventOccurrence occurrence, Action<Dictionary<string, object?>>? fields = null)
        {
            var value = new Dictionary<string, object?>
            {
                ["schemaVersion"] = 6,
                ["eventId"] = Guid.NewGuid(),
                ["machineId"] = machine,
                ["driverSessionId"] = session,
                ["sequence"] = sequence,
                ["occurredAtUtc"] = at,
                ["executionId"] = execution,
                ["contextId"] = contextId,
                ["category"] = category,
                ["occurrence"] = occurrence
            };
            fields?.Invoke(value);
            messages.Add(("events", value));
        }

        // Start and end are program events; intermediate adjustment, measurement and quality events are optional for a minimal test.
        Event(2, EventCategory.Execution, EventOccurrence.ExecutionStarted);
        Event(3, EventCategory.Adjustment, EventOccurrence.SpindleAdjusted, x => x["adjustedSpindleRpm"] = 1080);
        Event(4, EventCategory.Adjustment, EventOccurrence.FeedAdjusted, x => x["feedOverridePercent"] = 90);
        Event(5, EventCategory.Measurement, EventOccurrence.ActualSpindleSpeedChanged, x => x["actualSpindleRpm"] = 1078);
        Event(6, EventCategory.Measurement, EventOccurrence.ActualFeedRateChanged, x => x["actualFeedMmPerMin"] = 448);
        Event(7, EventCategory.Measurement, EventOccurrence.SPowerChanged, x => x["sPowerPercent"] = 58);
        Event(8, EventCategory.Measurement, EventOccurrence.WPowerChanged, x => x["wPowerPercent"] = 32);
        Event(9, EventCategory.Quality, EventOccurrence.QualityClassificationChanged, x =>
        {
            x["classification"] = QualityClassification.Acceptable;
            x["classificationSource"] = QualityAssessmentSource.LiveOperator;
            x["classifiedAtUtc"] = DateTimeOffset.UtcNow;
            x["classifiedBy"] = "simulated-operator";
        });
        Event(10, EventCategory.Execution, EventOccurrence.ExecutionCompleted);
        // Retries reuse the exact serialized request and identity; no new event is generated.
        foreach (var(path, payload)in messages)
        {
            if (payload is Dictionary<string, object?> fields)
            {
                if (fields["occurrence"] is EventOccurrence.ExecutionCompleted)
                {
                    Console.WriteLine($"Waiting {holdSeconds} seconds before sending ExecutionCompleted. A configured service may be recording real media.");
                    await Task.Delay(TimeSpan.FromSeconds(holdSeconds));
                }

                fields["occurredAtUtc"] = DateTimeOffset.UtcNow;
                if (fields.ContainsKey("classifiedAtUtc"))
                    fields["classifiedAtUtc"] = DateTimeOffset.UtcNow;
            }

            // Serialize before retrying: do not change timestamps, IDs or content inside the retry loop.
            var json = JsonSerializer.Serialize(payload, payload.GetType(), jsonOptions);
            var accepted = false;
            // Only network errors, 429 and 5xx are retried automatically. Other 4xx responses require correcting the request or configuration.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    using var response = await client.PostAsync("/api/v6/" + path, new StringContent(json, Encoding.UTF8, "application/json"));
                    if (response.IsSuccessStatusCode)
                    {
                        Console.WriteLine($"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                        accepted = true;
                        break;
                    }

                    if (response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500)
                    {
                        Console.Error.WriteLine($"Request rejected: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                        return 1;
                    }
                }
                catch (Exception exception)when (exception is HttpRequestException or TaskCanceledException)
                {
                    Console.Error.WriteLine("Connection unavailable; retrying the same message.");
                }

                await Task.Delay(TimeSpan.FromSeconds(Math.Min(8, 1 << attempt)));
            }

            if (!accepted)
            {
                Console.Error.WriteLine("Delivery was not acknowledged. This simulator has no disk queue; a real Driver must persist unsent messages.");
                return 1;
            }
        }

        Console.WriteLine("Simulation complete. No CNC commands were sent. If recording is enabled for this machine, inspect /recording for the capture result.");
        return 0;
    }
}
