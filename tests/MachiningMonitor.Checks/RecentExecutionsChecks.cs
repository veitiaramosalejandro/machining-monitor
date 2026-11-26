// Module: RecentExecutionsChecks.cs
// Checks for querying and presenting recent executions.
using MachiningMonitor.Service;
using MachiningMonitor.Service.Recording;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Checks;

/// <summary>
/// Verifies machine-scoped recent-execution visibility and explicit history-clear behavior.
/// </summary>
internal static class RecentExecutionsChecks
{

    /// <summary>Checks that clearing the recent list preserves recordings and does not hide active executions.</summary>
    public static void Run(string root)
    {
        var count = 0;
        // Summary: Stops this isolated test scenario when its expected behavior is not observed.
        void Check(bool condition, string description)
        {
            if (!condition)
                throw new InvalidOperationException("RECENT CHECK: " + description);
            count++;
        }

        var directory = Path.Combine(root, "recent-list");
        Directory.CreateDirectory(directory);
        var options = Options.Create(new IngestionOptions { DataDirectory = directory });
        var journal = new RecordingJournal(options)
        {
            Cursor = 123
        };
        var recording = Path.Combine(directory, "20261103_154140");
        Directory.CreateDirectory(recording);
        var media = Path.Combine(recording, "audio_000000.wav");
        File.WriteAllText(media, "media-fixture");
        foreach (var state in new[]
        {
            "completed",
            "aborted",
            "failed",
            "disabled",
            "interrupted",
            "missed",
            "conflict",
            "ended_without_start",
            "starting",
            "recording",
            "stopping",
            "future-state"
        }

        )
            journal.Save(new() { MachineId = Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), ExecutionId = state, State = state, Folder = recording });
        journal.Save(new() { MachineId = Guid.Parse("3872c5e6-8f46-4cba-bee1-e5ca8b4cef23"), ExecutionId = "completed", State = "completed" });
        var before = journal.All().Count;
        Check(journal.ClearRecent(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")) == 8, "clear marks only known terminal executions");
        Check(journal.Recent([Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")]).Select(e => e.State).Order().SequenceEqual(new[] { "starting", "recording", "stopping", "future-state" }.Order()), "all active and unknown states remain visible");
        Check(journal.All().Count == before && journal.Find(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), "completed")?.Folder == recording, "history and execution identity remain intact");
        Check(journal.Cursor == 123, "clearing list never resets inbox cursor");
        Check(File.ReadAllText(media) == "media-fixture", "recording files are untouched");
        Check(journal.Recent([Guid.Parse("3872c5e6-8f46-4cba-bee1-e5ca8b4cef23")]).Count == 1, "another machine list is unchanged even with identical execution id");
        Check(journal.ClearRecent(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")) == 0, "repeated clear is idempotent");
        journal = new RecordingJournal(options);
        Check(journal.Recent([Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")]).All(e => e.ExecutionId != "completed"), "hidden entries remain hidden after reopening journal");
        journal.Save(new() { MachineId = Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), ExecutionId = "new-execution", State = "completed" });
        Check(journal.Recent([Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")]).Any(e => e.ExecutionId == "new-execution"), "newly completed execution appears after prior clear");
        var wasActive = journal.Find(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), "recording")!;
        wasActive.State = "completed";
        journal.Save(wasActive);
        Check(journal.Recent([Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")]).Any(e => e.ExecutionId == "recording"), "execution active during clear remains visible when it completes");
        Check(journal.ClearRecent(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")) == 2, "next clear removes newly finished entries only");
        var hidden = journal.Find(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), "completed")!;
        hidden.State = "recording";
        journal.Save(hidden);
        Check(journal.Recent([Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")]).Any(e => e.ExecutionId == "completed"), "active state is always visible despite prior hidden marker");
        Check(journal.ClearRecent(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c")) == 0, "active state is not cleared");
        Check(journal.Recent([]).Count == 0, "empty scope cannot see hidden or active entries");
        var history = new ExecutionRecording
        {
            MachineId = Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"),
            ExecutionId = "notification-history",
            State = "recording",
            Detail = "First"
        };
        journal.Save(history);
        journal.Save(history);
        history.Detail = "Camera unavailable";
        journal.Save(history);
        history.Detail = "Audio unavailable";
        journal.Save(history);
        history.State = "interrupted";
        history.Detail = "Final interruption";
        journal.Save(history);
        var notifications = journal.Notifications(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), history.ExecutionId, 0, 100);
        Check(notifications.Count == 4 && notifications.Select(n => n.Detail).SequenceEqual(new[] { "First", "Camera unavailable", "Audio unavailable", "Final interruption" }), "same-state messages are durable ordered notifications without duplicates");
        Check(journal.Notifications(Guid.Parse("3872c5e6-8f46-4cba-bee1-e5ca8b4cef23"), history.ExecutionId, 0, 100).Count == 0, "notifications are isolated by machine");
        Check(journal.Notifications(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), history.ExecutionId, notifications[1].Id, 1).Single().Detail == "Audio unavailable", "notification cursor resumes after last received message");
        journal.ClearRecent(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"));
        journal = new RecordingJournal(options);
        Check(journal.Notifications(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), history.ExecutionId, 0, 100).Count == 4, "notifications survive restart and clearing recent list");
        Check(journal.Find(Guid.Parse("8dfda8d3-505c-9822-a736-c1fffd50ad9c"), history.ExecutionId)!.Detail == "Final interruption", "configuration page retains final information only");
        Console.WriteLine($"PASS: {count} recent-execution checks (persistent list clearing, file preservation and active recordings).");
    }
}
