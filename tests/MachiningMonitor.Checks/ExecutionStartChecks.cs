// Module: ExecutionStartChecks.cs
// Checks for execution-start information and events.
using MachiningMonitor.Contracts;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Persistence;
using MachiningMonitor.Service.Recording;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace MachiningMonitor.Checks;

/// <summary>
/// Checks initial-context and execution-start rules, including retry identity and atomic machine-status
/// companions.
/// </summary>
internal static class ExecutionStartChecks
{

    /// <summary>Verifies recording-start annotations are added once and preserve unrelated timeline content.</summary>
    public static void Run(string root)
    {
        var count = 0;
        // Summary: Stops this isolated test scenario when its expected behavior is not observed.
        void Check(bool ok, string description)
        {
            if (!ok)
                throw new InvalidOperationException("START EVENT CHECK: " + description);
            count++;
        }

        var directory = Path.Combine(root, "execution-start");
        Directory.CreateDirectory(directory);
        var journal = new RecordingJournal(Options.Create(new IngestionOptions { DataDirectory = directory }));
        var capture = DateTimeOffset.UtcNow;
        var session = Guid.NewGuid();
        var startId = Guid.NewGuid();
        var recording = new ExecutionRecording
        {
            MachineId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            ExecutionId = "execution-test",
            DriverSessionId = session,
            StartEventId = startId,
            DriverStartedAtUtc = capture.AddSeconds(-2),
            CaptureStartedAtUtc = capture,
            DurationSeconds = 10,
            State = "completed",
            Folder = directory
        };
        // Summary: Adds a timestamped test execution event to the isolated journal for annotation checks.
        void Add(Guid id, long sequence, EventOccurrence occurrence, DateTimeOffset at)
        {
            journal.SaveMessage(MessageEnvelope.Create(new MachiningEvent { EventId = id, MachineId = recording.MachineId, ExecutionId = recording.ExecutionId, DriverSessionId = session, Sequence = sequence, OccurredAtUtc = at, Occurrence = occurrence }, "test-driver"), recording.ExecutionId);
        }

        Add(startId, 1, EventOccurrence.ExecutionStarted, capture.AddSeconds(-2));
        Add(Guid.NewGuid(), 2, EventOccurrence.ExecutionStarted, capture.AddSeconds(1));
        Add(Guid.NewGuid(), 3, EventOccurrence.ExecutionCompleted, capture.AddSeconds(9));
        RecordingArtifacts.Write(recording, new(), journal);
        using var events = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "events.json")));
        var annotations = events.RootElement.GetProperty("annotations").EnumerateArray().ToArray();
        var start = annotations.Single(e => e.GetProperty("observations").GetString() == "ExecutionStarted");
        Check(start.GetProperty("timestamp_seconds").GetDouble() == 0, "start predating capture is displayed at playback zero");
        Check(start.GetProperty("id").GetString() == startId.ToString(), "start keeps original Driver event identity");
        Check(annotations.Count(e => e.GetProperty("observations").GetString() == "ExecutionStarted") == 1, "duplicate execution-start requests never add another start marker");
        Check(annotations.Any(e => e.GetProperty("observations").GetString() == "ExecutionCompleted" && e.GetProperty("timestamp_seconds").GetDouble() == 9), "existing completion marker is preserved");
        using var raw = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "driver_messages.json")));
        Check(raw.RootElement.GetProperty("messages").GetArrayLength() == 3, "raw Driver messages remain complete");
        Check(journal.Messages(recording.MachineId, recording.ExecutionId).Single(m => m.MessageId == startId).OccurredAtUtc == capture.AddSeconds(-2), "original Driver timestamp is never changed");
        RecordingArtifacts.Write(recording, new(), journal);
        using var repeated = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "events.json")));
        Check(repeated.RootElement.GetProperty("annotations").GetArrayLength() == annotations.Length, "re-export does not duplicate start marker");
        Console.WriteLine($"PASS: {count} execution-start annotation checks.");
    }
}
