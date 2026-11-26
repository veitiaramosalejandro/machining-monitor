// CompleteDriverUsage is a teaching application. Copy the integration sections below
// into the real Driver, and replace console pauses/sample values with actual CNC callbacks.
// The real Driver references MachiningMonitor.Driver.Client; Contracts and Core are
// brought in transitively. See README.md for the exact three-project directory layout.
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Driver.Client;

namespace CompleteDriverUsage;

/// <summary>
/// Demonstrates service connection, timed Driver events and retry-safe lifecycle shutdown using editable
/// JSON sample data.
/// </summary>
public static class Program
{

    /// <summary>
    /// Loads the example configuration, installs console shutdown handling and reports structured
    /// startup or delivery failures.
    /// </summary>
    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--help")) { ExampleConsole.PrintHelp(); return 0; }
        using var stopping = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stopping.Cancel(); };
        Console.CancelKeyPress += cancel;
        using var windowClose = new ConsoleWindowCloseHandler(stopping);
        var exitCode = 0;
        try
        {
            // Console setup is deliberately separate from the code to copy into a Driver.
            // Configured launches read the three editable JSON files and run immediately.
            var settings = ExampleConsole.ReadSettings(args);
            await RunAsync(settings, stopping.Token);
        }
        catch (OperationCanceledException)
        {
            ExampleConsole.Log("Local stop requested. Execution shutdown was handled before closing the connection.");
        }
        catch (DriverDeliveryBlockedException error)
        {
            // A rejected payload is retained, not silently discarded. Correct its cause,
            // reopen the SAME queue and call RetryBlockedMessage(error.MessageId).
            ExampleConsole.Log($"SERVICE REJECTED A MESSAGE: {error.Code}; {error.Rejection?.Title}");
            if (error.Rejection?.Errors is {} fields)
                foreach (var field in fields) ExampleConsole.Log(field.Key+": "+string.Join("; ",field.Value));
            exitCode = 2;
        }
        catch (DriverServiceException error) when (error.Code == 401)
        {
            ExampleConsole.Log("AUTHENTICATION REJECTED (401): check the MachineId and Driver key for the SAME machine in the service configuration. Use the Driver key, not the quality-device key or administration login. Update rotated keys and check the service address.");
            ExampleConsole.Log("Edit the visible Driver key and MachineId in settings.json, then run again.");
            exitCode = 1;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or DriverClientException or TimeoutException)
        {
            ExampleConsole.Log("ERROR: "+error.Message);
            exitCode = 1;
        }
        finally
        {
            // RunAsync has already queued/confirmed the lifecycle end and disposed
            // transport. Only now release the native console-window close callback.
            windowClose.Complete();
            Console.CancelKeyPress -= cancel;
            // Keep an interactive error visible instead of opening and immediately closing.
            if (exitCode != 0 && !windowClose.IsWindowClosing && !Console.IsInputRedirected && !args.Contains("--demo"))
            { Console.WriteLine("Press Enter to close after reading the error."); Console.ReadLine(); }
        }
        return exitCode;
    }

    /// <summary>
    /// Connects the Driver client, plays the validated scenario and ensures an active execution receives
    /// one final lifecycle batch before disconnecting.
    /// </summary>
    /// <remarks>
    /// Replace scenario data with existing CNC variables/callbacks in the real Driver. Retain the
    /// message identity, shared sequence allocation and independent shutdown deadline shown here.
    /// </remarks>
    private static async Task RunAsync(ExampleSettings settings, CancellationToken token)
    {
        // 1. PREPARE AND VALIDATE THE RUN -----------------------------------------
        // MachineId is permanent and configured in settings.json. DriverSessionId
        // identifies THIS Driver session; ExecutionId identifies THIS CNC run; ContextId
        // identifies its initial snapshot. Generate each once, then retain it on retries.
        var session = Guid.NewGuid();
        var execution = Guid.NewGuid().ToString("N");
        var scenario = settings.RecoverOnly ? null : ExampleScenario.Load(settings);
        // Validate files before opening a recording. No partial run is sent for a bad file.
        using var work = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var keyboard = new CancellationTokenSource();
        token = work.Token;
        var client = new PersistentDriverClient(new DriverClientOptions
        {
            Host = settings.Address.Host, Port = settings.Address.Port, MachineId = settings.MachineId,
            QueueDirectory = settings.QueueDirectory,
            // Credentials are local configuration, never part of contexts/events/outbox.
            ApiKeyProvider = _ => ValueTask.FromResult(settings.DriverKey),
            TrustedCaCertificatePath = settings.CaPath,
            RevocationMode = settings.CaPath is null
                ? System.Security.Cryptography.X509Certificates.X509RevocationMode.Online
                : System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
            ReceiveCurrentContext = true,
            NotificationHandler = (notification, _) =>
            {
                // Ingestion receipts differ from physical recording outcomes. Handle
                // notifications idempotently by (MachineId, ExecutionId, Id); the callback
                // can replay after a crash before its acknowledgment was persisted.
                ExampleConsole.Log("RECORDING: " + notification.State + ". " + notification.Detail);
                return ValueTask.CompletedTask;
            },
            DataHandler = (message, _) =>
            {
                // Runs on an SDK worker thread; marshal to a GUI thread in a real Driver.
                if (message.Payload.TryGetProperty("context", out var payload))
                {
                    var context = AnalysisContextJson.Read(payload);
                    if (context.ExecutionId == execution && context.DriverSessionId == session)
                        ExampleConsole.Log($"CONTEXT: MachineState = {(int?)context.MachineState} ({context.MachineState}); MachineActivity = {(int?)context.MachineActivity} ({context.MachineActivity})");
                }
                return ValueTask.CompletedTask;
            }
        });
        var quitMonitor = ExampleConsole.WatchQuitAsync(work, keyboard.Token);
        client.StatusChanged += status => ExampleConsole.Log("CONNECTION: " + status.State + (status.Error is null ? "" : "; " + status.Error.Message));
        try
        {
            // 2. INITIAL CONNECTION -----------------------------------------------
            // Connect immediately, even before the first execution event. The SDK
            // authenticates over TLS and reconnects automatically after transient faults.
            client.Start();
            await ExampleConsole.WaitForConnectionAsync(client, token);
            if (settings.RecoverOnly)
            {
                ExampleConsole.Log("Recovering the existing queue. q / Ctrl+C disconnects without creating a new execution.");
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return;
            }
            var context = scenario!.Context;
            var events = scenario.Events;
            for (var index = 0; index < events.Count;)
            {
                token.ThrowIfCancellationRequested();
                var entry = events[index];
                await Task.Delay(TimeSpan.FromSeconds(entry.DelaySeconds), token);
                if (index == 0)
                {
                    // 3. START + TWO ATOMIC STATUS EVENTS --------------------------
                    // The first three JSON entries explicitly declare start/Running/
                    // Machining. ONE SDK call persists all three, in order. Do not send
                    // the two companion entries again. Value comes from context.json.
                    // In a REAL Driver, construct this MachiningContext from the CNC's
                    // existing variables instead of loading a JSON file. The assignments
                    // below are transport identity/status rules and must remain in that
                    // integration. All machining/tool/workpiece fields are actual CNC data.
                    context.MachineId = settings.MachineId; context.MachineName = settings.MachineName;
                    context.DriverSessionId = session; context.ExecutionId = execution;
                    context.ContextId = Guid.NewGuid(); // Generate once per initial snapshot.
                    context.Sequence = 0; // SDK assigns the actual start sequence atomically.
                    context.MachineState = MachineState.Running; context.MachineActivity = MachineActivity.Machining;
                    context.OccurredAtUtc = DateTimeOffset.UtcNow; // Actual start, not file edit/load time.
                    var start = client.StartRecording(context);
                    await client.WaitForLifecycleDeliveryAsync(start.StartMessageId, token);
                    LogBoundary(entry.Occurrence, MachineState.Running, MachineActivity.Machining);
                    index += 3;
                }
                else if (index == events.Count - 3)
                {
                    // 4. END + TWO ATOMIC STATUS EVENTS ----------------------------
                    // The last three entries declare completion OR abortion plus Idle/
                    // Idle. Value is null: do not replace the machining context here.
                    var end = entry.Occurrence == EventOccurrence.ExecutionAborted
                        ? client.AbortRecording(execution, DateTimeOffset.UtcNow)
                        : client.StopRecording(execution, DateTimeOffset.UtcNow);
                    await client.WaitForLifecycleDeliveryAsync(end, token);
                    LogBoundary(entry.Occurrence, MachineState.Idle, MachineActivity.Idle);
                    index += 3;
                }
                else
                {
                    // 5. ORDINARY EVENTS ------------------------------------------
                    // Copy this factory to a real Driver and replace the JSON entry by
                    // a CNC callback. Construct ONCE per occurrence. Keep the SAME ID,
                    // timestamp and payload if delivery is uncertain; retries are not
                    // new physical occurrences. The SDK durably queues before sending.
                    var message = new MachiningEvent
                    {
                        SchemaVersion = 7, // Event schema v7; the context schema remains v6.
                        EventId = Guid.NewGuid(), // Deduplication identity, preserved on retry.
                        MachineId = settings.MachineId, DriverSessionId = session,
                        ExecutionId = execution, ContextId = context.ContextId,
                        // All producers share the SDK allocator with lifecycle events.
                        // Independent counters can collide. Gaps after failed creation are
                        // acceptable; assigning the same sequence to different events is not.
                        Sequence = client.AllocateSequence(session),
                        OccurredAtUtc = DateTimeOffset.UtcNow, // Actual observation instant, UTC.
                        ProgramName = context.ProgramName, Simulation = 0,
                        Occurrence = entry.Occurrence,
                        // Typed number/enum/partial object from JSON. Only changed fields
                        // belong in ContextChanged/ToolChange/ToolMeasurement objects.
                        Value = entry.Value is { ValueKind: not JsonValueKind.Null } value ? value.Clone() : null,
                        Notes = entry.Notes
                    };
                    await client.SendEventAsync(message, token);
                    ExampleConsole.Log("ACCEPTED: " + message.Occurrence + "; Value = " + (message.Value?.GetRawText() ?? "null"));
                    index++;
                }
            }
            // The end/status receipts are already confirmed before waiting for a key;
            // leaving this window open never leaves the recording running.
            keyboard.Cancel(); await quitMonitor;
            if (settings.WaitForKeyAtEnd) await ExampleConsole.WaitForExitAsync(token);
        }
        finally
        {
            keyboard.Cancel(); await quitMonitor;
            // 6. EARLY SHUTDOWN (q / Ctrl+C / WINDOW CLOSE) -------------------------
            // A work-token cancellation must NOT cancel the final send. Consult durable
            // operation state: start/end might have been queued before cancellation of
            // the receipt wait. Reuse an existing abort/end; never duplicate/change it.
            try
            {
                var operation = client.GetRecordingOperation(execution);
                if (operation is not null)
                {
                    using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var end = operation.EndMessageId ?? client.StopRecording(execution, DateTimeOffset.UtcNow);
                    await client.WaitForLifecycleDeliveryAsync(end, shutdown.Token);
                    ExampleConsole.Log("Shutdown: service accepted execution end, MachineState = 1 (Idle) and MachineActivity = 1 (Idle).");
                }
            }
            catch (Exception error) when (error is DriverClientException or OperationCanceledException)
            {
                ExampleConsole.Log("Shutdown not confirmed; pending events retained for retry: " + error.Message);
            }
            finally
            {
                await client.DisposeAsync();
                ExampleConsole.Log("Connection closed. Durable queue retained for the next start.");
            }
        }
    }

    /// <summary>
    /// Logs one accepted lifecycle boundary and its two automatically generated machine state/activity
    /// companions.
    /// </summary>
    private static void LogBoundary(EventOccurrence occurrence, MachineState state, MachineActivity activity)
    {
        ExampleConsole.Log("ACCEPTED: " + occurrence);
        ExampleConsole.Log($"ACCEPTED: MachineStateChanged; Value = {(int)state} ({state})");
        ExampleConsole.Log($"ACCEPTED: MachineActivityChanged; Value = {(int)activity} ({activity})");
    }
}
