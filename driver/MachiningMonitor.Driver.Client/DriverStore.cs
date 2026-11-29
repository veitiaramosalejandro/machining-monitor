// Module: DriverStore.cs
// Commits immutable outgoing contracts, service receipts, notification cursors, and unread confirmations to SQLite.
using System.Text.Json;
using MachiningMonitor.Contracts;
using Microsoft.Data.Sqlite;

namespace MachiningMonitor.Driver.Client;

/// <summary>
/// Represents an immutable serialized outbox item together with its delivery attempts and retained
/// rejection.
/// </summary>
internal sealed record QueuedContract(Guid Id, string Kind, string Payload, DeliveryState State, int Attempts, int? ErrorCode, ServiceRejection? Rejection);

/// <summary>Owns a single-process queue lease. Every operation is serialized and every durable write uses synchronous FULL.</summary>
internal sealed class DriverStore : IDisposable
{
    private readonly object gate = new();
    private readonly DriverClientOptions options;
    private readonly string connectionString;
    private readonly FileStream lease;
    private bool disposed;

    /// <summary>Initializes an isolated machine store; no API key or TLS private key is persisted.</summary>
    public DriverStore(DriverClientOptions options)
    {
        this.options = options;
        var directory = Path.GetFullPath(options.QueueDirectory);
        try { Directory.CreateDirectory(directory); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new DriverStorageException(error); }
        try { lease = new FileStream(Path.Combine(directory, "driver.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new DriverQueueIdentityException(); }
        catch (UnauthorizedAccessException error) { throw new DriverStorageException(error); }
        connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "driver.db"), Pooling = false }.ToString();
        try
        {
            Access(connection =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE IF NOT EXISTS Meta(Name TEXT PRIMARY KEY, Value TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS Outbox(
                      Ordinal INTEGER PRIMARY KEY AUTOINCREMENT, MessageId TEXT NOT NULL UNIQUE,
                      Session TEXT NOT NULL, Sequence INTEGER NOT NULL, Kind TEXT NOT NULL,
                      Payload TEXT NOT NULL, State TEXT NOT NULL DEFAULT 'Pending', Attempts INTEGER NOT NULL DEFAULT 0,
                      ErrorCode INTEGER, Receipt TEXT, DeliveredAt TEXT, Rejection TEXT, UNIQUE(Session,Sequence));
                    CREATE INDEX IF NOT EXISTS IX_Outbox_State ON Outbox(State,Ordinal);
                    CREATE TABLE IF NOT EXISTS Subscriptions(Execution TEXT PRIMARY KEY, Cursor INTEGER NOT NULL DEFAULT 0);
                    CREATE TABLE IF NOT EXISTS Notifications(
                      Execution TEXT NOT NULL, Id INTEGER NOT NULL, Payload TEXT NOT NULL, PRIMARY KEY(Execution,Id));
                    CREATE TABLE IF NOT EXISTS RecordingOperations(
                      Execution TEXT PRIMARY KEY, ContextPayload TEXT NOT NULL, StartId TEXT NOT NULL, EndId TEXT, EndOccurrence TEXT);
                    CREATE TABLE IF NOT EXISTS CurrentContexts(Session TEXT NOT NULL, Execution TEXT NOT NULL, Payload TEXT NOT NULL, PRIMARY KEY(Session,Execution));
                    CREATE TABLE IF NOT EXISTS SourceSequences(Session TEXT PRIMARY KEY, Value INTEGER NOT NULL);
                    INSERT INTO SourceSequences SELECT Session,MAX(Sequence) FROM Outbox GROUP BY Session
                      ON CONFLICT(Session) DO UPDATE SET Value=MAX(Value,excluded.Value);
                    INSERT OR IGNORE INTO Meta VALUES('SchemaVersion','1');
                    """;
                command.ExecuteNonQuery();
                using var insert = connection.CreateCommand();
                insert.CommandText = "INSERT OR IGNORE INTO Meta VALUES('Machine',$machine)";
                insert.Parameters.AddWithValue("$machine", options.MachineId.ToString("D"));
                insert.ExecuteNonQuery();
                using var check = connection.CreateCommand();
                check.CommandText = "SELECT Value FROM Meta WHERE Name='Machine'";
                if (!string.Equals(check.ExecuteScalar() as string, options.MachineId.ToString("D"), StringComparison.Ordinal)) throw new DriverQueueIdentityException();
                check.CommandText = "SELECT Value FROM Meta WHERE Name='SchemaVersion'";
                if (check.ExecuteScalar() as string != "1") throw new DriverStorageException();
                return 0;
            });
        }
        catch { lease.Dispose(); throw; }
    }

    /// <summary>Maps file/database errors into a typed storage failure while preserving identity and capacity errors.</summary>
    private T Access<T>(Func<SqliteConnection, T> action)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            try
            {
                using var connection = new SqliteConnection(connectionString);
                connection.Open();
                using var settings = connection.CreateCommand();
                settings.CommandText = "PRAGMA synchronous=FULL; PRAGMA busy_timeout=5000;";
                settings.ExecuteNonQuery();
                return action(connection);
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException) { throw new DriverStorageException(error); }
        }
    }

    /// <summary>Commits the serialized contract before returning its identity. Equivalent retries do not allocate another queue row.</summary>
    public Guid Enqueue(object contract)
        => Access(connection =>
        {
            using var transaction = connection.BeginTransaction();
            var id = EnqueueCore(connection, transaction, contract);
            transaction.Commit(); return id;
        });

    /// <summary>Inserts within the caller's transaction so compound recording operations cannot be partially committed.</summary>
    private Guid EnqueueCore(SqliteConnection connection, SqliteTransaction transaction, object contract)
    {
        if (contract is MachiningEvent boundary && boundary.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
        {
            // Normalize a private copy; caller mutations cannot change queued/retried payloads.
            boundary = JsonSerializer.Deserialize<MachiningEvent>(JsonSerializer.Serialize(boundary, MachiningContractJson.Options), MachiningContractJson.Options)!;
            if (boundary.Occurrence == EventOccurrence.ExecutionStarted &&
                boundary.Value is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty("contextId", out _))
            {
                var snapshot=value.Deserialize<MachiningContext>(MachiningContractJson.Options)!;
                boundary.ContextId ??= snapshot.ContextId;
                boundary.Value=JsonSerializer.SerializeToElement(LifecycleContexts.ForEvent(snapshot,boundary),MachiningContractJson.Options);
            }
            else if (boundary.Occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
                boundary.Value=null;
            contract = boundary;
        }
        var kind = contract switch { MachiningContext => "context", MachiningEvent => "event", _ => throw new ArgumentException("Only contexts and events can be queued.", nameof(contract)) };
        // Extract metadata from the serialized snapshot so later caller mutations cannot change a queued payload.
        var payload = JsonSerializer.Serialize(contract, contract.GetType(), MachiningContractJson.Options);
        var data = JsonSerializer.Deserialize<JsonElement>(payload);
        var id = data.GetProperty(kind == "context" ? "contextId" : "eventId").GetGuid();
        var session = data.GetProperty("driverSessionId").GetGuid();
        var sequence = data.GetProperty("sequence").GetInt64();
        // Global transport is an explicit device-service opt-in, not an unrestricted
        // Driver queue: only classifications with a real machine identity are accepted.
        if (id == Guid.Empty || session == Guid.Empty || sequence <= 0 || (options.GlobalDeviceService ? data.GetProperty("machineId").GetGuid() == Guid.Empty || contract is not MachiningEvent { Occurrence: EventOccurrence.QualityClassificationChanged } : data.GetProperty("machineId").GetGuid() != options.MachineId) || data.GetProperty("schemaVersion").GetInt32() is not (6 or 7))
            throw new ArgumentException("Use non-empty contract identities, the configured machine, schema v6 or v7, and a positive source sequence.", nameof(contract));
        if (JsonSerializer.SerializeToUtf8Bytes(new SocketMessage(kind, Guid.NewGuid(), data), SocketProtocol.Json).Length > SocketProtocol.MaximumFrameBytes)
            throw new ArgumentException("The serialized contract exceeds the TCP frame limit.", nameof(contract));
        using var find = connection.CreateCommand(); find.Transaction = transaction;
        find.CommandText = "SELECT MessageId,Kind,Payload FROM Outbox WHERE MessageId=$id OR (Session=$session AND Sequence=$sequence)";
        find.Parameters.AddWithValue("$id", id.ToString("D")); find.Parameters.AddWithValue("$session", session.ToString("D")); find.Parameters.AddWithValue("$sequence", sequence);
        using (var reader = find.ExecuteReader())
            if (reader.Read())
            {
                if (reader.GetString(0) != id.ToString("D") || reader.GetString(1) != kind || reader.GetString(2) != payload || reader.Read()) throw new DriverMessageIdentityException();
                return id;
            }
        using var count = connection.CreateCommand(); count.Transaction = transaction;
        count.CommandText = "SELECT COUNT(*) FROM Outbox WHERE State!='Delivered'";
        if ((long)count.ExecuteScalar()! >= options.MaximumPendingMessages) throw new DriverQueueFullException();
        using var insert = connection.CreateCommand(); insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO Outbox(MessageId,Session,Sequence,Kind,Payload) VALUES($id,$session,$sequence,$kind,$payload)";
        insert.Parameters.AddWithValue("$id", id.ToString("D")); insert.Parameters.AddWithValue("$session", session.ToString("D")); insert.Parameters.AddWithValue("$sequence", sequence);
        insert.Parameters.AddWithValue("$kind", kind); insert.Parameters.AddWithValue("$payload", payload);
        insert.ExecuteNonQuery();
        insert.CommandText = "INSERT INTO SourceSequences VALUES($session,$sequence) ON CONFLICT(Session) DO UPDATE SET Value=MAX(Value,excluded.Value)";
        insert.ExecuteNonQuery();
        // Keep the latest context independently of receipt retention/purging.
        MachiningContext? currentSnapshot = contract as MachiningContext;
        if (contract is MachiningEvent queued && queued.ExecutionId is not null)
        {
            if (queued.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted &&
                queued.Value is { ValueKind: JsonValueKind.Object } full && full.TryGetProperty("contextId", out _))
                currentSnapshot = full.Deserialize<MachiningContext>(MachiningContractJson.Options);
            else if (LatestContext(connection, transaction, queued.DriverSessionId, queued.ExecutionId) is { } previous)
                currentSnapshot = MachiningMonitor.Core.MachiningContextReducer.Advance(previous, queued);
        }
        if (currentSnapshot?.ExecutionId is { } snapshotExecution)
        {
            using var save = connection.CreateCommand(); save.Transaction = transaction;
            save.CommandText = "INSERT INTO CurrentContexts VALUES($session,$execution,$payload) ON CONFLICT(Session,Execution) DO UPDATE SET Payload=excluded.Payload";
            save.Parameters.AddWithValue("$session", currentSnapshot.DriverSessionId.ToString("D"));
            save.Parameters.AddWithValue("$execution", snapshotExecution);
            save.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(currentSnapshot, MachiningContractJson.Options));
            save.ExecuteNonQuery();
        }
        if (contract is MachiningEvent lifecycle && lifecycle.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
        {
            var stateSequence = NextSequence(connection, transaction, session);
            foreach (var status in LifecycleEvents.StatusChanges(lifecycle, stateSequence, checked(stateSequence + 1)))
                EnqueueCore(connection, transaction, status);
        }
        return id;
    }

    /// <summary>
    /// Finds the session/execution snapshot in the same SQLite transaction, falling back to
    /// reconstructing it from retained outbox messages.
    /// </summary>
    private static MachiningContext? LatestContext(SqliteConnection connection, SqliteTransaction transaction, Guid session, string? execution)
    {
        using var saved = connection.CreateCommand(); saved.Transaction = transaction;
        saved.CommandText = "SELECT Payload FROM CurrentContexts WHERE Session=$session AND Execution=$execution";
        saved.Parameters.AddWithValue("$session", session.ToString("D")); saved.Parameters.AddWithValue("$execution", execution ?? "");
        if (saved.ExecuteScalar() is string stored) return JsonSerializer.Deserialize<MachiningContext>(stored, MachiningContractJson.Options);
        using var query = connection.CreateCommand(); query.Transaction = transaction;
        query.CommandText = "SELECT Kind,Payload FROM Outbox WHERE Session=$session ORDER BY Sequence";
        query.Parameters.AddWithValue("$session", session.ToString("D"));
        MachiningContext? current = null;
        using var rows = query.ExecuteReader();
        while (rows.Read())
        {
            if (rows.GetString(0) == "context")
            {
                var context = JsonSerializer.Deserialize<MachiningContext>(rows.GetString(1), MachiningContractJson.Options)!;
                if (context.ExecutionId == execution) current = context;
                continue;
            }
            var item = JsonSerializer.Deserialize<MachiningEvent>(rows.GetString(1), MachiningContractJson.Options)!;
            if (item.ExecutionId != execution) continue;
            if (item.Occurrence == EventOccurrence.ExecutionStarted && item.Value is { ValueKind: JsonValueKind.Object } initial)
                current = initial.Deserialize<MachiningContext>(MachiningContractJson.Options);
            else if (current is not null) current = MachiningMonitor.Core.MachiningContextReducer.Advance(current, item) ?? current;
        }
        return current;
    }

    /// <summary>Atomically queues a start with complete context and two stable atomic status events.</summary>
    public RecordingStart StartRecording(MachiningContext context) => Access(connection =>
    {
        if (string.IsNullOrWhiteSpace(context.ExecutionId) || context.ExecutionId.Length > 256) throw new ArgumentException("A recording context requires an execution ID.");
        var contextPayload = JsonSerializer.Serialize(context, MachiningContractJson.Options);
        using var transaction = connection.BeginTransaction(); using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT ContextPayload,StartId FROM RecordingOperations WHERE Execution=$execution"; command.Parameters.AddWithValue("$execution", context.ExecutionId);
        using (var reader = command.ExecuteReader())
            if (reader.Read())
            {
                if (reader.GetString(0) != contextPayload) throw new DriverMessageIdentityException();
                return new RecordingStart(context.ExecutionId, context.ContextId, Guid.Parse(reader.GetString(1)));
            }
        var firstSequence = NextSequence(connection, transaction, context.DriverSessionId);
        var initial = JsonSerializer.Deserialize<MachiningContext>(contextPayload, SocketProtocol.Json)!;
        initial.Sequence = firstSequence;
        initial.MachineState = MachineState.Running; initial.MachineActivity = MachineActivity.Machining;
        var start = new MachiningEvent
        {
            SchemaVersion = 7,
            EventId = Guid.NewGuid(), MachineId = options.MachineId, DriverSessionId = context.DriverSessionId,
            Sequence = firstSequence, OccurredAtUtc = context.OccurredAtUtc,
            ExecutionId = context.ExecutionId, ContextId = context.ContextId, Occurrence = EventOccurrence.ExecutionStarted,
            ProgramName = context.ProgramName, Simulation = context.Simulation,
            Value = JsonSerializer.SerializeToElement(initial, MachiningContractJson.Options), Notes = "Execution started"
        };
        EnqueueCore(connection, transaction, start);
        command.CommandText = "INSERT INTO RecordingOperations(Execution,ContextPayload,StartId) VALUES($execution,$context,$start)";
        command.Parameters.AddWithValue("$context", contextPayload); command.Parameters.AddWithValue("$start", start.EventId.ToString("D")); command.ExecuteNonQuery();
        command.CommandText = "INSERT OR IGNORE INTO Subscriptions(Execution) VALUES($execution); INSERT INTO Meta VALUES('ActiveExecution',$execution) ON CONFLICT(Name) DO UPDATE SET Value=$execution";
        command.ExecuteNonQuery(); transaction.Commit(); return new RecordingStart(context.ExecutionId, context.ContextId, start.EventId);
    });

    /// <summary>Atomically queues an end/abort with null Value and two Idle status events.</summary>
    public Guid EndRecording(string execution, EventOccurrence occurrence, DateTimeOffset atUtc) => Access(connection =>
    {
        if (atUtc == default || atUtc.Offset != TimeSpan.Zero) throw new ArgumentException("Use the actual UTC time with zero offset.", nameof(atUtc));
        using var transaction = connection.BeginTransaction(); using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT ContextPayload,EndId,EndOccurrence FROM RecordingOperations WHERE Execution=$execution"; command.Parameters.AddWithValue("$execution", execution);
        MachiningContext context;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidOperationException("Start this recording through the high-level API before ending it.");
            if (!reader.IsDBNull(1))
            {
                if (reader.GetString(2) != occurrence.ToString()) throw new DriverMessageIdentityException();
                return Guid.Parse(reader.GetString(1));
            }
            context = JsonSerializer.Deserialize<MachiningContext>(reader.GetString(0), SocketProtocol.Json)!;
        }
        var end = new MachiningEvent
        {
            SchemaVersion = 7,
            EventId = Guid.NewGuid(), MachineId = options.MachineId, DriverSessionId = context.DriverSessionId,
            Sequence = NextSequence(connection, transaction, context.DriverSessionId), OccurredAtUtc = atUtc,
            ExecutionId = execution, ContextId = context.ContextId, Occurrence = occurrence,
            ProgramName = context.ProgramName, Simulation = context.Simulation,
            Value = null, Notes = "Execution ended"
        };
        EnqueueCore(connection, transaction, end);
        command.CommandText = "UPDATE RecordingOperations SET EndId=$id,EndOccurrence=$occurrence WHERE Execution=$execution";
        command.Parameters.AddWithValue("$id", end.EventId.ToString("D")); command.Parameters.AddWithValue("$occurrence", occurrence.ToString()); command.ExecuteNonQuery();
        transaction.Commit(); return end.EventId;
    });

    /// <summary>Restores high-level operation identities so the application can inspect an execution after restarting.</summary>
    public RecordingOperationSnapshot? RecordingOperation(string execution) => Access(connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT json_extract(ContextPayload,'$.contextId'),StartId,EndId,EndOccurrence FROM RecordingOperations WHERE Execution=$execution";
        command.Parameters.AddWithValue("$execution", execution); using var reader = command.ExecuteReader();
        return reader.Read() ? new RecordingOperationSnapshot(execution, Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), reader.IsDBNull(2) ? null : Guid.Parse(reader.GetString(2)), reader.IsDBNull(3) ? null : reader.GetString(3)) : null;
    });

    /// <summary>Allocates the next sequence while holding the same durable transaction as the generated operation.</summary>
    private static long NextSequence(SqliteConnection connection, SqliteTransaction transaction, Guid session)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT COALESCE(MAX(Value),0) FROM SourceSequences WHERE Session=$session"; command.Parameters.AddWithValue("$session", session.ToString("D"));
        return checked((long)command.ExecuteScalar()! + 1);
    }

    /// <summary>Reserves a monotonic source sequence independently of receipt retention; unused reservations only create harmless gaps.</summary>
    public long AllocateSequence(Guid session) => Access(connection =>
    {
        if (session == Guid.Empty) throw new ArgumentException("Use a non-empty Driver session GUID.", nameof(session));
        using var transaction = connection.BeginTransaction(); var next = NextSequence(connection, transaction, session);
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "INSERT INTO SourceSequences VALUES($session,$next) ON CONFLICT(Session) DO UPDATE SET Value=$next";
        command.Parameters.AddWithValue("$session", session.ToString("D")); command.Parameters.AddWithValue("$next", next); command.ExecuteNonQuery(); transaction.Commit(); return next;
    });

    /// <summary>Reads the oldest unfinished message, including blocked rows so later messages cannot overtake it.</summary>
    public QueuedContract? Head() => Access(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT MessageId,Kind,Payload,State,Attempts,ErrorCode,Rejection FROM Outbox WHERE State!='Delivered' ORDER BY Ordinal LIMIT 1";
        using var reader = command.ExecuteReader();
        return reader.Read() ? new QueuedContract(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), Enum.Parse<DeliveryState>(reader.GetString(3)), reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetInt32(5), reader.IsDBNull(6) ? null : JsonSerializer.Deserialize<ServiceRejection>(reader.GetString(6), SocketProtocol.Json)) : null;
    });

    /// <summary>Counts an attempt before writing to the network; a crash cannot turn an unconfirmed message into a delivered one.</summary>
    public void Attempt(Guid id) => Update(id, "UPDATE Outbox SET Attempts=Attempts+1 WHERE MessageId=$id AND State='Pending'");

    /// <summary>Retains permanent rejections for inspection and explicit retry after their cause has been corrected.</summary>
    public void Block(Guid id, DriverServiceException error) => Access(connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "UPDATE Outbox SET State='Blocked',ErrorCode=$code,Rejection=$rejection WHERE MessageId=$id";
        command.Parameters.AddWithValue("$id", id.ToString("D")); command.Parameters.AddWithValue("$code", error.Code);
        command.Parameters.AddWithValue("$rejection", JsonSerializer.Serialize(new ServiceRejection(error.Code, error.RequestId, error.Title, error.Errors), SocketProtocol.Json));
        if (command.ExecuteNonQuery() != 1) throw new DriverStorageException(); return 0;
    });

    /// <summary>Releases one blocked message without changing its original identity, payload, or queue position.</summary>
    public void Retry(Guid id) => Update(id, "UPDATE Outbox SET State='Pending',ErrorCode=NULL,Rejection=NULL WHERE MessageId=$id AND State='Blocked'");

    /// <summary>Applies a single durable update; public retries fail explicitly if their row does not exist or is not blocked.</summary>
    private void Update(Guid id, string sql, int? code = null) => Access(connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        if (code.HasValue) command.Parameters.AddWithValue("$code", code.Value);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("The requested queue transition is not available.");
        return 0;
    });

    /// <summary>Marks delivery only after a matching valid receipt, retaining that receipt for restart-safe inspection.</summary>
    public void Delivered(Guid id, DriverReceipt receipt) => Access(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Outbox SET State='Delivered',ErrorCode=NULL,Rejection=NULL,Receipt=$receipt,DeliveredAt=$at WHERE MessageId=$id AND State='Pending'";
        command.Parameters.AddWithValue("$receipt", JsonSerializer.Serialize(receipt, SocketProtocol.Json));
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O")); command.Parameters.AddWithValue("$id", id.ToString("D"));
        if (command.ExecuteNonQuery() != 1) throw new DriverStorageException();
        return 0;
    });

    /// <summary>Returns a durable delivery snapshot, including a receipt retained across process restarts.</summary>
    public DeliverySnapshot? Find(Guid id) => Access(connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT State,Attempts,ErrorCode,Receipt,Rejection FROM Outbox WHERE MessageId=$id";
        command.Parameters.AddWithValue("$id", id.ToString("D")); using var reader = command.ExecuteReader();
        return reader.Read() ? new DeliverySnapshot(id, Enum.Parse<DeliveryState>(reader.GetString(0)), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetInt32(2), reader.IsDBNull(3) ? null : JsonSerializer.Deserialize<DriverReceipt>(reader.GetString(3), SocketProtocol.Json), reader.IsDBNull(4) ? null : JsonSerializer.Deserialize<ServiceRejection>(reader.GetString(4), SocketProtocol.Json)) : null;
    });

    /// <summary>Persists the active execution independently from the connection, so reconnects resume the latest subscription.</summary>
    public void Subscribe(string execution) => Access(connection =>
    {
        using var transaction = connection.BeginTransaction(); using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "INSERT OR IGNORE INTO Subscriptions(Execution) VALUES($execution); INSERT INTO Meta VALUES('ActiveExecution',$execution) ON CONFLICT(Name) DO UPDATE SET Value=$execution";
        command.Parameters.AddWithValue("$execution", execution); command.ExecuteNonQuery(); transaction.Commit(); return 0;
    });

    /// <summary>Returns the current execution and its last application-acknowledged cursor.</summary>
    public (string Execution, long Cursor)? Subscription() => Access(connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT Execution,Cursor FROM Subscriptions WHERE Execution=(SELECT Value FROM Meta WHERE Name='ActiveExecution')";
        using var reader = command.ExecuteReader(); return reader.Read() ? (reader.GetString(0), reader.GetInt64(1)) : ((string, long)?)null;
    });

    /// <summary>Stores received notifications before exposing them. Replayed IDs are idempotent and conflicting payloads are rejected.</summary>
    public void Receive(OperationNotification notification) => Access(connection =>
    {
        using var transaction = connection.BeginTransaction();
        using var check = connection.CreateCommand(); check.Transaction = transaction;
        check.CommandText = "SELECT Cursor FROM Subscriptions WHERE Execution=$execution"; check.Parameters.AddWithValue("$execution", notification.ExecutionId);
        var cursor = check.ExecuteScalar();
        if (cursor is null) throw new DriverProtocolException("An unsolicited notification references an unknown execution.");
        if (notification.Id <= (long)cursor) return 0;
        var payload = JsonSerializer.Serialize(notification, SocketProtocol.Json);
        check.CommandText = "SELECT Payload FROM Notifications WHERE Execution=$execution AND Id=$id"; check.Parameters.AddWithValue("$id", notification.Id);
        if (check.ExecuteScalar() is string existing)
        {
            if (existing != payload) throw new DriverProtocolException("A service notification ID was reused with different content.");
            return 0;
        }
        check.CommandText = "SELECT COUNT(*) FROM Notifications";
        if ((long)check.ExecuteScalar()! >= options.MaximumPendingNotifications) throw new DriverQueueFullException();
        check.CommandText = "INSERT INTO Notifications VALUES($execution,$id,$payload)"; check.Parameters.AddWithValue("$payload", payload);
        check.ExecuteNonQuery(); transaction.Commit(); return 0;
    });

    /// <summary>Reads unread notifications without advancing the durable cursor; the application acknowledges after processing.</summary>
    public IReadOnlyList<OperationNotification> Notifications(string execution, int limit) => Access(connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT Payload FROM Notifications WHERE Execution=$execution ORDER BY Id LIMIT $limit";
        command.Parameters.AddWithValue("$execution", execution); command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader(); var result = new List<OperationNotification>();
        while (reader.Read()) result.Add(JsonSerializer.Deserialize<OperationNotification>(reader.GetString(0), SocketProtocol.Json)!);
        return (IReadOnlyList<OperationNotification>)result;
    });

    /// <summary>Reads durable notifications for the optional automatic handler, including older executions still awaiting consumption.</summary>
    public IReadOnlyList<OperationNotification> AllNotifications() => Access(connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT Payload FROM Notifications ORDER BY Id,Execution LIMIT 100";
        using var reader = command.ExecuteReader(); var result = new List<OperationNotification>();
        while (reader.Read()) result.Add(JsonSerializer.Deserialize<OperationNotification>(reader.GetString(0), SocketProtocol.Json)!);
        return (IReadOnlyList<OperationNotification>)result;
    });

    /// <summary>Commits an in-order acknowledgment and removes only that consumed notification in the same transaction.</summary>
    public void Acknowledge(string execution, long id) => Access(connection =>
    {
        using var transaction = connection.BeginTransaction(); using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT Cursor FROM Subscriptions WHERE Execution=$execution"; command.Parameters.AddWithValue("$execution", execution);
        if (command.ExecuteScalar() is not long cursor) throw new InvalidOperationException("Unknown execution subscription.");
        if (id <= cursor) return 0;
        command.CommandText = "SELECT MIN(Id) FROM Notifications WHERE Execution=$execution";
        if (command.ExecuteScalar() is not long next || next != id) throw new InvalidOperationException("Acknowledge notifications in order after processing them.");
        command.CommandText = "UPDATE Subscriptions SET Cursor=$id WHERE Execution=$execution; DELETE FROM Notifications WHERE Execution=$execution AND Id=$id";
        command.Parameters.AddWithValue("$id", id); command.ExecuteNonQuery(); transaction.Commit(); return 0;
    });

    /// <summary>Explicitly removes old delivered receipts; pending and blocked contracts are never purged.</summary>
    public int Purge(DateTimeOffset before) => Access(connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = """
            DELETE FROM Outbox WHERE State='Delivered' AND DeliveredAt<$at
              AND MessageId NOT IN (SELECT StartId FROM RecordingOperations)
              AND MessageId NOT IN (SELECT EndId FROM RecordingOperations WHERE EndId IS NOT NULL)
              AND MessageId NOT IN (SELECT json_extract(ContextPayload,'$.contextId') FROM RecordingOperations)
            """;
        command.Parameters.AddWithValue("$at", before.ToUniversalTime().ToString("O")); return command.ExecuteNonQuery();
    });

    /// <summary>Releases the process lease only after the owning client has stopped all network workers.</summary>
    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; lease.Dispose(); } }
}
