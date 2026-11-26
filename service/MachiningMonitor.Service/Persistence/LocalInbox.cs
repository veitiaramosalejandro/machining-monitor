// Module: LocalInbox.cs
// Implements the exclusive, crash-recoverable SQLite inbox, durable acknowledgments, and delivery state lookup.
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Service.Persistence;

/// <summary>Describes local delivery status and whether the accepted request was an identical retry.</summary>
public sealed record LocalReceipt(MessageEnvelope Message, string State, bool Duplicate);

/// <summary>Signals reuse of a message ID or source sequence with different immutable content.</summary>
public sealed class IdentityConflictException : Exception;

/// <summary>Signals that pending and blocked messages have reached the configured inbox capacity.</summary>
public sealed class InboxFullException : Exception;

/// <summary>Durably accepts immutable messages before SQL delivery and retains their identities for safe retries.</summary>
public sealed class LocalInbox : IDisposable
{
    private readonly string connectionString;
    private readonly int capacity;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly FileStream lease;

    /// <summary>Acquires exclusive ownership of the local inbox directory and initializes its durable SQLite schema.</summary>
    public LocalInbox(IOptions<IngestionOptions> options)
    {
        var config = options.Value;
        capacity = config.MaximumPendingMessages;
        var directory = Path.GetFullPath(config.DataDirectory, AppContext.BaseDirectory);
        Directory.CreateDirectory(directory);
        // Only one process may deliver from this inbox. Local storage must not be a network share.
        lease = new FileStream(Path.Combine(directory, "inbox.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "inbox.db"),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString();
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS Inbox (
                    Ordinal INTEGER PRIMARY KEY AUTOINCREMENT,
                    MessageId TEXT NOT NULL UNIQUE,
                    Kind TEXT NOT NULL,
                    MachineId TEXT NOT NULL COLLATE BINARY,
                    DriverSessionId TEXT NOT NULL,
                    Sequence INTEGER NOT NULL,
                    ExecutionId TEXT NULL,
                    OccurredAtUtc TEXT NOT NULL,
                    ReceivedAtUtc TEXT NOT NULL,
                    ClientName TEXT NOT NULL,
                    PayloadHash TEXT NOT NULL,
                    Payload TEXT NOT NULL,
                    State TEXT NOT NULL DEFAULT 'queued',
                    UNIQUE(MachineId, DriverSessionId, Sequence)
                );
                CREATE INDEX IF NOT EXISTS IX_Inbox_State ON Inbox(State, Ordinal);
                CREATE INDEX IF NOT EXISTS IX_Inbox_MachineOrdinal ON Inbox(MachineId, Ordinal);
                """;
            command.ExecuteNonQuery();
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>Opens a local SQLite connection with FULL synchronization so acknowledged commits are flushed durably.</summary>
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA synchronous=FULL;";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Atomically deduplicates or stores a message before acknowledging it; conflicts and capacity failures leave it unaccepted.</summary>
    public async Task<LocalReceipt> AcceptAsync(MessageEnvelope message, CancellationToken token)
        => (await AcceptManyAsync([message], token))[0];

    /// <summary>Commits a simulation request and its derived events together, including retry deduplication.</summary>
    public async Task<LocalReceipt[]> AcceptManyAsync(MessageEnvelope[] messages, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            var receipts = messages.Select(message => AcceptCore(message, connection, transaction)).ToArray();
            transaction.Commit();
            return receipts;
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Commits one canonical message within the caller transaction, reuses exact duplicates and rejects
    /// changed content under an existing identity or sequence.
    /// </summary>
    /// <remarks>
    /// The caller owns the SQLite transaction, allowing a lifecycle boundary and its two status events
    /// to commit together. Matching identities with changed payloads are conflicts, not harmless
    /// duplicates.
    /// </remarks>
    private LocalReceipt AcceptCore(MessageEnvelope message, SqliteConnection connection, SqliteTransaction transaction)
    {
    using var lookup = connection.CreateCommand();
    lookup.Transaction = transaction;
    lookup.CommandText = """
        SELECT * FROM Inbox WHERE MessageId=$id OR
            (MachineId=$machine AND DriverSessionId=$session AND Sequence=$sequence);
        """;
    AddIdentity(lookup, message);
    using (var reader = lookup.ExecuteReader())
    {
        if (reader.Read())
        {
            var original = Read(reader);
            if (original.Message.MessageId != message.MessageId || original.Message.Kind != message.Kind || !original.Message.HasEquivalentPayload(message) || reader.Read())
                throw new IdentityConflictException();
            return original with
            {
                Duplicate = true
            };
        }
    }

    using var count = connection.CreateCommand();
    count.Transaction = transaction;
    count.CommandText = "SELECT COUNT(*) FROM Inbox WHERE State <> 'stored';";
    if (Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture) >= capacity)
        throw new InboxFullException();
    using var insert = connection.CreateCommand();
    insert.Transaction = transaction;
    insert.CommandText = """
        INSERT INTO Inbox (MessageId,Kind,MachineId,DriverSessionId,Sequence,ExecutionId,
            OccurredAtUtc,ReceivedAtUtc,ClientName,PayloadHash,Payload)
        VALUES ($id,$kind,$machine,$session,$sequence,$execution,$occurred,$received,$client,$hash,$payload);
        """;
    AddIdentity(insert, message);
    insert.Parameters.AddWithValue("$kind", message.Kind);
    insert.Parameters.AddWithValue("$execution", (object? )message.ExecutionId ?? DBNull.Value);
    insert.Parameters.AddWithValue("$occurred", message.OccurredAtUtc.ToString("O"));
    insert.Parameters.AddWithValue("$received", message.ReceivedAtUtc.ToString("O"));
    insert.Parameters.AddWithValue("$client", message.ClientName);
    insert.Parameters.AddWithValue("$hash", message.PayloadHash);
    insert.Parameters.AddWithValue("$payload", message.Payload);
    insert.ExecuteNonQuery();

        return new(message, "queued", false);
    }

    /// <summary>Looks up a retained receipt by message ID, returning null when the local inbox has no such record.</summary>
    public LocalReceipt? Find(Guid id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM Inbox WHERE MessageId=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>Reads up to the requested number of queued messages in local reception order for SQL delivery.</summary>
    public List<MessageEnvelope> Pending(int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM Inbox WHERE State='queued' ORDER BY Ordinal LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var messages = new List<MessageEnvelope>();
        while (reader.Read())
            messages.Add(Read(reader).Message);
        return messages;
    }

    /// <summary>Feeds local recording independently of SQL connectivity, including already delivered messages.</summary>
    public List<(long Ordinal, MessageEnvelope Message)> ReadAfter(long ordinal, int limit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM Inbox WHERE Ordinal > $after ORDER BY Ordinal LIMIT $limit";
        command.Parameters.AddWithValue("$after", ordinal);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var messages = new List<(long, MessageEnvelope)>();
        while (reader.Read())
            messages.Add((reader.GetInt64(reader.GetOrdinal("Ordinal")), Read(reader).Message));
        return messages;
    }

    /// <summary>Captures the live-stream starting point without replaying historical events.</summary>
    public long TailOrdinal()
    {
        using var connection=Open();using var command=connection.CreateCommand();
        command.CommandText="SELECT COALESCE(MAX(Ordinal),0) FROM Inbox";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Reads a machine's committed events in reception order, independently of Analyzer/SQL availability.</summary>
    public List<(long Ordinal, MessageEnvelope Message)> ReadEventsAfter(Guid machine,long ordinal,int limit)
    {
        using var connection=Open();using var command=connection.CreateCommand();
        command.CommandText="SELECT * FROM Inbox WHERE MachineId=$machine AND Kind='event' AND Ordinal>$after ORDER BY Ordinal LIMIT $limit";
        command.Parameters.AddWithValue("$machine",machine.ToString("D"));
        command.Parameters.AddWithValue("$after",ordinal);command.Parameters.AddWithValue("$limit",limit);
        using var reader=command.ExecuteReader();var messages=new List<(long,MessageEnvelope)>();
        while(reader.Read())messages.Add((reader.GetInt64(reader.GetOrdinal("Ordinal")),Read(reader).Message));
        return messages;
    }

    /// <summary>Marks a retained message stored after SQL confirmation, or blocked after an identity conflict.</summary>
    public void SetState(Guid id, string state)
    {
        if (state is not ("stored" or "blocked"))
            throw new ArgumentException("Invalid delivery state.", nameof(state));
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Inbox SET State=$state WHERE MessageId=$id;";
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$state", state);
        command.ExecuteNonQuery();
    }

    /// <summary>Counts queued, stored, and blocked messages only for the supplied authorized machine identifiers.</summary>
    public Dictionary<string, long> Counts(Guid[] machines)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var names = machines.Select((_, index) => "$m" + index).ToArray();
        command.CommandText = $"SELECT State,COUNT(*) FROM Inbox WHERE MachineId IN ({string.Join(',', names)}) GROUP BY State;";
        for (var i = 0; i < machines.Length; i++)
            command.Parameters.AddWithValue(names[i], machines[i].ToString("D"));
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, long>
        {
            ["queued"] = 0,
            ["stored"] = 0,
            ["blocked"] = 0
        };
        while (reader.Read())
            result[reader.GetString(0)] = reader.GetInt64(1);
        return result;
    }

    /// <summary>Binds the parameterized message ID and source identity used by inbox lookups and inserts.</summary>
    private static void AddIdentity(SqliteCommand command, MessageEnvelope message)
    {
        command.Parameters.AddWithValue("$id", message.MessageId.ToString());
        command.Parameters.AddWithValue("$machine", message.MachineId.ToString("D"));
        command.Parameters.AddWithValue("$session", message.DriverSessionId.ToString());
        command.Parameters.AddWithValue("$sequence", message.Sequence);
    }

    /// <summary>Reconstructs the immutable envelope and delivery receipt from the current SQLite result row.</summary>
    private static LocalReceipt Read(SqliteDataReader reader)
    {
        // Reads a non-null text column by its database name.
        // Summary: Reads a required string column from the current SQLite row by its explicit column name.
        string Text(string name) => reader.GetString(reader.GetOrdinal(name));
        return new(new MessageEnvelope { MessageId = Guid.Parse(Text("MessageId")), Kind = Text("Kind"), MachineId = Guid.Parse(Text("MachineId")), DriverSessionId = Guid.Parse(Text("DriverSessionId")), Sequence = reader.GetInt64(reader.GetOrdinal("Sequence")), ExecutionId = reader.IsDBNull(reader.GetOrdinal("ExecutionId")) ? null : Text("ExecutionId"), OccurredAtUtc = DateTimeOffset.Parse(Text("OccurredAtUtc"), CultureInfo.InvariantCulture), ReceivedAtUtc = DateTimeOffset.Parse(Text("ReceivedAtUtc"), CultureInfo.InvariantCulture), ClientName = Text("ClientName"), PayloadHash = Text("PayloadHash"), Payload = Text("Payload") }, Text("State"), false);
    }

    /// <summary>Releases the process-exclusive inbox lease and the in-process acceptance gate.</summary>
    public void Dispose()
    {
        lease.Dispose();
        gate.Dispose();
    }
}
