# Complete Driver usage example

This console project demonstrates the v75 client API. It is an integration example, not CNC acquisition software. Replace its sample program, feed adjustment, and spindle measurement with actual Driver data.

It configures TLS and durable storage, starts a recording, sends a `FeedAdjusted` event and an `ActualSpindleSpeedChanged` event, reports normal program completion, and receives both recording confirmations and unsolicited generic service messages through callbacks. No socket handling is required in the application code.

Reference: `Program.cs`. The project compiles against the same `MachiningMonitor.Driver.Client` library used by DriverSimulator. Comments are in English.

## Run

The configuration block at the start of `Program.cs` contains `serverHost`,
`machineIdText`, `queueDirectory`, `serverPort`, and `apiKey`. Edit the defaults there to
run directly from Visual Studio, or override host/machine/queue with arguments.
`ReadDriverKey()` returns the `apiKey` constant configured directly in this block;
`ApiKeyProvider` passes it to the library for each connection.

The queue directory is local client storage for durable outgoing events and
unprocessed confirmations. It is independent of recording folders and service
ProgramData. The client creates its files automatically; reuse the same path
after a restart and use a distinct directory for each independent machine client.

Set `apiKey` in `Program.cs` to the machine's Driver key, then run from the solution directory. No environment variable is required:

```powershell
dotnet run --project examples/CompleteDriverUsage -- SERVER_DNS_NAME MACHINE_GUID C:\DriverData\MachiningQueue
```

The server name must match its trusted TLS certificate. The example uses TCP/TLS port 7443. Use a private writable local queue directory, and reuse it after restarting the application.

Before each pause, the example identifies the event that will be sent by the next Enter press. The connection remains open afterward so spontaneous service data can be received. Ctrl+C stops the application without fabricating an end event or deleting pending messages.

Recover an existing queue without creating another program execution:

```powershell
dotnet run --project examples/CompleteDriverUsage -- SERVER_DNS_NAME MACHINE_GUID C:\DriverData\MachiningQueue --recover-only
```

`StartRecordingAsync`, `SendEventAsync`, and `StopRecordingAsync` await service acceptance. The service ingestion receipt includes the message ID and status. Recording startup/finalization arrives separately as notifications. If no acceptance arrives, Ctrl+C cancels the wait while committed messages remain recoverable.

The example callbacks write to the console. A real Driver should perform its required business processing idempotently before the notification callback returns, using `(MachineId, ExecutionId, Id)` as the stable identity. The client acknowledges a durable notification after callback success.

For error recovery, durable guarantees, and application threading guidance, see `docs/DRIVER_CLIENT_INTEGRATION.md`.
