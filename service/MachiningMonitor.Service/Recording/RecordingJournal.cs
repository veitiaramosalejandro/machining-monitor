using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service.Recording;

/// <summary>
/// Persists the execution and capture lifecycle, process identity, media folder and last known duration
/// independently of SQL delivery.
/// </summary>
/// <remarks>
/// Driver start/end times describe the CNC execution. Capture start/end and DurationSeconds describe
/// produced media; these values can differ and must not be inferred solely from an ingestion receipt.
/// </remarks>
public sealed class ExecutionRecording
{
    public string MachineName { get; set; } = "";
    public Guid MachineId { get; set; }
    public string ExecutionId { get; set; } = "";
    public Guid DriverSessionId { get; set; }
    public Guid StartEventId { get; set; }
    public DateTimeOffset DriverStartedAtUtc { get; set; }
    public DateTimeOffset? DriverEndedAtUtc { get; set; }
    public DateTimeOffset? CaptureStartedAtUtc { get; set; }
    public DateTimeOffset? CaptureEndedAtUtc { get; set; }
    public string State { get; set; } = "starting";
    public string? Detail { get; set; }
    public string? Folder { get; set; }
    public long ConfigurationRevision { get; set; }
    public int? ProcessId { get; set; }
    public DateTimeOffset? ProcessStartedAtUtc { get; set; }
    public string? ProcessExecutable { get; set; }
    public double DurationSeconds { get; set; }
}

// Separate from SQL delivery: the recording cursor advances only after local side effects are durable.

/// <summary>
/// Carries a durable per-execution recording outcome and cursor for delivery to a subscribed Driver.
/// </summary>
public sealed record RecordingNotification(long Id, DateTimeOffset AtUtc, string State, string? Detail);

/// <summary>
/// Stores recording state, context history, accepted events and notification cursors used for capture
/// recovery and playback export.
/// </summary>
public sealed class RecordingJournal
{
    private readonly string connectionString;

    /// <summary>Creates the local recording journal schema and indexes without requiring SQL Server.</summary>
    public RecordingJournal(IOptions<IngestionOptions> options)
    {
        var directory = Path.GetFullPath(options.Value.DataDirectory, AppContext.BaseDirectory);
        Directory.CreateDirectory(directory);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "recordings.db"),
            Pooling = false
        }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS RecordingNotifications(Id INTEGER PRIMARY KEY AUTOINCREMENT, Machine TEXT NOT NULL, Execution TEXT NOT NULL, AtUtc TEXT NOT NULL, State TEXT NOT NULL, Detail TEXT);
            CREATE INDEX IF NOT EXISTS IX_RecordingNotifications_Execution ON RecordingNotifications(Machine,Execution,Id);
            CREATE TABLE IF NOT EXISTS Cursor(Id INTEGER PRIMARY KEY CHECK(Id=1), Ordinal INTEGER NOT NULL);
            INSERT OR IGNORE INTO Cursor VALUES(1,0);
            CREATE TABLE IF NOT EXISTS Executions(Machine TEXT NOT NULL, Execution TEXT NOT NULL, Payload TEXT NOT NULL, PRIMARY KEY(Machine,Execution));
            CREATE TABLE IF NOT EXISTS HiddenRecentExecutions(Machine TEXT NOT NULL, Execution TEXT NOT NULL, PRIMARY KEY(Machine,Execution));
            CREATE TABLE IF NOT EXISTS Contexts(Id TEXT PRIMARY KEY, Machine TEXT NOT NULL, Session TEXT NOT NULL, Sequence INTEGER NOT NULL, At TEXT NOT NULL, Payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS RecordingMessages(Id TEXT PRIMARY KEY, Machine TEXT NOT NULL, Execution TEXT NOT NULL, Payload TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_RecordingMessages_Execution ON RecordingMessages(Machine,Execution);
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>Opens a fresh SQLite journal connection with the configured concurrency and timeout behavior.</summary>
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA synchronous=FULL;";
        command.ExecuteNonQuery();
        return connection;
    }

    /// <summary>Moves machine-scoped history to the replacement identity while retaining recording folders and raw event provenance.</summary>
    public void ChangeIdentity(Guid source, Guid destination, Action commit)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var table in new[] { "Executions", "HiddenRecentExecutions", "Contexts", "RecordingMessages", "RecordingNotifications" })
        {
            using var check = connection.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = $"SELECT COUNT(*) FROM {table} WHERE Machine=$destination";
            check.Parameters.AddWithValue("$destination", destination.ToString("D"));
            if ((long)check.ExecuteScalar()! > 0) throw new ArgumentException("O MachineId de destino ainda tem histórico associado a outra máquina.");
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = table == "Executions"
                ? "UPDATE Executions SET Machine=$destination, Payload=json_set(Payload, '$.MachineId', $destination) WHERE Machine=$source"
                : $"UPDATE {table} SET Machine=$destination WHERE Machine=$source";
            command.Parameters.AddWithValue("$source", source.ToString("D"));
            command.Parameters.AddWithValue("$destination", destination.ToString("D"));
            command.ExecuteNonQuery();
        }
        commit();
        transaction.Commit();
    }

    public long Cursor
    {
        get
        {
            using var c = Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Ordinal FROM Cursor WHERE Id=1";
            return (long)q.ExecuteScalar()!;
        }

        set
        {
            using var c = Open();
            using var q = c.CreateCommand();
            q.CommandText = "UPDATE Cursor SET Ordinal=$v WHERE Id=1";
            q.Parameters.AddWithValue("$v", value);
            q.ExecuteNonQuery();
        }
    }

    /// <summary>Persists a recording lifecycle snapshot and its corresponding notification in the local journal.</summary>
    public void Save(ExecutionRecording execution)
    {
        using var c = Open();
        using var transaction = c.BeginTransaction();
        using var previous = c.CreateCommand();
        previous.Transaction = transaction;
        previous.CommandText = "SELECT Payload FROM Executions WHERE Machine=$m AND Execution=$e";
        previous.Parameters.AddWithValue("$m", execution.MachineId.ToString("D"));
        previous.Parameters.AddWithValue("$e", execution.ExecutionId);
        var old = previous.ExecuteScalar()is string payload ? JsonSerializer.Deserialize<ExecutionRecording>(payload) : null;
        using var q = c.CreateCommand();
        q.Transaction = transaction;
        q.CommandText = "INSERT INTO Executions VALUES($m,$e,$p) ON CONFLICT(Machine,Execution) DO UPDATE SET Payload=$p";
        q.Parameters.AddWithValue("$m", execution.MachineId.ToString("D"));
        q.Parameters.AddWithValue("$e", execution.ExecutionId);
        q.Parameters.AddWithValue("$p", JsonSerializer.Serialize(execution));
        q.ExecuteNonQuery();
        if (old is null || old.State != execution.State || old.Detail != execution.Detail)
        {
            using var notification = c.CreateCommand();
            notification.Transaction = transaction;
            notification.CommandText = "INSERT INTO RecordingNotifications(Machine,Execution,AtUtc,State,Detail) VALUES($m,$e,$at,$state,$detail)";
            notification.Parameters.AddWithValue("$m", execution.MachineId.ToString("D"));
            notification.Parameters.AddWithValue("$e", execution.ExecutionId);
            notification.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            notification.Parameters.AddWithValue("$state", execution.State);
            notification.Parameters.AddWithValue("$detail", (object? )execution.Detail ?? DBNull.Value);
            notification.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Reads a bounded sequence of lifecycle notifications after the caller&apos;s last cursor for one execution.</summary>
    public List<RecordingNotification> Notifications(Guid machine, string execution, long after, int limit)
    {
        using var c = Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id,AtUtc,State,Detail FROM RecordingNotifications WHERE Machine=$m AND Execution=$e AND Id>$after ORDER BY Id LIMIT $limit";
        q.Parameters.AddWithValue("$m", machine.ToString("D"));
        q.Parameters.AddWithValue("$e", execution);
        q.Parameters.AddWithValue("$after", after);
        q.Parameters.AddWithValue("$limit", limit);
        using var reader = q.ExecuteReader();
        var result = new List<RecordingNotification>();
        while (reader.Read())
            result.Add(new(reader.GetInt64(0), DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        return result;
    }

    /// <summary>Looks up one execution using both the permanent machine GUID and Driver execution identifier.</summary>
    public ExecutionRecording? Find(Guid machine, string execution)
    {
        using var c = Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Payload FROM Executions WHERE Machine=$m AND Execution=$e";
        q.Parameters.AddWithValue("$m", machine.ToString("D"));
        q.Parameters.AddWithValue("$e", execution);
        return q.ExecuteScalar()is string payload ? JsonSerializer.Deserialize<ExecutionRecording>(payload) : null;
    }

    /// <summary>Returns journal execution snapshots, optionally restricted to the caller&apos;s authorized machine GUIDs.</summary>
    public List<ExecutionRecording> All(Guid[]? machines = null)
    {
        using var c = Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Payload FROM Executions ORDER BY rowid DESC";
        using var reader = q.ExecuteReader();
        var result = new List<ExecutionRecording>();
        while (reader.Read())
        {
            var e = JsonSerializer.Deserialize<ExecutionRecording>(reader.GetString(0))!;
            if (machines is null || machines.Contains(e.MachineId))
                result.Add(e);
        }

        return result;
    }

    /// <summary>Returns executions still visible in the recent list for the supplied authorized machines.</summary>
    public List<ExecutionRecording> Recent(Guid[] machines)
    {
        if (machines.Length == 0)
            return[];
        using var c = Open();
        using var q = c.CreateCommand();
        var names = machines.Select((machine, i) =>
        {
            var name = "$m" + i;
            q.Parameters.AddWithValue(name, machine.ToString("D"));
            return name;
        });
        q.CommandText = "SELECT Payload FROM Executions WHERE Machine IN (" + string.Join(",", names) + ") AND (json_extract(Payload,'$.State') IN ('starting','recording','stopping') OR NOT EXISTS(SELECT 1 FROM HiddenRecentExecutions h WHERE h.Machine=Executions.Machine AND h.Execution=Executions.Execution)) ORDER BY CASE WHEN json_extract(Payload,'$.State') IN ('starting','recording','stopping') THEN 0 ELSE 1 END, rowid DESC LIMIT 200";
        using var reader = q.ExecuteReader();
        var result = new List<ExecutionRecording>();
        while (reader.Read())
            result.Add(JsonSerializer.Deserialize<ExecutionRecording>(reader.GetString(0))!);
        return result;
    }

    /// <summary>Hides completed entries from the recent list while preserving active executions and all recorded files.</summary>
    public int ClearRecent(Guid machine)
    {
        using var c = Open();
        using var q = c.CreateCommand();
        // Mark only terminal rows present at this instant. Do not delete history, messages or cursor.
        q.CommandText = """
            INSERT OR IGNORE INTO HiddenRecentExecutions(Machine,Execution)
            SELECT Machine,Execution FROM Executions
            WHERE Machine=$machine AND json_extract(Payload,'$.State') IN
            ('completed','aborted','failed','disabled','interrupted','missed','conflict','ended_without_start')
            """;
        q.Parameters.AddWithValue("$machine", machine.ToString("D"));
        return q.ExecuteNonQuery();
    }

    /// <summary>Stores a context snapshot locally so recording artifacts can be generated even while SQL is offline.</summary>
    public void SaveContext(MachiningContext context)
    {
        using var c = Open();
        using var q = c.CreateCommand();
        q.CommandText = "INSERT OR IGNORE INTO Contexts VALUES($id,$m,$s,$seq,$at,$p)";
        q.Parameters.AddWithValue("$id", context.ContextId.ToString());
        q.Parameters.AddWithValue("$m", context.MachineId.ToString("D"));
        q.Parameters.AddWithValue("$s", context.DriverSessionId.ToString());
        q.Parameters.AddWithValue("$seq", context.Sequence);
        q.Parameters.AddWithValue("$at", context.OccurredAtUtc.ToString("O"));
        q.Parameters.AddWithValue("$p", JsonSerializer.Serialize(context, Persistence.MessageEnvelope.Json));
        q.ExecuteNonQuery();
    }

    /// <summary>Stores a durable event/context envelope linked to its recording execution for later artifact export.</summary>
    public void SaveMessage(Persistence.MessageEnvelope message, string execution)
    {
        using var c = Open();
        using var q = c.CreateCommand();
        q.CommandText = "INSERT OR IGNORE INTO RecordingMessages VALUES($id,$m,$e,$p)";
        q.Parameters.AddWithValue("$id", message.MessageId.ToString());
        q.Parameters.AddWithValue("$m", message.MachineId.ToString("D"));
        q.Parameters.AddWithValue("$e", execution);
        q.Parameters.AddWithValue("$p", JsonSerializer.Serialize(message));
        q.ExecuteNonQuery();
    }

    /// <summary>Reads an execution&apos;s stored messages in their deterministic timeline order.</summary>
    public List<Persistence.MessageEnvelope> Messages(Guid machine, string execution)
    {
        using var c = Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Payload FROM RecordingMessages WHERE Machine=$m AND Execution=$e";
        q.Parameters.AddWithValue("$m", machine.ToString("D"));
        q.Parameters.AddWithValue("$e", execution);
        using var reader = q.ExecuteReader();
        var result = new List<Persistence.MessageEnvelope>();
        while (reader.Read())
            result.Add(JsonSerializer.Deserialize<Persistence.MessageEnvelope>(reader.GetString(0))!);
        return result.OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Sequence).ToList();
    }

    /// <summary>Finds the explicit or most recent eligible context for the machine, Driver session and event instant.</summary>
    public MachiningContext? LatestContext(Guid machine, DateTimeOffset at, string? execution = null)
    {
        using var c = Open(); using var q = c.CreateCommand();
        q.CommandText = "SELECT Payload FROM Contexts WHERE Machine=$m AND At <= $at" + (execution is null ? "" : " AND json_extract(Payload, '$.executionId')=$e") + " ORDER BY At DESC, Sequence DESC LIMIT 1";
        q.Parameters.AddWithValue("$m", machine.ToString("D")); q.Parameters.AddWithValue("$at", at.ToString("O"));
        if (execution is not null) q.Parameters.AddWithValue("$e", execution);
        return q.ExecuteScalar() is string payload ? JsonSerializer.Deserialize<MachiningContext>(payload, Persistence.MessageEnvelope.Json) : null;
    }

    /// <summary>
    /// Reads the matching machine/session snapshot no later than the requested time, optionally
    /// requiring the original ContextId.
    /// </summary>
    public MachiningContext? Context(Guid machine, Guid session, DateTimeOffset at, Guid? id = null)
    {
        using var c = Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Payload FROM Contexts WHERE Machine=$m AND Session=$s AND At <= $at" + (id is null ? " ORDER BY At DESC, Sequence DESC LIMIT 1" : " AND Id=$id LIMIT 1");
        q.Parameters.AddWithValue("$m", machine.ToString("D"));
        q.Parameters.AddWithValue("$s", session.ToString());
        q.Parameters.AddWithValue("$at", at.ToString("O"));
        if (id is not null)
            q.Parameters.AddWithValue("$id", id.ToString());
        return q.ExecuteScalar()is string payload ? JsonSerializer.Deserialize<MachiningContext>(payload, Persistence.MessageEnvelope.Json) : null;
    }
}
