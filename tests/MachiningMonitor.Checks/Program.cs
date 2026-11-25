// Module: Program.cs
// Runs contract, inbox, real HTTP, and optional isolated SQL integration checks with temporary service processes.
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Checks;

/// <summary>Runs isolated validation, durable queue, real HTTP, and optional SQL Server integration checks.</summary>
internal static partial class Program
{
    private static int assertions;
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly DateTimeOffset At = DateTimeOffset.UtcNow;

    /// <summary>Counts a successful assertion or fails immediately with the scenario description.</summary>
    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException("CHECK FAILED: " + description);
        assertions++;
    }

    /// <summary>Creates a valid typed context fixture with an optional identity or source sequence override.</summary>
    private static MachiningContext Context(long sequence = 1, Guid? id = null) => new()
    {
        ContextId = id ?? Guid.NewGuid(),
        MachineId = Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46"),
        DriverSessionId = Session,
        Sequence = sequence,
        OccurredAtUtc = At,
        ProgramName = "TEST.NC",
        PartMaterial = WorkpieceMaterial.StainlessSteel,
        PartMaterialDesignation = "AISI 316L",
        ToolType = ToolType.EndMill,
        ToolMaterial = ToolMaterial.CementedCarbide,
        Strategy = MachiningStrategy.Roughing,
        ToolCornerRadiusMm = 0.5,
        ToolRemainingUsePercent = 80,
        ToolUsageTimeAtProgramStartMinutes = 125.5,
        StockXYMm = 0.3,
        StockZMm = 0.2,
        IncrementXYMm = 2,
        IncrementZMm = 0.5,
        ExecutionId = "test-cycle",
        ProgramPath = "programs/TEST.NC",
        MachineName = "Machine 01",
        Operator = "operator-1",
        Work = "order-12",
        Part = "part-1",
        Operation = "Milling",
        Tool = "T01",
        ToolTypeDesignation = "Four-flute end mill",
        ToolMaterialDesignation = "Carbide grade",
        ToolHeightMm = 75,
        ToolDiameterMm = 10,
        ToolTeethCount = 4,
        ProgrammedSpindleRpm = 1200,
        SpindleOverridePercent = 90,
        // Suspended: AdjustedSpindleRpm = 1080,
        ProgrammedFeedMmPerMin = 500,
        FeedOverridePercent = 90,
        // Suspended: AdjustedFeedMmPerMin = 450,
        ActualSpindleRpm = 1078,
        ActualFeedMmPerMin = 448,
        SPowerPercent = 58,
        WPowerPercent = 32,
        Notes = new string ('N', 5000)
    };

    /// <summary>Creates an event fixture through JSON serialization, allowing valid or intentionally invalid field combinations.</summary>
    private static MachiningEvent Event(EventOccurrence occurrence, EventCategory category, params (string, object? )[] fields)
    {
        var value = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 7,
            ["eventId"] = Guid.NewGuid(),
            ["machineId"] = "78c7a098-fefd-c793-9861-23dd53362c46",
            ["driverSessionId"] = Session,
            ["sequence"] = 2,
            ["occurredAtUtc"] = At,
            ["executionId"] = "test-cycle",
            ["occurrence"] = occurrence
        };
        foreach (var(name, item)in fields)
            value[name] = item;
        var atomicValue = value
            .Where(pair => pair.Key is not ("schemaVersion" or "eventId" or "machineId" or "driverSessionId" or "sequence" or "occurredAtUtc" or "executionId" or "occurrence"))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        value["value"] = atomicValue;
        value["notes"] = occurrence.ToString();
        return JsonSerializer.Deserialize<MachiningEvent>(JsonSerializer.Serialize(value, MessageEnvelope.Json), MessageEnvelope.Json)!;
    }

    /// <summary>Runs isolated contract, inbox, HTTP, and optional SQL checks and removes only the uniquely named test database.</summary>
    public static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "--client-crash-fixture") { PersistentClientCrashFixture(args[1]); return 0; }
        var root = Path.Combine(Path.GetTempPath(), "MachiningMonitor-Checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            if (args.Contains("--driver-log-only"))
            {
                const string detail = "Gravação automática desativada para esta máquina.";
                Check(DriverSimulator.SimulatorLog.Describe("disabled", detail) == detail, "disabled message is shown once");
                Check(DriverSimulator.SimulatorLog.Describe("disabled", detail + " Consulte a configuração.") == detail + " Consulte a configuração.", "additional diagnostics are preserved");
                var timestamp = new DateTimeOffset(2026,11,25,14,16,39,TimeSpan.Zero);
                var line = DriverSimulator.SimulatorLog.Format(timestamp, "Ligação ao serviço: Connected");
                Check(line.StartsWith("[" + timestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "] "), "local date and time are enclosed in square brackets");
                var receipt = new DriverSimulator.SimulationEventReceipt("events", Guid.NewGuid(), "stored", false, timestamp);
                Check(DriverSimulator.SimulatorLog.EventReceipt("TCP/TLS", receipt) == "Evento aceite pelo serviço.", "receipt log omits IDs and internal status metadata");
                var notification = new DriverSimulator.SimulationNotification { Id = 12, ExecutionId = "internal-execution", State = "completed" };
                Check(DriverSimulator.SimulatorLog.ServiceConfirmation("TCP/TLS", notification) == "Serviço: Gravação concluída.", "service confirmation preserves meaning without internal identifiers");
                var stateReceipt=receipt with { Occurrence=EventOccurrence.MachineStateChanged, Value=JsonSerializer.SerializeToElement(3) };
                Check(DriverSimulator.SimulatorLog.EventReceipt("TCP/TLS",stateReceipt)=="Evento enviado: MachineStateChanged; Value = 3 (Paused).","state event log includes event name, number and enum name");
                Check(DriverSimulator.SimulatorLog.EventValue(EventOccurrence.MachineActivityChanged,JsonSerializer.SerializeToElement(4))=="4 (ToolChange)","activity event log includes number and enum name");
                Check(DriverSimulator.SimulatorLog.EventValue(EventOccurrence.FeedAdjusted,JsonSerializer.SerializeToElement(123.5))=="123.5","numeric event log preserves the chosen value");
                Check(DriverSimulator.SimulatorLog.EventValue(EventOccurrence.ExecutionCompleted,null)=="null","end event logs its actual null value");
                Console.WriteLine("PASS: 9 event log and bracketed timestamp checks.");
                return 0;
            }
            if (args.Contains("--driver-values-only")) {
                void Valid(MachiningMonitor.Contracts.EventOccurrence occurrence,object value) { DriverSimulator.EventValueRules.Validate(occurrence,JsonSerializer.SerializeToElement(value)); Check(true,"valid manual value"); }
                void Invalid(MachiningMonitor.Contracts.EventOccurrence occurrence,object value) { var rejected=false;try{DriverSimulator.EventValueRules.Validate(occurrence,JsonSerializer.SerializeToElement(value));}catch(ArgumentException){rejected=true;}Check(rejected,"invalid manual value rejected"); }
                Valid(EventOccurrence.FeedAdjusted,0);Valid(EventOccurrence.SpindleAdjusted,150);Valid(EventOccurrence.ActualSpindleSpeedChanged,1234.5);Valid(EventOccurrence.MachineStateChanged,3);Valid(EventOccurrence.MachineActivityChanged,4);Valid(EventOccurrence.ToolMeasurement,new{toolHeightMm=42.5});Valid(EventOccurrence.ContextChanged,new{@operator="Operador A"});
                Invalid(EventOccurrence.FeedAdjusted,151);Invalid(EventOccurrence.ActualFeedRateChanged,-1);Invalid(EventOccurrence.MachineStateChanged,99);Invalid(EventOccurrence.ToolMeasurement,new{@operator="A"});Invalid(EventOccurrence.ContextChanged,new{qualityClassification=4});Invalid(EventOccurrence.ExecutionStarted,1);
                Valid(EventOccurrence.ToolMeasurement,new{toolDiameterMm=8,toolCornerRadiusMm=0.5});
                Invalid(EventOccurrence.ToolMeasurement,new{tool="T02"});Invalid(EventOccurrence.ToolMeasurement,new{toolMaterial=1});Invalid(EventOccurrence.ToolMeasurement,new{toolUsageTimeMinutes=10});
                Console.WriteLine($"PASS: {assertions} manual Driver value checks.");return 0;
            }
            if (args.Contains("--simulation-only")) { CheckSimulation(); Console.WriteLine($"PASS: {assertions} simulation assertions."); return 0; }
            if (args.Contains("--persistent-only")) { await CheckPersistentClientAsync(root); Console.WriteLine($"PASS: {assertions} persistent client assertions."); return 0; }
            await CheckPersistentClientAsync(root);
            await CheckSocketsAsync(root, args.FirstOrDefault(x => !x.StartsWith("--", StringComparison.Ordinal)) ?? FindServiceDll());
            if (args.Contains("--sockets-only")) { Console.WriteLine($"PASS: {assertions} socket assertions."); return 0; }
            ValidateContracts();
            FreshSettingsChecks.Run(root);
            await ConfigurationTransferChecks.Run(root, args.FirstOrDefault(x => !x.StartsWith("--", StringComparison.Ordinal)) ?? FindServiceDll());
            if (args.Contains("--transfer-only"))
                return 0;
            await RecordingChecks.Run(root, args.FirstOrDefault(x => !x.StartsWith("--", StringComparison.Ordinal)) ?? FindServiceDll());
            await WebAdministrationChecks.Run(root, args.FirstOrDefault(x => !x.StartsWith("--", StringComparison.Ordinal)) ?? FindServiceDll());
            await DriverSimulatorChecks.Run(root);
            RecentExecutionsChecks.Run(root);
            ExecutionStartChecks.Run(root);
            ValidateMa315ContextCoverage();
            ValidateSqlColumnCoverage();
            await CheckInboxAsync(Path.Combine(root, "inbox"));
            var sql = Environment.GetEnvironmentVariable("MACHININGMONITOR_TEST_SQL");
            var connection = string.IsNullOrWhiteSpace(sql) ? null : new SqlConnectionStringBuilder(sql)
            {
                InitialCatalog = "MachiningMonitor_Test_" + Guid.NewGuid().ToString("N")
            }.ConnectionString;
            try
            {
                if (connection is not null)
                    await CheckSqlAsync(connection);
                await CheckHttpAsync(root, args.FirstOrDefault(x => !x.StartsWith("--", StringComparison.Ordinal)) ?? FindServiceDll(), connection);
            }
            finally
            {
                if (connection is not null)
                {
                    var name = new SqlConnectionStringBuilder(connection).InitialCatalog;
                    if (!name.StartsWith("MachiningMonitor_Test_", StringComparison.Ordinal))
                        throw new InvalidOperationException("Unsafe test database name.");
                    SqlConnection.ClearAllPools();
                    await using var db = new MonitorDbContext(new DbContextOptionsBuilder<MonitorDbContext>().UseSqlServer(connection).Options);
                    await db.Database.EnsureDeletedAsync();
                }
            }

            Console.WriteLine($"PASS: {assertions} assertions. SQL integration: {(connection is null ? "SKIPPED (set MACHININGMONITOR_TEST_SQL)" : "PASSED in isolated test database")}.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            Console.Error.WriteLine("Check artifacts: " + root);
            return 1;
        }
    // Temporary artifacts are retained for diagnostics; only the isolated SQL database is removed.
    }

    /// <summary>Checks occurrence rules, enum values, units, quality sources, and optional tool tooth counts against validation.</summary>
    private static void ValidateContracts()
    {
        Check(ContractValidator.Validate(Context()).Count == 0, "valid typed context");
        Check(ContractValidator.Validate(Event(EventOccurrence.SpindleAdjusted, EventCategory.Adjustment, ("adjustedSpindleRpm", 1080))).Count == 0, "adjusted rpm without percent");
        Check(ContractValidator.Validate(Event(EventOccurrence.FeedAdjusted, EventCategory.Adjustment, ("feedOverridePercent", 90))).Count == 0, "feed percent without adjusted value");
        Check(ContractValidator.Validate(Event(EventOccurrence.SpindleAdjusted, EventCategory.Adjustment)).Count > 0, "missing adjustment value");
        Check(ContractValidator.Validate(Event(EventOccurrence.FeedAdjusted, EventCategory.Adjustment, ("adjustedSpindleRpm", 100))).Count > 0, "reject unrelated adjustment fields");
        Check(ContractValidator.Validate(Event(EventOccurrence.SPowerChanged, EventCategory.Measurement, ("sPowerPercent", 125))).Count == 0, "preserve power above 100%");
        Check(ContractValidator.Validate(Event(EventOccurrence.WPowerChanged, EventCategory.Measurement)).Count > 0, "new W reading required");
        Check(ContractValidator.Validate(Event(EventOccurrence.ActualFeedRateChanged, EventCategory.Measurement, ("actualFeedMmPerMin", 0))).Count == 0, "zero measurement is valid");
        Check(ContractValidator.Validate(Event(EventOccurrence.ActualSpindleSpeedChanged, EventCategory.Adjustment, ("actualSpindleRpm", 100))).Count > 0, "reject mismatched category");
        Check(ContractValidator.Validate(Event(EventOccurrence.QualityClassificationChanged, EventCategory.Quality, ("classification", QualityClassification.Unclassified), ("classificationSource", QualityAssessmentSource.System), ("classifiedAtUtc", At))).Count == 0, "system can clear quality");
        Check(ContractValidator.Validate(Event(EventOccurrence.QualityClassificationChanged, EventCategory.Quality, ("classification", QualityClassification.Acceptable), ("previousClassification", QualityClassification.Acceptable), ("classificationSource", QualityAssessmentSource.LiveOperator), ("classifiedAtUtc", At))).Count > 0, "reject unchanged quality");
        Check(ContractValidator.Validate(Event(EventOccurrence.SPowerChanged, EventCategory.Measurement, ("sPowerPercent", 12), ("occurredAtUtc", At.ToOffset(TimeSpan.FromHours(1))))).Count > 0, "UTC offset validation");
        var missingDesignation = new MachiningContext
        {
            ContextId = Guid.NewGuid(),
            MachineId = Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46"),
            DriverSessionId = Session,
            Sequence = 1,
            OccurredAtUtc = At,
            PartMaterial = WorkpieceMaterial.Other
        };
        Check(ContractValidator.Validate(missingDesignation).ContainsKey("PartMaterialDesignation"), "Other material needs designation");
        var nonFinite = new MachiningContext
        {
            ContextId = Guid.NewGuid(),
            MachineId = Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46"),
            DriverSessionId = Session,
            Sequence = 1,
            OccurredAtUtc = At,
            ActualSpindleRpm = double.NaN
        };
        Check(ContractValidator.Validate(nonFinite).Count > 0, "reject non-finite measurements");
        foreach (var count in new int? []
        {
            null,
            1,
            4,
            0,
            -1
        }

        )
        {
            var toolContext = new MachiningContext
            {
                ContextId = Guid.NewGuid(),
                MachineId = Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46"),
                DriverSessionId = Session,
                Sequence = 1,
                OccurredAtUtc = At,
                ToolTeethCount = count
            };
            Check(ContractValidator.Validate(toolContext).Count == 0 == (count is null or > 0), "tool teeth count validation: " + count);
            var roundTrip = JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(toolContext, MessageEnvelope.Json), MessageEnvelope.Json)!;
            Check(roundTrip.ToolTeethCount == count, "tool teeth count JSON round trip: " + count);
        }
    }

    /// <summary>Checks the external MA context field inventory and validates its units, optional values, and numeric boundaries.</summary>
    private static void ValidateMa315ContextCoverage()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ma315-context-field-map.json");
        using var inventory = JsonDocument.Parse(File.ReadAllText(path));
        var fields = inventory.RootElement.GetProperty("fields");
        Check(fields.EnumerateObject().Count() == 27, "27 source MA context fields inventoried");
        foreach (var field in fields.EnumerateObject())
            foreach (var target in field.Value.EnumerateArray())
                Check(typeof(MachiningContext).GetProperty(target.GetString()!)is not null || MachiningContextCompatibility.IsSuspended(target.GetString()!), "MA context field mapped or temporarily suspended: " + field.Name);
        var sample = Context();
        var json = JsonSerializer.Serialize(sample, MessageEnvelope.Json);
        var restored = JsonSerializer.Deserialize<MachiningContext>(json, MessageEnvelope.Json)!;
        Check(restored.Strategy == MachiningStrategy.Roughing && restored.ToolUsageTimeAtProgramStartMinutes == 125.5, "strategy and minute-based usage survive JSON round trip");
        Check(restored.StockXYMm == 0.3 && restored.StockZMm == 0.2 && restored.IncrementXYMm == 2 && restored.IncrementZMm == 0.5, "stock and increments preserve millimetre values");
        Check(restored.ToolCornerRadiusMm == 0.5 && restored.ToolRemainingUsePercent == 80, "tool corner radius and remaining life survive JSON round trip");
        Check(ContractValidator.Validate(sample).Count == 0, "complete MA context is valid");
        var newNumericFields = new[]
        {
            "ToolCornerRadiusMm",
            "ToolUsageTimeAtProgramStartMinutes",
            "StockXYMm",
            "StockZMm",
            "IncrementXYMm",
            "IncrementZMm"
        };
        foreach (var field in newNumericFields)
        {
            foreach (double? value in new double? []
            {
                null,
                0,
                1.25,
                -1
            }

            )
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, MessageEnvelope.Json)!;
                var key = JsonNamingPolicy.CamelCase.ConvertName(field);
                data[key] = JsonSerializer.SerializeToElement(value);
                var changed = JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(data), MessageEnvelope.Json)!;
                Check(ContractValidator.Validate(changed).ContainsKey(field) == (value < 0), "MA non-negative boundary: " + field + " = " + value);
            }
        }

        foreach (double? value in new double? []
        {
            null,
            0,
            100,
            -1,
            100.1
        }

        )
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, MessageEnvelope.Json)!;
            data["toolRemainingUsePercent"] = JsonSerializer.SerializeToElement(value);
            var changed = JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(data), MessageEnvelope.Json)!;
            Check(ContractValidator.Validate(changed).ContainsKey("ToolRemainingUsePercent") == (value is < 0 or > 100), "remaining tool life bounds");
        }

        var omitted = Context();
        using var legacyJson = JsonDocument.Parse(JsonSerializer.Serialize(omitted, MessageEnvelope.Json));
        var older = legacyJson.RootElement.EnumerateObject().Where(p => p.Name != "strategy" && !newNumericFields.Select(JsonNamingPolicy.CamelCase.ConvertName).Contains(p.Name) && p.Name != "toolRemainingUsePercent").ToDictionary(p => p.Name, p => p.Value.Clone());
        var oldContext = JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(older), MessageEnvelope.Json)!;
        Check(ContractValidator.Validate(oldContext).Count == 0 && oldContext.Strategy is null && oldContext.StockXYMm is null, "older contexts may omit all newly added fields");
    }

    /// <summary>Verifies durable acceptance, concurrent retries, exclusive ownership, capacity, identity conflicts, and restart recovery.</summary>
    private static async Task CheckInboxAsync(string path)
    {
        var options = Options.Create(new IngestionOptions { DataDirectory = path, MaximumPendingMessages = 1 });
        var message = MessageEnvelope.Create(Context(), "checks");
        using (var inbox = new LocalInbox(options))
        {
            var receipts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => inbox.AcceptAsync(message, default)));
            Check(receipts.Count(x => !x.Duplicate) == 1, "concurrent retries accepted exactly once");
            Check(inbox.Pending(10).Count == 1, "one durable pending message");
            try
            {
                using var second = new LocalInbox(options);
                Check(false, "exclusive inbox lease");
            }
            catch (IOException)
            {
                Check(true, "exclusive inbox lease");
            }

            try
            {
                await inbox.AcceptAsync(MessageEnvelope.Create(Context(2), "checks"), default);
                Check(false, "capacity");
            }
            catch (InboxFullException)
            {
                Check(true, "capacity limit");
            }

            try
            {
                await inbox.AcceptAsync(MessageEnvelope.Create(Context(1), "checks"), default);
                Check(false, "sequence conflict");
            }
            catch (IdentityConflictException)
            {
                Check(true, "source sequence conflict");
            }

            try
            {
                await inbox.AcceptAsync(MessageEnvelope.Create(Context(2, message.MessageId), "checks"), default);
                Check(false, "id conflict");
            }
            catch (IdentityConflictException)
            {
                Check(true, "message ID conflict");
            }

            inbox.SetState(message.MessageId, "stored");
            await inbox.AcceptAsync(MessageEnvelope.Create(Context(2), "checks"), default);
        }

        using var reopened = new LocalInbox(options);
        Check(reopened.Find(message.MessageId)?.State == "stored", "delivery status survives restart");
        Check((await reopened.AcceptAsync(message, default)).Duplicate, "deduplication survives restart");
        Check(reopened.Pending(10).Count == 1, "pending message survives restart");
        using var upgradeInbox = new LocalInbox(Options.Create(new IngestionOptions { DataDirectory = path + "-upgrade" }));
        var(legacy, current) = LegacyContextRetry();
        await upgradeInbox.AcceptAsync(legacy, default);
        Check((await upgradeInbox.AcceptAsync(current, default)).Duplicate, "optional field additions preserve local retry identity");
        Check(upgradeInbox.Find(legacy.MessageId)!.Message.Payload == legacy.Payload, "legacy payload is never overwritten on retry");
    }

    /// <summary>Creates an older context payload and its equivalent current serialization with newly added optional fields absent or null.</summary>
    private static (MessageEnvelope Legacy, MessageEnvelope Current) LegacyContextRetry()
    {
        var context = new MachiningContext
        {
            ContextId = Guid.NewGuid(),
            MachineId = Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46"),
            DriverSessionId = Guid.NewGuid(),
            Sequence = 1,
            OccurredAtUtc = At
        };
        var legacy = MessageEnvelope.Create(context, "checks");
        var current = MessageEnvelope.Create(context, "checks");
        var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(legacy.Payload, MessageEnvelope.Json)!;
        foreach (var name in new[]
        {
            "strategy",
            "toolCornerRadiusMm",
            "toolRemainingUsePercent",
            "toolUsageTimeAtProgramStartMinutes",
            "stockXYMm",
            "stockZMm",
            "incrementXYMm",
            "incrementZMm"
        }

        )
            fields.Remove(name);
        legacy.Payload = JsonSerializer.Serialize(fields);
        legacy.PayloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacy.Payload)));
        return (legacy, current);
    }

    /// <summary>Selects the contract-specific fields; shared source metadata is stored in Messages and exposed through read views.</summary>
    private static IEnumerable<System.Reflection.PropertyInfo> SpecificContractProperties(Type type)
    {
        var shared = new[]
        {
            "SchemaVersion",
            "MachineId",
            "DriverSessionId",
            "Sequence",
            "ExecutionId",
            "OccurredAtUtc",
            type == typeof(MachiningContext) ? "ContextId" : "EventId"
        };
        return type.GetProperties().Where(x => !shared.Contains(x.Name));
    }

    /// <summary>Fails if a transport field has no mapped SQL column or its in-memory projection omits its value.</summary>
    private static void ValidateSqlColumnCoverage()
    {
        using var db = new DesignTimeDbContextFactory().CreateDbContext([]);
        foreach (var(contract, entity)in new[]
        {
            (typeof(MachiningContext), typeof(ContextRecord)),
            (typeof(MachiningEvent), typeof(EventRecord))
        }

        )
        {
            foreach (var field in SpecificContractProperties(contract))
                Check(db.Model.FindEntityType(entity)!.FindProperty(field.Name)is not null, "SQL column for " + contract.Name + "." + field.Name);
        }

        Check(db.Model.FindEntityType(typeof(MessageEnvelope))!.FindProperty("SchemaVersion")is not null, "SQL schema version column");
        AssertSqlFields(Context(), ContextRecord.FromContract(Context()));
    }

    /// <summary>Compares every contract-specific value with its stored SQL representation, including nulls, enums, and long text.</summary>
    private static void AssertSqlFields(object contract, object record)
    {
        foreach (var field in SpecificContractProperties(contract.GetType()))
            Check(Equals(field.GetValue(contract), record.GetType().GetProperty(field.Name)!.GetValue(record)), "SQL value: " + field.Name);
    }

    /// <summary>Seeds the original schema, applies internal EF migrations, and checks every restored column and read view.</summary>
    private static async Task CheckSchemaUpgradeAsync(string connection)
    {
        var options = new DbContextOptionsBuilder<MonitorDbContext>().UseSqlServer(connection).Options;
        await using (var initial = new MonitorDbContext(options))
            await initial.GetService<IMigrator>().MigrateAsync("20261103204848_InitialIngestion");
        var context = Context(1000);
        var contextMessage = MessageEnvelope.Create(context, "upgrade-checks");
        var events = new[]
        {
            Event(EventOccurrence.QualityClassificationChanged, EventCategory.Quality, ("sequence", 2001), ("classification", QualityClassification.Unclassified), ("previousClassification", QualityClassification.Good), ("classificationSource", QualityAssessmentSource.RecordingReview), ("classifiedAtUtc", At.AddHours(1)), ("classifiedBy", "reviewer-1"), ("message", new string ('Q', 5000))),
            Event(EventOccurrence.SpindleAdjusted, EventCategory.Adjustment, ("sequence", 2003), ("spindleOverridePercent", 90), ("previousSpindleOverridePercent", 100), ("adjustedSpindleRpm", 1080), ("previousAdjustedSpindleRpm", 1200)),
            Event(EventOccurrence.FeedAdjusted, EventCategory.Adjustment, ("sequence", 2004), ("feedOverridePercent", 90), ("previousFeedOverridePercent", 100), ("adjustedFeedMmPerMin", 450), ("previousAdjustedFeedMmPerMin", 500)),
            Event(EventOccurrence.ActualSpindleSpeedChanged, EventCategory.Measurement, ("sequence", 2005), ("actualSpindleRpm", 1078), ("previousActualSpindleRpm", 1198)),
            Event(EventOccurrence.ActualFeedRateChanged, EventCategory.Measurement, ("sequence", 2006), ("actualFeedMmPerMin", 448), ("previousActualFeedMmPerMin", 498)),
            Event(EventOccurrence.SPowerChanged, EventCategory.Measurement, ("sequence", 2007), ("sPowerPercent", 125), ("previousSPowerPercent", 100)),
            Event(EventOccurrence.WPowerChanged, EventCategory.Measurement, ("sequence", 2008), ("wPowerPercent", 32), ("previousWPowerPercent", 0)),
            Event(EventOccurrence.AlarmRaised, EventCategory.Alarm, ("sequence", 2009), ("code", "ALARM-1"), ("message", "Test alarm"))
        };
        await using (var sql = new SqlConnection(connection))
        {
            await sql.OpenAsync();
            await SeedLegacyMessageAsync(sql, contextMessage, ContextRecord.FromContract(context));
            foreach (var item in events)
            {
                Check(ContractValidator.Validate(item).Count == 0, "valid upgrade fixture: " + item.Occurrence);
                await SeedLegacyMessageAsync(sql, MessageEnvelope.Create(item, "upgrade-checks"), EventRecord.FromContract(item));
            }
        }

        await using (var upgrade = new MonitorDbContext(options))
            await upgrade.Database.MigrateAsync();
        await using var db = new MonitorDbContext(options);
        AssertSqlFields(context, await db.Contexts.AsNoTracking().SingleAsync(x => x.MessageId == context.ContextId));
        Check((await db.Messages.SingleAsync(x => x.MessageId == context.ContextId)).Payload == contextMessage.Payload, "upgrade preserves original JSON");
        foreach (var item in events)
            AssertSqlFields(item, await db.Events.AsNoTracking().SingleAsync(x => x.MessageId == item.EventId));
        await using (var sql = new SqlConnection(connection))
        {
            await sql.OpenAsync();
            await AssertViewFieldsAsync(sql, context);
            await AssertViewFieldsAsync(sql, events[0]);
        }

        var count = await db.Messages.CountAsync();
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        Check(await db.Messages.CountAsync() == count, "internal EF migrations are safely repeatable without deleting data");
        Check(!(await db.Database.GetPendingMigrationsAsync()).Any(), "SQL script records all EF migrations");
    }

    /// <summary>Inserts a committed message using only the columns present in the original deployed schema.</summary>
    private static async Task SeedLegacyMessageAsync(SqlConnection connection, MessageEnvelope message, object projection)
    {
        var messageColumns = new[]
        {
            "MessageId",
            "Kind",
            "MachineId",
            "DriverSessionId",
            "Sequence",
            "ExecutionId",
            "OccurredAtUtc",
            "ReceivedAtUtc",
            "ClientName",
            "PayloadHash",
            "Payload"
        };
        var rowColumns = projection is ContextRecord ? new[]
        {
            "MessageId",
            "ProgramName",
            "Part",
            "Tool",
            "PartMaterial",
            "ToolType",
            "ToolMaterial"
        }

        : new[]
        {
            "MessageId",
            "ContextId",
            "Category",
            "Occurrence",
            "State",
            "Classification",
            "ClassificationSource",
            "ActualSpindleRpm",
            "ActualFeedMmPerMin",
            "SPowerPercent",
            "WPowerPercent"
        };
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        foreach (var(prefix, value, columns)in new[]
        {
            ("m", (object)message, messageColumns),
            ("r", projection, rowColumns)
        }

        )
        {
            foreach (var name in columns)
            {
                var cell = value.GetType().GetProperty(name)!.GetValue(value);
                command.Parameters.AddWithValue("@" + prefix + name, cell is Enum enumeration ? Convert.ToInt32(enumeration) : cell ?? DBNull.Value);
            }
        }

        var table = projection is ContextRecord ? "Contexts" : "Events";
        command.CommandText = $"INSERT INTO ma.Messages ({string.Join(',', messageColumns.Select(x => $"[{x}]"))}) VALUES ({string.Join(',', messageColumns.Select(x => "@m" + x))});" + $"INSERT INTO ma.[{table}] ({string.Join(',', rowColumns.Select(x => $"[{x}]"))}) VALUES ({string.Join(',', rowColumns.Select(x => "@r" + x))});";
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }

    /// <summary>Executes the exact delivered SQL script in SSMS-compatible GO batches on an isolated test database.</summary>
    private static async Task RunSqlScriptAsync(string connection, string name)
    {
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "SqlScripts", name));
        await using var sql = new SqlConnection(connection);
        await sql.OpenAsync();
        foreach (var batch in Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(batch))
                continue;
            using var command = new SqlCommand(batch, sql)
            {
                CommandTimeout = 60
            };
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Checks that a read view exposes every contract field, including shared metadata, under its original name and value.</summary>
    private static async Task AssertViewFieldsAsync(SqlConnection connection, object contract)
    {
        var context = contract is MachiningContext;
        var view = context ? "ContextDetails" : "EventDetails";
        var idField = context ? "ContextId" : "EventId";
        using var command = new SqlCommand($"SELECT * FROM ma.[{view}] WHERE [{idField}]=@id", connection);
        command.Parameters.AddWithValue("@id", contract.GetType().GetProperty(idField)!.GetValue(contract)!);
        await using var reader = await command.ExecuteReaderAsync();
        Check(await reader.ReadAsync(), "complete SQL read view row");
        foreach (var field in contract.GetType().GetProperties())
        {
            var expected = field.GetValue(contract);
            if (expected is Enum enumeration)
                expected = Convert.ToInt32(enumeration);
            var actual = reader[field.Name];
            if (actual == DBNull.Value)
                actual = null;
            Check(Equals(actual, expected), "read view field: " + field.Name);
        }
    }

    /// <summary>Applies the single creation script to an empty database and verifies its complete schema and protection against re-execution.</summary>
    private static async Task CheckFreshSqlScriptAsync(string connection)
    {
        var fresh = new SqlConnectionStringBuilder(connection);
        fresh.InitialCatalog += "_Fresh";
        if (!Regex.IsMatch(fresh.InitialCatalog, @"^MachiningMonitor_Test_[a-zA-Z0-9_]+$"))
            throw new InvalidOperationException("Unsafe database name.");
        var master = new SqlConnectionStringBuilder(connection)
        {
            InitialCatalog = "master"
        };
        await using (var sql = new SqlConnection(master.ConnectionString))
        {
            await sql.OpenAsync();
            using var command = new SqlCommand($"CREATE DATABASE [{fresh.InitialCatalog}]", sql);
            await command.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<MonitorDbContext>().UseSqlServer(fresh.ConnectionString).Options;
        try
        {
            await RunSqlScriptAsync(fresh.ConnectionString, "001_CreateMachiningMonitor.sql");
            await using var db = new MonitorDbContext(options);
            Check(await db.Contexts.CountAsync() == 0 && await db.Events.CountAsync() == 0, "fresh complete SQL schema");
            Check(!(await db.Database.GetPendingMigrationsAsync()).Any(), "fresh script includes every migration");
            var factory = new TestFactory(options);
            var context = Context();
            await new SqlStore(factory).StoreAsync(MessageEnvelope.Create(context, "fresh-checks"), default);
            AssertSqlFields(context, await db.Contexts.SingleAsync());
            await using var sql = new SqlConnection(fresh.ConnectionString);
            await sql.OpenAsync();
            await AssertViewFieldsAsync(sql, context);
            try
            {
                await RunSqlScriptAsync(fresh.ConnectionString, "001_CreateMachiningMonitor.sql");
                Check(false, "creation requires an empty database");
            }
            catch (SqlException exception)when (exception.Number == 50000)
            {
                Check(true, "creation script rejects a populated database before modifying it");
            }

            Check(await db.Messages.CountAsync() == 1, "re-execution preserves existing data");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var cleanup = new MonitorDbContext(options);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>Applies migrations in the isolated database and checks atomic projections, complete payloads, and SQL deduplication.</summary>
    private static async Task CheckSqlAsync(string connection)
    {
        await CheckSchemaUpgradeAsync(connection);
        await CheckFreshSqlScriptAsync(connection);
        var options = new DbContextOptionsBuilder<MonitorDbContext>().UseSqlServer(connection).Options;
        await using (var db = new MonitorDbContext(options))
            await db.Database.MigrateAsync();
        await using var baseline = new MonitorDbContext(options);
        var originalMessageCount = await baseline.Messages.CountAsync();
        var originalContextCount = await baseline.Contexts.CountAsync();
        var originalEventCount = await baseline.Events.CountAsync();
        var factory = new TestFactory(options);
        var store = new SqlStore(factory);
        var context = MessageEnvelope.Create(Context(), "checks");
        await store.StoreAsync(context, default);
        await store.StoreAsync(context, default);
        var item = MessageEnvelope.Create(Event(EventOccurrence.SPowerChanged, EventCategory.Measurement, ("sPowerPercent", 125)), "checks");
        await store.StoreAsync(item, default);
        await using var verify = new MonitorDbContext(options);
        Check(await verify.Messages.CountAsync() == originalMessageCount + 2, "SQL retry does not duplicate messages");
        Check(await verify.Contexts.CountAsync() == originalContextCount + 1 && await verify.Events.CountAsync() == originalEventCount + 1, "atomic SQL projections");
        Check((await verify.Events.SingleAsync(x => x.MessageId == item.MessageId)).SPowerPercent == 125, "SQL preserves power measurement");
        Check((await verify.Messages.SingleAsync(x => x.MessageId == context.MessageId)).Payload == context.Payload, "full context payload preserved");
        AssertSqlFields(JsonSerializer.Deserialize<MachiningContext>(context.Payload, MessageEnvelope.Json)!, await verify.Contexts.AsNoTracking().SingleAsync(x => x.MessageId == context.MessageId));
        try
        {
            await store.StoreAsync(MessageEnvelope.Create(Context(), "checks"), default);
            Check(false, "SQL sequence conflict");
        }
        catch (IdentityConflictException)
        {
            Check(true, "SQL identity conflict");
        }

        var(legacy, current) = LegacyContextRetry();
        await store.StoreAsync(legacy, default);
        await store.StoreAsync(current, default);
        Check(await verify.Messages.CountAsync(x => x.MessageId == legacy.MessageId) == 1, "optional field additions preserve SQL retry identity");
        Check((await verify.Messages.AsNoTracking().SingleAsync(x => x.MessageId == legacy.MessageId)).Payload == legacy.Payload, "SQL retains the original legacy context payload");
    }

    /// <summary>Exercises real HTTP authentication, validation, receipts, outage acceptance, process restart, and optional SQL recovery.</summary>
    private static async Task CheckHttpAsync(string root, string dll, string? sql)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var otherKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var data = Path.Combine(root, "http-inbox");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var http = new HttpClient
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            Timeout = TimeSpan.FromSeconds(20)
        };
        var queued = MessageEnvelope.Create(Context(11), "checks");
        using (var process = StartService(dll, data, port, key, otherKey, ""))
        {
            try
            {
                await WaitForService(http, process);
                using (var noKey = await http.GetAsync("/api/v6/messages/" + queued.MessageId))
                    Check(noKey.StatusCode == HttpStatusCode.Unauthorized, "HTTP authentication");
                http.DefaultRequestHeaders.Add("X-Api-Key", key);
                using (var response = await http.PostAsync("/api/v6/contexts", Body(queued.Payload)))
                    Check(response.StatusCode == HttpStatusCode.Accepted, "HTTP acknowledges local persistence during SQL outage");
                using (var response = await http.PostAsync("/api/v6/contexts", Body(queued.Payload)))
                    Check(response.StatusCode == HttpStatusCode.Accepted && (await response.Content.ReadAsStringAsync()).Contains("\"duplicate\":true", StringComparison.Ordinal), "HTTP duplicate acknowledgment");
                var conflict = MessageEnvelope.Create(Context(12, queued.MessageId), "checks");
                using (var response = await http.PostAsync("/api/v6/contexts", Body(conflict.Payload)))
                    Check(response.StatusCode == HttpStatusCode.Conflict, "HTTP conflicting ID");
                using (var response = await http.PostAsync("/api/v6/events", Body("{}")))
                    Check(response.StatusCode == HttpStatusCode.BadRequest, "HTTP missing required fields");
                using (var response = await http.PostAsync("/api/v6/contexts", Body(queued.Payload.TrimEnd('}') + ",\"misspelledField\":1}")))
                    Check(response.StatusCode == HttpStatusCode.BadRequest, "HTTP rejects unknown properties");
                var systemEvent = Event(EventOccurrence.QualityClassificationChanged, EventCategory.Quality, ("sequence", 13), ("classification", QualityClassification.Acceptable), ("classificationSource", QualityAssessmentSource.System), ("classifiedAtUtc", At));
                using (var response = await http.PostAsJsonAsync("/api/v6/events", systemEvent, MessageEnvelope.Json))
                    Check(response.StatusCode == HttpStatusCode.Forbidden, "quality source authorization");
                var wrongMachine = queued.Payload.Replace("78c7a098-fefd-c793-9861-23dd53362c46", "edca5c4b-a479-2486-8d92-2d6b5ae79817", StringComparison.Ordinal);
                using (var response = await http.PostAsync("/api/v6/contexts", Body(wrongMachine)))
                    Check(response.StatusCode == HttpStatusCode.Forbidden, "machine authorization");
                using (var response = await http.GetAsync("/openapi/v1.json"))
                    Check(response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync()).Contains("/api/v6/events", StringComparison.Ordinal), "OpenAPI generation");
                using (var response = await http.GetAsync("/docs"))
                    Check(response.IsSuccessStatusCode, "interactive development documentation");
                using (var response = await http.GetAsync("/health/ready"))
                    Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, "SQL outage is visible in readiness");
                http.DefaultRequestHeaders.Remove("X-Api-Key");
                http.DefaultRequestHeaders.Add("X-Api-Key", otherKey);
                using (var response = await http.GetAsync("/api/v6/messages/" + queued.MessageId))
                    Check(response.StatusCode == HttpStatusCode.NotFound, "receipt isolation by machine");
                var authorizedAi = Event(EventOccurrence.QualityClassificationChanged, EventCategory.Quality, ("machineId", "edca5c4b-a479-2486-8d92-2d6b5ae79817"), ("sequence", 14), ("classification", QualityClassification.VeryPoor), ("classificationSource", QualityAssessmentSource.System), ("classifiedAtUtc", At));
                using (var response = await http.PostAsJsonAsync("/api/v6/events", authorizedAi, MessageEnvelope.Json))
                    Check(response.StatusCode == HttpStatusCode.Accepted, "authorized AI classification event");
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }

        http.DefaultRequestHeaders.Remove("X-Api-Key");
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        using (var process = StartService(dll, data, port, key, otherKey, sql ?? ""))
        {
            try
            {
                await WaitForService(http, process);
                using (var response = await http.GetAsync("/api/v6/messages/" + queued.MessageId))
                    Check(response.IsSuccessStatusCode, "HTTP receipt survives process termination");
                if (sql is not null)
                {
                    var delivered = false;
                    for (var i = 0; i < 60; i++)
                    {
                        var receipt = await http.GetFromJsonAsync<JsonElement>("/api/v6/messages/" + queued.MessageId);
                        if (receipt.GetProperty("status").GetString() == "stored")
                        {
                            delivered = true;
                            break;
                        }

                        await Task.Delay(500);
                    }

                    Check(delivered, "automatic SQL delivery after restart and reconnection");
                    using var response = await http.PostAsync("/api/v6/contexts", Body(queued.Payload));
                    Check(response.StatusCode == HttpStatusCode.OK, "stored retry returns HTTP 200");
                    await using var verify = new MonitorDbContext(new DbContextOptionsBuilder<MonitorDbContext>().UseSqlServer(sql).Options);
                    Check(await verify.Messages.CountAsync(x => x.MessageId == queued.MessageId) == 1, "exactly one SQL message after reconnect");
                }
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    /// <summary>Creates a UTF-8 JSON request body without altering the supplied test payload.</summary>
    private static StringContent Body(string text) => new(text, Encoding.UTF8, "application/json");

    /// <summary>Starts a hidden, isolated development service with temporary machine scopes, keys, inbox, port, and diagnostic logs.</summary>
    private static Process StartService(string dll, string data, int port, string key, string otherKey, string sql, int tcpPort = 0, string? certificatePath = null)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add(dll);
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        info.Environment["DOTNET_ENVIRONMENT"] = "Development";
        info.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        info.Environment["ConnectionStrings__MachiningMonitor"] = sql;
        info.Environment["Ingestion__DataDirectory"] = data;
        Directory.CreateDirectory(data + "-settings");
        info.Environment["MACHININGMONITOR_HOME"] = data + "-settings";
        info.Environment["Ingestion__DeliveryIntervalSeconds"] = "1";
        foreach (var(index, name, apiKey, machine, source)in new[]
        {
            (0, "checks", key, "78c7a098-fefd-c793-9861-23dd53362c46", "LiveOperator"),
            (1, "ai-checks", otherKey, "edca5c4b-a479-2486-8d92-2d6b5ae79817", "System")
        }

        )
        {
            var prefix = $"Security__Clients__{index}__";
            info.Environment[prefix + "Name"] = name;
            info.Environment[prefix + "KeySha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)));
            info.Environment[prefix + "MachineIds__0"] = machine;
            info.Environment[prefix + "QualitySources__0"] = source;
        }

        if (tcpPort > 0)
        {
            info.Environment["DriverSocket__Enabled"] = "true";
            info.Environment["DriverSocket__ListenAddress"] = "127.0.0.1";
            info.Environment["DriverSocket__Port"] = tcpPort.ToString();
            info.Environment["DriverSocket__CertificatePath"] = certificatePath;
            info.Environment["Security__Clients__0__CanConfigureRecording"] = "true";
        }
        var process = Process.Start(info)!;
        var logs = new StringBuilder();
        var logPath = data + ".log";
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                lock (logs)
                    File.AppendAllText(logPath, e.Data + Environment.NewLine);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                lock (logs)
                    File.AppendAllText(logPath, e.Data + Environment.NewLine);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>Waits for HTTP liveness, failing if the child exits or the startup deadline expires.</summary>
    private static async Task WaitForService(HttpClient http, Process process)
    {
        for (var i = 0; i < 100; i++)
        {
            if (process.HasExited)
                throw new InvalidOperationException("Service exited before HTTP startup.");
            try
            {
                using var response = await http.GetAsync("/health/live");
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Service HTTP startup timed out.");
    }

    /// <summary>Finds the built Debug service assembly by walking upward from the current solution directory.</summary>
    private static string FindServiceDll()
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null)
        {
            var path = Path.Combine(directory.FullName, "service", "MachiningMonitor.Service", "bin", "Debug", "net10.0", "MachiningMonitor.Service.dll");
            if (File.Exists(path))
                return path;
            directory = directory.Parent;
        }

        throw new FileNotFoundException("Build the service and pass its DLL path as the first argument.");
    }

    /// <summary>Supplies independent SQL contexts using the isolated test database options.</summary>
    private sealed class TestFactory(DbContextOptions<MonitorDbContext> options) : IDbContextFactory<MonitorDbContext>
    {

        /// <summary>Creates a fresh SQL context so each storage operation has its own change tracker and connection lifetime.</summary>
        public MonitorDbContext CreateDbContext() => new(options);
    }
}
