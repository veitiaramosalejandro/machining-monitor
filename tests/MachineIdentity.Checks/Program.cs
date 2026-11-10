using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Persistence;
using MachiningMonitor.Service.Recording;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;

// Summary: Stops this isolated test scenario when its expected behavior is not observed.
void Check(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

// The migration executable is archived separately and must be supplied explicitly.
if (args.Length != 1 || !File.Exists(args[0]))
    throw new ArgumentException("Supply the path to the archived MachineIdMigration.dll.");
var root = Path.Combine(Path.GetTempPath(), "MachiningMonitor-v50-" + Guid.NewGuid().ToString("N"));
var oldHome = Path.Combine(root, "old");
var newHome = Path.Combine(root, "new");
var data = Path.Combine(oldHome, "data");
Directory.CreateDirectory(data);
var id = Guid.NewGuid();
const string old = "CNC-OLD";
var context = new MachiningContext
{
    MachineId = id,
    MachineName = "Original CNC",
    ContextId = Guid.NewGuid(),
    DriverSessionId = Guid.NewGuid(),
    Sequence = 1,
    OccurredAtUtc = DateTimeOffset.UtcNow,
    ExecutionId = "program-1",
    ProgramName = "PART.NC"
};
var envelope = MessageEnvelope.Create(context, "test");
var options = Options.Create(new IngestionOptions { DataDirectory = data });
using (var inbox = new LocalInbox(options))
    await inbox.AcceptAsync(envelope, default);
var journal = new RecordingJournal(options);
journal.SaveContext(context);
journal.SaveMessage(envelope, "program-1");
journal.Save(new() { MachineId = id, MachineName = "Original CNC", ExecutionId = "program-1", State = "completed" });
// Build realistic legacy rows with name-based IDs, including the JSON nested inside RecordingMessages.
foreach (var file in new[]
{
    "inbox.db",
    "recordings.db"
}

)
{
    using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(data, file) }.ToString());
    db.Open();
    using var q = db.CreateCommand();
    q.CommandText = file == "inbox.db" ? "UPDATE Inbox SET MachineId=$old,Payload=replace(Payload,$guid,$old)" : "UPDATE Executions SET Machine=$old,Payload=replace(Payload,$guid,$old); UPDATE Contexts SET Machine=$old,Payload=replace(Payload,$guid,$old); UPDATE RecordingMessages SET Machine=$old,Payload=replace(Payload,$guid,$old); UPDATE RecordingNotifications SET Machine=$old;";
    q.Parameters.AddWithValue("$old", old);
    q.Parameters.AddWithValue("$guid", id.ToString("D"));
    q.ExecuteNonQuery();
}

var keyFolder = new DirectoryInfo(Path.Combine(data, "keys"));
var provider = DataProtectionProvider.Create(keyFolder, b => b.SetApplicationName("MachiningMonitor"));
const string key = "test-driver-key-value-retained-during-migration";
var encrypted = provider.CreateProtector("MachiningMonitor.DriverKeys.v1", old).Protect(key);
File.WriteAllText(Path.Combine(oldHome, "web-administration.json"), JsonSerializer.Serialize(new { Machines = new[] { new { Id = old, Owner = "admin", DriverName = "driver", KeySha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))), ProtectedDriverKey = encrypted } }, DeletedMachines = Array.Empty<string>() }));
File.WriteAllText(Path.Combine(oldHome, "appsettings.Local.json"), JsonSerializer.Serialize(new { Security = new { Clients = new[] { new { Name = "admin", MachineIds = new[] { old } } } }, Ingestion = new { DataDirectory = data } }));
var configDir = Path.Combine(data, "recording-config");
Directory.CreateDirectory(configDir);
File.WriteAllText(Path.Combine(configDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(old))) + ".json"), "{\"MachineName\":\"Original CNC\",\"Mode\":\"AUDIO\"}");
var mapPath = Path.Combine(root, "map.json");
File.WriteAllText(mapPath, JsonSerializer.Serialize(new[] { new { OldMachineId = old, MachineId = id, MachineName = "SolidSET CNC" } }));
SqliteConnection.ClearAllPools();
var sourceHash = SHA256.HashData(File.ReadAllBytes(Path.Combine(data, "inbox.db")));
var migrationDll = Path.GetFullPath(args[0]);
var info = new ProcessStartInfo("dotnet")
{
    UseShellExecute = false,
    RedirectStandardOutput = true,
    RedirectStandardError = true
};
foreach (var arg in new[]
{
    migrationDll,
    oldHome,
    newHome,
    mapPath
}

)
    info.ArgumentList.Add(arg);
using (var process = Process.Start(info)!)
{
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    Check(process.ExitCode == 0, (await output) + (await error));
}

Check(sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(data, "inbox.db")))), "Migration changed original inbox");
Check(File.Exists(Path.Combine(newHome, "MIGRATION_COMPLETE.txt")), "Missing completion marker");
using (var inbox = new LocalInbox(Options.Create(new IngestionOptions { DataDirectory = Path.Combine(newHome, "data") })))
    Check(inbox.Find(envelope.MessageId)!.Message.MachineId == id, "Inbox identity lost");
var migratedJournal = new RecordingJournal(Options.Create(new IngestionOptions { DataDirectory = Path.Combine(newHome, "data") }));
Check(migratedJournal.Find(id, "program-1")!.MachineId == id, "Journal identity lost");
Check(migratedJournal.Notifications(id, "program-1", 0, 100).Count > 0, "GUID notification query lost history");
Check(migratedJournal.Messages(id, "program-1").Single().MachineId == id, "Nested envelope identity lost");
Check(JsonSerializer.Deserialize<MachiningContext>(migratedJournal.Messages(id, "program-1").Single().Payload, MessageEnvelope.Json)!.MachineId == id, "Nested context identity lost");
var migratedProvider = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(newHome, "data", "keys")), b => b.SetApplicationName("MachiningMonitor"));
var state = JsonNode.Parse(File.ReadAllText(Path.Combine(newHome, "web-administration.json")))!;
Check(migratedProvider.CreateProtector("MachiningMonitor.DriverKeys.v1", id.ToString("D")).Unprotect(state["Machines"]![0]!["ProtectedDriverKey"]!.GetValue<string>()) == key, "Driver key not preserved");
var store = new RecordingConfigurationStore(Options.Create(new IngestionOptions { DataDirectory = Path.Combine(newHome, "data") }), migratedProvider);
Check(store.Read(id).MachineName == "SolidSET CNC", "Renamed configuration file not readable");
using var modelDb = new MonitorDbContext(new DbContextOptionsBuilder<MonitorDbContext>().UseSqlServer("Server=unused;Database=unused;Integrated Security=true;TrustServerCertificate=true").Options);
Check(!modelDb.Database.HasPendingModelChanges(), "EF snapshot differs from current model");
Check(modelDb.Model.FindEntityType(typeof(MessageEnvelope))!.FindProperty("MachineId")!.ClrType == typeof(Guid), "SQL machine identity is not Guid");
var sql = modelDb.GetService<IMigrator>().GenerateScript();
Check(sql.Contains("20261109120000_MachineGuid") && sql.Contains("uniqueidentifier"), "Migration script missing");
Console.WriteLine("PASS: copied legacy migration, original preservation, GUID inbox/journal/nested payloads, protected Driver key, configuration name, SQL model/snapshot/script, Driver integration compilation.");
// Also verify automatic allocation, rather than only a supplied SolidSET identity.
var automaticHome = Path.Combine(root, "automatic");
var automaticInfo = new ProcessStartInfo("dotnet")
{
    UseShellExecute = false,
    RedirectStandardOutput = true,
    RedirectStandardError = true
};
foreach (var arg in new[]
{
    migrationDll,
    oldHome,
    automaticHome
}

)
    automaticInfo.ArgumentList.Add(arg);
using (var process = Process.Start(automaticInfo)!)
{
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    Check(process.ExitCode == 0, (await output) + (await error));
}

var allocated = JsonNode.Parse(File.ReadAllText(Path.Combine(automaticHome, "machine-id-map.json")))!.AsArray();
Check(allocated.Count == 1 && Guid.Parse(allocated[0]!["MachineId"]!.GetValue<string>()) != Guid.Empty, "Automatic identity allocation failed");
Console.WriteLine("PASS: automatic non-empty GUID allocation for a legacy machine.");
await DriverFlowChecks.Run();
