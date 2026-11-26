using System.Text.Json;
using MachiningMonitor.Service;
using Microsoft.Extensions.Configuration;

namespace MachiningMonitor.Checks;

/// <summary>
/// Verifies first-run service configuration and machine identity creation without inheriting a
/// developer&apos;s saved settings.
/// </summary>
internal static class FreshSettingsChecks
{

    /// <summary>
    /// Loads fresh settings under the supplied temporary root and checks initial identity/configuration
    /// defaults.
    /// </summary>
    public static void Run(string root)
    {
        var originalHome = Environment.GetEnvironmentVariable("MACHININGMONITOR_HOME");
        var fixture = Path.Combine(root, "fresh-settings-v63");
        Directory.CreateDirectory(fixture);
        var legacy = Path.Combine(fixture, "obsolete-development-data");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "must-not-be-imported.txt"), "obsolete");
        var defaults = Path.Combine(fixture, "explicit-settings.json");
        var secrets = Path.Combine(fixture, "secrets.json");
        File.WriteAllText(defaults, JsonSerializer.Serialize(new { ConnectionStrings = new { MachiningMonitor = "explicit-installation-setting" }, Security = new { Clients = Array.Empty<object>() } }));
        File.WriteAllText(secrets, JsonSerializer.Serialize(new { ConnectionStrings = new { MachiningMonitor = "obsolete-development-setting" }, Security = new { Clients = new[] { new { Name = "ObsoleteExample", KeySha256 = "fake-fixture-hash", MachineIds = new[] { "CNC-01" } } } }, Ingestion = new { DataDirectory = legacy } }));
        void Check(bool condition, string label) { if (!condition) throw new Exception("FRESH SETTINGS: " + label); }
        try
        {
            var home = Path.Combine(fixture, "clean-home");
            Environment.SetEnvironmentVariable("MACHININGMONITOR_HOME", home);
            using (var configuration = new ConfigurationManager())
            {
                configuration.AddJsonFile(defaults).AddJsonFile(secrets);
                Check(configuration["Security:Clients:0:MachineIds:0"] == "CNC-01", "old development GUID reproduces the input in the screenshot");
                PersistentSettings.Configure(configuration);
                Check(configuration["Security:Clients:0:Name"] == "InitialAdministrator", "fresh administrator generated instead of old example client");
                Check(!configuration.GetSection("Security:Clients:0:MachineIds").GetChildren().Any(), "fresh machine list is empty");
                Check(configuration["ConnectionStrings:MachiningMonitor"] == "explicit-installation-setting", "explicit installation values preserved");
                Check(configuration["Ingestion:DataDirectory"] == Path.Combine(home, "data"), "fresh data remains inside fresh persistent home");
                Check(!File.Exists(Path.Combine(home, "data", "must-not-be-imported.txt")), "development data is not copied into new installation");
            }
            var persistentFile = Path.Combine(home, "appsettings.Local.json");
            var initial = File.ReadAllBytes(persistentFile);
            var initialKey = File.ReadAllText(Path.Combine(home, "initial-access-key.txt"));
            Check(initialKey.Length == 64, "fresh access key created");
            Check(!File.ReadAllText(persistentFile).Contains("CNC-01"), "obsolete example is not persisted");
            using (var configuration = new ConfigurationManager())
            {
                configuration.AddJsonFile(defaults).AddJsonFile(secrets);
                PersistentSettings.Configure(configuration);
                Check(initial.SequenceEqual(File.ReadAllBytes(persistentFile)), "existing persistent file is not rewritten");
                Check(initialKey == File.ReadAllText(Path.Combine(home, "initial-access-key.txt")), "restart preserves access key");
            }
            var explicitGuid = Guid.NewGuid();
            var explicitSettings = Path.Combine(fixture, "explicit-client.json");
            File.WriteAllText(explicitSettings, JsonSerializer.Serialize(new { Security = new { Clients = new[] { new { Name = "ConfiguredClient", KeySha256 = "fixture", MachineIds = new[] { explicitGuid } } } } }));
            Environment.SetEnvironmentVariable("MACHININGMONITOR_HOME", Path.Combine(fixture, "explicit-home"));
            using (var configuration = new ConfigurationManager())
            {
                configuration.AddJsonFile(explicitSettings).AddJsonFile(secrets);
                PersistentSettings.Configure(configuration);
                Check(configuration["Security:Clients:0:MachineIds:0"] == explicitGuid.ToString(), "explicit GUID client is preserved");
            }
            Console.WriteLine("PASS: 11 fresh-settings checks (obsolete development secrets, clean bootstrap, no legacy data import, restart and explicit installation settings).");
        }
        finally { Environment.SetEnvironmentVariable("MACHININGMONITOR_HOME", originalHome); }
    }
}
