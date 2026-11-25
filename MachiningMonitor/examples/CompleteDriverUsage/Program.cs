// Module: Program.cs
// Complete example: configuration, recording lifecycle, machining events, and unsolicited service callbacks.
using MachiningMonitor.Contracts;
using MachiningMonitor.Driver.Client;
using System.Text.Json;

// Integration settings: edit these defaults or override host, machine, and queue through command-line arguments.
var parameters = args.Where(value => value != "--recover-only").ToArray();
var serverHost = parameters.ElementAtOrDefault(0) ?? "localhost";
var machineIdText = parameters.ElementAtOrDefault(1) ?? "COLOCAR-GUID-DA-MAQUINA";
var queueDirectory = parameters.ElementAtOrDefault(2) ?? @"C:\MachiningMonitor\DriverQueue";
const int serverPort = 7443;
const string apiKey = "COLOCAR-CHAVE-DO-DRIVER";

// Return this machine's Driver key configured directly alongside the other integration settings.
string ReadDriverKey() => apiKey;

if (!Guid.TryParse(machineIdText, out var machineId) || machineId == Guid.Empty)
{
    Console.WriteLine("Set machineIdText in Program.cs or run: CompleteDriverUsage SERVER MACHINE_GUID QUEUE_DIRECTORY [--recover-only]");
    return 1;
}
var configuredKey = ReadDriverKey();
if (configuredKey.Length is < 32 or > 1024 || configuredKey.Any(char.IsWhiteSpace))
{
    Console.Error.WriteLine("Set apiKey in Program.cs to this machine's Driver key (32-1024 characters, without whitespace).");
    return 1;
}

using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopping.Cancel(); };
var token = stopping.Token;
var executionId = Guid.NewGuid().ToString("N");
var finished = new TaskCompletionSource<OperationNotification>(TaskCreationOptions.RunContinuationsAsynchronously);

try
{
    await using var client = new PersistentDriverClient(new DriverClientOptions
    {
        Host = serverHost, // DNS name from the server certificate; no tls:// prefix.
        Port = serverPort,
        MachineId = machineId,
        QueueDirectory = queueDirectory, // Local durable client storage; this is not the service's recording directory.
        ApiKeyProvider = _ => ValueTask.FromResult(ReadDriverKey()),
        NotificationHandler = (notification, _) =>
        {
            // In production, perform idempotent business processing before returning successfully.
            Console.WriteLine($"SERVICE #{notification.Id} / {notification.ExecutionId}: {notification.State} — {notification.Detail}");
            if (notification.ExecutionId == executionId && notification.State is
                "completed" or "aborted" or "failed" or "interrupted" or "disabled" or "missed" or "conflict" or "ended_without_start")
                finished.TrySetResult(notification);
            return ValueTask.CompletedTask;
        },
        DataHandler = (message, _) =>
        {
            // The service can send this data without any Driver request. Do not infer CNC commands from arbitrary JSON.
            Console.WriteLine($"SERVICE DATA {message.RequestId}: {message.Payload.GetRawText()}");
            return ValueTask.CompletedTask;
        }
    });
    client.StatusChanged += state => Console.WriteLine($"CONNECTION: {state.State}; error: {state.Error?.GetType().Name}");
    client.Start(); // Starts TLS, authentication, background reception, and automatic recovery.

    if (args.Contains("--recover-only"))
    {
        // Recover pending events and confirmations without inventing another start, end, or execution identity.
        Console.WriteLine("Recovering existing queue. Press Ctrl+C to stop.");
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return 0;
    }

    // Keep one DriverSessionId for the Driver session; use a different ExecutionId for each program execution.
    var driverSessionId = Guid.NewGuid();
    var context = new MachiningContext
    {
        MachineId = machineId,
        DriverSessionId = driverSessionId,
        ContextId = Guid.NewGuid(),
        Sequence = client.AllocateSequence(driverSessionId),
        OccurredAtUtc = DateTimeOffset.UtcNow,
        ExecutionId = executionId,
        ProgramName = "PROGRAMA01.NC",
        Simulation = 1,
        MachineName = "Machine 01"
        // The service generates machining context fields only when Simulation is 1.
    };
    var start = await client.StartRecordingAsync(context, token);
    Console.WriteLine($"START ACCEPTED: {start.StartMessageId}. Wait for 'recording' to confirm physical capture.");

    Console.WriteLine("Prima Enter para enviar um evento.");
    await Console.In.ReadLineAsync(token);
    var feed = new MachiningEvent
    {
        SchemaVersion = 7,
        EventId = Guid.NewGuid(), MachineId = machineId, DriverSessionId = driverSessionId,
        Sequence = client.AllocateSequence(driverSessionId), OccurredAtUtc = DateTimeOffset.UtcNow,
        ExecutionId = executionId, ContextId = context.ContextId,
        Occurrence = EventOccurrence.FeedAdjusted,
        ProgramName = context.ProgramName, Simulation = 1,
        Notes = "Feed override adjusted"
    };
    var feedReceipt = await client.SendEventAsync(feed, token);
    Console.WriteLine($"FEED EVENT ACCEPTED: {feedReceipt.MessageId}; {feedReceipt.Status}");

    Console.WriteLine("Prima Enter para enviar um evento.");
    await Console.In.ReadLineAsync(token);
    var spindle = new MachiningEvent
    {
        SchemaVersion = 7,
        EventId = Guid.NewGuid(), MachineId = machineId, DriverSessionId = driverSessionId,
        Sequence = client.AllocateSequence(driverSessionId), OccurredAtUtc = DateTimeOffset.UtcNow,
        ExecutionId = executionId, ContextId = context.ContextId,
        Occurrence = EventOccurrence.ActualSpindleSpeedChanged,
        ProgramName = context.ProgramName, Simulation = 1,
        Notes = "Actual spindle speed measured"
    };
    var spindleReceipt = await client.SendEventAsync(spindle, token);
    Console.WriteLine($"SPINDLE EVENT ACCEPTED: {spindleReceipt.MessageId}; {spindleReceipt.Status}");

    Console.WriteLine("Press Enter to send event: ExecutionCompleted (normal program end).");
    await Console.In.ReadLineAsync(token);
    var end = await client.StopRecordingAsync(executionId, DateTimeOffset.UtcNow, token);
    // For an actual abort, call AbortRecordingAsync instead; never send both as two alternative ends.
    Console.WriteLine($"END ACCEPTED: {end.MessageId}. Waiting for the actual recording result.");
    try
    {
        var result = await finished.Task.WaitAsync(TimeSpan.FromSeconds(60), token);
        Console.WriteLine($"RECORDING RESULT: {result.State}. {result.Detail}");
    }
    catch (TimeoutException)
    {
        // An application wait expiring does not cancel a recording or remove queued data.
        Console.WriteLine("No final confirmation yet. The client continues receiving and reconnecting.");
    }
    Console.WriteLine("Connection stays open for service messages. Press Ctrl+C to stop.");
    await Task.Delay(Timeout.InfiniteTimeSpan, token);
    return 0;
}
catch (OperationCanceledException)
{
    Console.WriteLine("Application stopped. Committed pending messages remain in the queue; no end event was fabricated.");
    return 0;
}
catch (DriverDeliveryBlockedException error)
{
    Console.Error.WriteLine($"BLOCKED: message={error.MessageId}; code={error.Code}; {error.Rejection?.Title}");
    if (error.Rejection?.Errors is { } fields)
        foreach (var field in fields) Console.Error.WriteLine($"{field.Key}: {string.Join("; ", field.Value)}");
    // Correct the cause, reopen the same queue, then explicitly call RetryBlockedMessage(error.MessageId).
    return 2;
}
catch (DriverClientException error)
{
    Console.Error.WriteLine($"{error.GetType().Name}; retryable={error.IsRetryable}: {error.Message}");
    return 1;
}
