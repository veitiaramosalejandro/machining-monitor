// Module: SqlStore.cs
// Maps SQL tables and indexes and atomically stores immutable messages with queryable context/event projections.
using System.Text.Json;
using MachiningMonitor.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace MachiningMonitor.Service.Persistence;

/// <summary>Provides indexed SQL storage for immutable messages and queryable context/event projections.</summary>
public sealed class MonitorDbContext(DbContextOptions<MonitorDbContext> options) : DbContext(options)
{
    public DbSet<MessageEnvelope> Messages => Set<MessageEnvelope>();
    public DbSet<ContextRecord> Contexts => Set<ContextRecord>();
    public DbSet<EventRecord> Events => Set<EventRecord>();

    /// <summary>Defines the SQL schema, immutable message identity indexes, and atomic context/event projection relationships.</summary>
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("ma");
        var message = model.Entity<MessageEnvelope>();
        message.ToTable("Messages");
        message.HasKey(x => x.MessageId);
        message.Property(x => x.MessageId).ValueGeneratedNever();
        message.Property(x => x.MachineId).HasColumnType("uniqueidentifier");
        message.Property(x => x.ExecutionId).HasMaxLength(256).UseCollation("Latin1_General_100_BIN2");
        message.Property(x => x.Kind).HasMaxLength(16);
        message.Property(x => x.ClientName).HasMaxLength(128);
        message.Property(x => x.PayloadHash).HasMaxLength(64).IsUnicode(false);
        message.Property(x => x.Payload).HasColumnType("nvarchar(max)");
        message.Property(x => x.SchemaVersion).HasDefaultValue(6);
        message.HasIndex(x => new { x.MachineId, x.DriverSessionId, x.Sequence }).IsUnique();
        message.HasIndex(x => new { x.MachineId, x.ExecutionId, x.OccurredAtUtc });
        var context = model.Entity<ContextRecord>();
        context.ToTable("Contexts");
        context.HasKey(x => x.MessageId);
        context.Property(x => x.MessageId).ValueGeneratedNever();
        context.HasOne<MessageEnvelope>().WithOne().HasForeignKey<ContextRecord>(x => x.MessageId).OnDelete(DeleteBehavior.Restrict);
        context.Property(x => x.ProgramName).HasMaxLength(8192);
        context.Property(x => x.ProgramPath).HasMaxLength(8192);
        context.Property(x => x.MachineName).HasMaxLength(8192);
        context.Property(x => x.Operator).HasMaxLength(8192);
        context.Property(x => x.Work).HasMaxLength(8192);
        context.Property(x => x.Part).HasMaxLength(8192);
        context.Property(x => x.PartMaterialDesignation).HasMaxLength(8192);
        context.Property(x => x.Operation).HasMaxLength(8192);
        context.Property(x => x.Strategy).HasMaxLength(8192);
        context.Property(x => x.Tool).HasMaxLength(8192);
        context.Property(x => x.ToolTypeDesignation).HasMaxLength(8192);
        context.Property(x => x.ToolMaterialDesignation).HasMaxLength(8192);
        context.Property(x => x.Notes).HasMaxLength(8192);
        var item = model.Entity<EventRecord>();
        item.ToTable("Events");
        item.HasKey(x => x.MessageId);
        item.Property(x => x.MessageId).ValueGeneratedNever();
        item.HasOne<MessageEnvelope>().WithOne().HasForeignKey<EventRecord>(x => x.MessageId).OnDelete(DeleteBehavior.Restrict);
        item.HasIndex(x => new { x.Category, x.Occurrence });
        item.HasIndex(x => x.ContextId);
        item.Property(x => x.ClassifiedBy).HasMaxLength(8192);
        item.Property(x => x.Code).HasMaxLength(8192);
        item.Property(x => x.Message).HasMaxLength(8192);
    // Contexts may arrive after their events; references are retained without an arrival-order foreign key.
    }
}

/// <summary>Transfers a message and its projection atomically and recognizes retries after uncertain SQL commits.</summary>
public sealed class SqlStore(IDbContextFactory<MonitorDbContext> factory)
{

    /// <summary>Stores a message with its projection in one SQL transaction, accepting identical retries and rejecting identity conflicts.</summary>
    public async Task StoreAsync(MessageEnvelope message, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var original = await FindExistingAsync(db, message, token);
        if (original is not null)
        {
            Verify(original, message);
            return;
        }

        db.Messages.Add(message);
        if (message.Kind == "context")
        {
            var value = JsonSerializer.Deserialize<MachiningContext>(message.Payload, MessageEnvelope.Json)!;
            db.Contexts.Add(ContextRecord.FromContract(value));
        }
        else
        {
            var value = JsonSerializer.Deserialize<MachiningEvent>(message.Payload, MessageEnvelope.Json)!;
            db.Events.Add(EventRecord.FromContract(value));
        }

        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException exception)when (exception.InnerException is SqlException sql && sql.Number is 2601 or 2627)
        {
            db.ChangeTracker.Clear();
            original = await FindExistingAsync(db, message, token);
            if (original is null)
                throw;
            Verify(original, message);
        }
    }

    /// <summary>Finds a stored message by global ID or by the machine/session/sequence identity shared across contract types.</summary>
    private static Task<MessageEnvelope?> FindExistingAsync(MonitorDbContext db, MessageEnvelope message, CancellationToken token) => db.Messages.AsNoTracking().FirstOrDefaultAsync(x => x.MessageId == message.MessageId || (x.MachineId == message.MachineId && x.DriverSessionId == message.DriverSessionId && x.Sequence == message.Sequence), token);

    /// <summary>Checks immutable identity and payload equivalence, throwing when a retry would overwrite different content.</summary>
    private static void Verify(MessageEnvelope original, MessageEnvelope message)
    {
        if (original.MessageId != message.MessageId || original.Kind != message.Kind || !original.HasEquivalentPayload(message))
            throw new IdentityConflictException();
    }
}
