using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MachiningMonitor.Service;
// Machine-specific settings and durable state live outside the deployed solution.
public static class PersistentSettings
{
    public static string Root => Path.GetFullPath(Environment.GetEnvironmentVariable("MACHININGMONITOR_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MachiningMonitor"));

    /// <summary>Loads machine-wide settings independently of the published executable and the Visual Studio working directory.</summary>
    public static void Configure(ConfigurationManager configuration)
    {
        // Preserve the first effective settings once, then make the persistent file authoritative for later starts.
        var directory = new DirectoryInfo(Root);
        if (!directory.Exists)
        {
            if (OperatingSystem.IsWindows())
            {
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(true, false);
                foreach (var sid in new[]
                {
                    WindowsIdentity.GetCurrent().User!,
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
                }

                )
                    security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                FileSystemAclExtensions.Create(directory, security);
            }
            else
                directory.Create();
        }

        var file = Path.Combine(Root, "appsettings.Local.json");
        var data = Path.Combine(Root, "data");
        if (!File.Exists(file))
        {
            // Read the previous effective settings, including development User Secrets.
            // Do not export unrelated environment variables or command-line values.
            var snapshot = new JsonObject();
            foreach (var section in new[]
            {
                "ConnectionStrings",
                "Security",
                "Recording",
                "Ingestion",
                "Kestrel",
                "Logging",
                "AllowedHosts",
                "Urls"
            }

            )
            {
                var value = Read(configuration.GetSection(section));
                if (value is not null)
                    snapshot[section] = value;
            }

            var legacy = Path.GetFullPath(configuration["Ingestion:DataDirectory"] ?? "data", AppContext.BaseDirectory);
            if (!Directory.Exists(data) && Directory.Exists(legacy) && !string.Equals(legacy, data, StringComparison.OrdinalIgnoreCase))
            {
                // Stage the complete durable store, including encryption keys and SQLite WAL files.
                // Stop the service before migrating its persistent directory.
                if ((data + Path.DirectorySeparatorChar).StartsWith(legacy.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The persistent destination cannot be inside the previous data directory. Configure a separate data directory before migration.");
                var staging = Path.Combine(Root, "migration-" + Guid.NewGuid().ToString("N"));
                using var lease = new FileStream(Path.Combine(legacy, "inbox.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                CopyDirectory(legacy, staging);
                Directory.Move(staging, data);
            }

            snapshot["Ingestion"] ??= new JsonObject();
            snapshot["Ingestion"]!["DataDirectory"] = data;
            var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, snapshot.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, file, overwrite: false);
        }

        // After the first migration, old solution-local files and User Secrets must not
        // reintroduce removed clients or override the external configuration.
        configuration.Sources.Clear();
        configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true).AddJsonFile(file, optional: false, reloadOnChange: false).AddEnvironmentVariables();
    }

    /// <summary>Copies a configuration section into JSON while retaining its scalar, array or object structure.</summary>
    private static JsonNode? Read(IConfigurationSection section)
    {
        // Recursion preserves nested settings without exporting unrelated process environment variables.
        var children = section.GetChildren().ToArray();
        if (children.Length == 0)
            return section.Value is null ? null : JsonValue.Create(section.Value);
        if (children.Select((child, index) => child.Key == index.ToString()).All(x => x))
            return new JsonArray(children.Select(Read).ToArray());
        var result = new JsonObject();
        foreach (var child in children)
            result[child.Key] = Read(child);
        return result;
    }

    /// <summary>Copies the durable metadata tree while rejecting filesystem links that could escape the intended source.</summary>
    private static void CopyDirectory(string source, string destination)
    {
        // Treat each directory and file explicitly so the caller can stage data before activating the copied store.
        Directory.CreateDirectory(destination);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A migração não aceita ligações de diretórios. Migre os dados manualmente antes de iniciar o serviço.");
            var target = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo)
                CopyDirectory(entry.FullName, target);
            else if (!entry.Name.Equals("inbox.lock", StringComparison.OrdinalIgnoreCase))
                File.Copy(entry.FullName, target, false);
        }
    }
}
