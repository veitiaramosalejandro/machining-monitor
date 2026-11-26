using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace MachiningMonitor.Service;
// Fail before processing legacy name-based data. Migration is an explicit, copy-based operation.

/// <summary>
/// Migrates persisted legacy machine identifiers to permanent GUID identities before normal service
/// processing.
/// </summary>
internal static class MachineIdentityUpgrade
{

    /// <summary>Rejects empty or legacy name-based machine identifiers before workers can process persistent data.</summary>
    public static void Validate(IConfiguration configuration)
    {
        // Validate configured client grants and the saved administration state before accepting new CNC events.
        // Summary: Rejects a missing, empty or legacy machine identifier before startup uses its stored data.
        void RequireGuid(string? value)
        {
            if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
                throw new InvalidOperationException("Legacy or invalid MachineId found. Use the archived migration package on an offline copy before starting the application. See docs/MIGRATION.txt.");
        }

        foreach (var client in configuration.GetSection("Security:Clients").GetChildren())
            foreach (var machine in client.GetSection("MachineIds").GetChildren())
                RequireGuid(machine.Value);
        var statePath = Path.Combine(PersistentSettings.Root, "web-administration.json");
        if (File.Exists(statePath))
        {
            var state = JsonNode.Parse(File.ReadAllText(statePath))!;
            if (state["Machines"] is JsonArray machines)
                foreach (var machine in machines)
                    RequireGuid(machine!["Id"]?.GetValue<string>());
            if (state["DeletedMachines"] is JsonArray deleted)
                foreach (var machine in deleted)
                    RequireGuid(machine?.GetValue<string>());
        }

        var data = Path.GetFullPath(configuration["Ingestion:DataDirectory"] ?? Path.Combine(PersistentSettings.Root, "data"), AppContext.BaseDirectory);
        foreach (var(file, table, column)in new[]
        {
            ("inbox.db", "Inbox", "MachineId"),
            ("recordings.db", "Executions", "Machine")
        }

        )
        {
            var path = Path.Combine(data, file);
            if (!File.Exists(path))
                continue;
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT DISTINCT {column} FROM {table}";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var text = reader.GetString(0);
                RequireGuid(text);
                if (text != Guid.Parse(text).ToString("D"))
                    throw new InvalidOperationException("Stored MachineId is not canonical. Use the v50 copy migration before starting the service.");
            }
        }
    }
}
