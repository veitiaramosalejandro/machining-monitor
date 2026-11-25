using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Recording;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Checks;

/// <summary>Exercises fresh setup and portable machine transfer through isolated real HTTP services.</summary>
internal static class ConfigurationTransferChecks
{
    private static int count;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Fails the scenario with a specific behavior label or counts its successful assertion.</summary>
    private static void Check(bool condition, string label)
    {
        if (!condition)
            throw new InvalidOperationException("TRANSFER CHECK: " + label);
        count++;
    }

    /// <summary>Allocates a loopback listener port for one isolated host.</summary>
    private static int Port()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Creates child process settings without inheriting real persistent data or exposing the initial key in logs.</summary>
    private static ProcessStartInfo Host(string dll, string home, int port)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add(dll);
        info.Environment["MACHININGMONITOR_HOME"] = home;
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        info.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:" + port;
        return info;
    }

    /// <summary>Waits for the child host and obtains its newly generated administrator key from the local fixture only.</summary>
    private static async Task<HttpClient> Client(Process process, string home, int port)
    {
        var client = new HttpClient
        {
            BaseAddress = new Uri("http://127.0.0.1:" + port),
            Timeout = TimeSpan.FromSeconds(10)
        };
        for (var i = 0; i < 100; i++)
        {
            if (process.HasExited)
                throw new Exception("Fresh service exited before health was available.");
            try
            {
                if ((await client.GetAsync("/health/live")).IsSuccessStatusCode)
                    break;
            }
            catch (HttpRequestException)
            {
            }

            await Task.Delay(100);
        }

        Check((await client.GetAsync("/health/live")).IsSuccessStatusCode, "fresh service starts without ProgramData");
        var key = await File.ReadAllTextAsync(Path.Combine(home, "initial-access-key.txt"));
        Check(key.Length == 64, "fresh administrator key exists");
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return client;
    }

    /// <summary>Verifies transfer, authorization, key rotation, conflict handling, secret removal and failed-commit recovery.</summary>
    public static async Task Run(string root, string dll)
    {
        var directory = Path.Combine(root, "portable-configuration");
        Directory.CreateDirectory(directory);
        var sourceHome = Path.Combine(directory, "source");
        var destinationHome = Path.Combine(directory, "destination");
        var sourcePort = Port();
        var destinationPort = Port();
        var prepare = Host(dll, sourceHome, sourcePort);
        prepare.ArgumentList.Add("--prepare-local-data");
        using (var process = Process.Start(prepare)!)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                throw new InvalidOperationException("Fresh preparation failed: " + await error);
            Check(process.ExitCode == 0, "installer can prepare fresh data without starting capture");
            var key = await File.ReadAllTextAsync(Path.Combine(sourceHome, "initial-access-key.txt"));
            Check(!(await output).Contains(key) && !(await error).Contains(key), "bootstrap key is not logged");
            Check(!Directory.Exists(Path.Combine(sourceHome, "data", "keys")), "preparation does not bind DPAPI to installer identity");
        }

        // Production has no Visual Studio User Secrets: start directly with no persistent directory, then reuse its local state for HTTP fixture calls.
        var freshHost = Host(dll, destinationHome, destinationPort);
        freshHost.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        freshHost.Environment["DOTNET_ENVIRONMENT"] = "Production";
        using (var fresh = Process.Start(freshHost)!)
        {
            var output = fresh.StandardOutput.ReadToEndAsync();
            var error = fresh.StandardError.ReadToEndAsync();
            try
            {
                using var health = await Client(fresh, destinationHome, destinationPort);
            }
            finally
            {
                if (!fresh.HasExited)
                {
                    fresh.Kill(true);
                    await fresh.WaitForExitAsync();
                }
            }

            var key = File.ReadAllText(Path.Combine(destinationHome, "initial-access-key.txt"));
            Check(!(await output).Contains(key) && !(await error).Contains(key), "fresh service does not log its initial key");
        }

        using var source = Process.Start(Host(dll, sourceHome, sourcePort))!;
        using var destination = Process.Start(Host(dll, destinationHome, destinationPort))!;
        var sourceOutput = source.StandardOutput.ReadToEndAsync();
        var sourceError = source.StandardError.ReadToEndAsync();
        var destinationOutput = destination.StandardOutput.ReadToEndAsync();
        var destinationError = destination.StandardError.ReadToEndAsync();
        try
        {
            using var from = await Client(source, sourceHome, sourcePort);
            using var to = await Client(destination, destinationHome, destinationPort);
            var machine = Guid.NewGuid();
            using var added = await from.PostAsJsonAsync("/api/recording/machines", new { machineId = machine, machineName = "DMG MORI - DMU 50P" });
            Check(added.IsSuccessStatusCode, "source machine created");
            var sourceKey = (await added.Content.ReadFromJsonAsync<JsonObject>())!["driverKey"]!.GetValue<string>();
            var config = (await from.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + machine, Json))!;
            config.Enabled = true;
            config.Cameras = [new()
            {
                Name = "Camera A",
                Url = "rtsp://camera/live",
                Username = "user",
                Password = "source-camera-password",
                AudioSyncMs = 900
            }

            ];
            config.AudioRtspUrl = "rtsp://audio/main";
            config.AudioRtspUsername = "audio-user";
            config.AudioRtspPassword = "source-audio-password";
            config.AudioRtspProfiles = [new()
            {
                Name = "Audio A",
                AudioRtspUrl = "rtsp://audio/main",
                AudioRtspPassword = "profile-password",
                GainDb = 10
            }

            ];
            config.RecordingsDirectory = @"D:\CNC\Gravacoes";
            config.AllowAudioOnlyFallback = true;
            config.StopOnlyWhenAllDevicesUnavailable = false;
            config.Cameras.Add(new() { Name = "Camera disabled", Url = "rtsp://camera/disabled", Enabled = false });
            config.AudioRtspProfiles.Add(new() { Name = "Audio alternative", AudioRtspUrl = "rtsp://audio/alternative", GainDb = 7 });
            config.Preferences["ApiKey"] = "preference-secret";
            config.Preferences["api_key"] = "separated-key-secret";
            config.Preferences["ProtectedDriverKey"] = "ciphertext-key-secret";
            config.Preferences["PreviewUri"] = "rtsp://hidden:uri-password@camera/live?token=query-secret&channel=1";
            config.Preferences["FavoriteUris"] = new JsonArray("http://u:p@device/?auth=array-secret");
            config.Preferences["RequirePasswordForDeletion"] = true;
            Check((await from.PutAsJsonAsync("/api/recording/configuration/" + machine, config)).IsSuccessStatusCode, "source settings saved");
            var export = (await from.GetFromJsonAsync<RecordingConfigurationFile>("/api/recording/configuration-export/" + machine, Json))!;
            var serialized = JsonSerializer.Serialize(export, Json);
            foreach (var secret in new[]
            {
                sourceKey,
                "source-camera-password",
                "source-audio-password",
                "profile-password",
                "preference-secret",
                "uri-password",
                "query-secret",
                "array-secret",
                "separated-key-secret",
                "ciphertext-key-secret"
            }

            )
                Check(!serialized.Contains(secret), "export omits secret " + secret.Length);
            Check(export.MachineId == machine && export.Configuration["cameras"]![0]!["audioSyncMs"]!.GetValue<int>() == 900, "GUID and camera timing exported");
            Check(export.Configuration["preferences"]!["RequirePasswordForDeletion"]!.GetValue<bool>(), "non-secret deletion preference retained");
            Check(export.Configuration["cameras"]!.AsArray().Count == 2 && !export.Configuration["cameras"]![1]!["enabled"]!.GetValue<bool>(), "unselected camera exported");
            Check(export.Configuration["audioRtspProfiles"]!.AsArray().Count == 2, "all RTSP audio profiles exported");
            var draft = (await from.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + machine, Json))!;
            draft.RecordingsDirectory = @"E:\Unsaved recordings";
            using var draftResponse = await from.PostAsJsonAsync("/api/recording/configuration-export/" + machine, draft);
            Check(draftResponse.IsSuccessStatusCode, "current form draft export accepted");
            var draftExport = (await draftResponse.Content.ReadFromJsonAsync<RecordingConfigurationFile>(Json))!;
            Check(draftExport.Configuration["recordingsDirectory"]!.GetValue<string>() == draft.RecordingsDirectory, "unsaved recording path exported");
            Check((await from.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + machine, Json))!.RecordingsDirectory == config.RecordingsDirectory, "draft export does not save settings");
            using var sourceDriver = new HttpClient
            {
                BaseAddress = from.BaseAddress
            };
            sourceDriver.DefaultRequestHeaders.Add("X-Api-Key", sourceKey);
            Check((await sourceDriver.GetAsync("/api/recording/configuration-export/" + machine)).StatusCode == HttpStatusCode.Forbidden, "Driver cannot export settings");
            Check((await to.PostAsJsonAsync("/api/recording/configuration-import/preview", export)).IsSuccessStatusCode, "destination can preview without creating machine");
            var before = (await to.GetFromJsonAsync<JsonObject>("/api/recording/machines"))!;
            Check(before["machines"]!.AsArray().Count == 0, "preview is read-only");
            var request = new RecordingConfigurationImport(export, false, null);
            using var imported = await to.PostAsJsonAsync("/api/recording/configuration-import", request);
            Check(imported.IsSuccessStatusCode, "new destination machine imported");
            var result = (await imported.Content.ReadFromJsonAsync<JsonObject>())!;
            var firstKey = result["driverKey"]!.GetValue<string>();
            Check(firstKey != sourceKey && result["machineId"]!.GetValue<Guid>() == machine, "fresh local key and permanent GUID");
            var saved = (await to.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + machine, Json))!;
            Check(!saved.Enabled && !saved.Cameras[0].HasPassword && !saved.HasAudioRtspPassword && !saved.AudioRtspProfiles[0].HasPassword, "import disabled and all source secrets absent");
            Check(saved.Cameras.Count == 2 && !saved.Cameras[1].Enabled && saved.AudioRtspProfiles.Count == 2, "unselected sources survive import");
            Check(saved.RecordingsDirectory == config.RecordingsDirectory && saved.AllowAudioOnlyFallback && !saved.StopOnlyWhenAllDevicesUnavailable, "automatic recording options survive import");
            Check(saved.Cameras[0].AudioSyncMs == 900 && saved.AudioRtspProfiles[0].GainDb == 10, "source layout and gains retained");
            Check((await to.PostAsJsonAsync("/api/recording/configuration-import", request)).StatusCode == HttpStatusCode.Conflict, "replacement requires explicit confirmation");
            Check((await to.PostAsJsonAsync("/api/recording/configuration-import", new RecordingConfigurationImport(export, true, saved.Revision + 1))).StatusCode == HttpStatusCode.Conflict, "stale destination revision refused");
            saved.MachineName = "Destination name";
            Check((await to.PutAsJsonAsync("/api/recording/configuration/" + machine, saved)).IsSuccessStatusCode, "destination renamed before import");
            saved = (await to.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + machine, Json))!;
            var namePreview = (await (await to.PostAsJsonAsync("/api/recording/configuration-import/preview", export)).Content.ReadFromJsonAsync<JsonObject>())!;
            Check(namePreview["machineName"]!.GetValue<string>() == "Destination name", "import preview preserves destination name");
            using var replaced = await to.PostAsJsonAsync("/api/recording/configuration-import", new RecordingConfigurationImport(export, true, saved.Revision));
            Check(replaced.IsSuccessStatusCode, "confirmed matching revision replaced");
            Check((await to.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + machine, Json))!.MachineName == "Destination name", "import preserves destination name on server");
            var secondKey = (await replaced.Content.ReadFromJsonAsync<JsonObject>())!["driverKey"]!.GetValue<string>();
            Check(secondKey != firstKey, "replacement rotates local key");
            using var oldDriver = new HttpClient
            {
                BaseAddress = to.BaseAddress
            };
            oldDriver.DefaultRequestHeaders.Add("X-Api-Key", firstKey);
            using var newDriver = new HttpClient
            {
                BaseAddress = to.BaseAddress
            };
            newDriver.DefaultRequestHeaders.Add("X-Api-Key", secondKey);
            Check((await oldDriver.GetAsync("/api/recording/executions")).StatusCode == HttpStatusCode.Unauthorized, "old destination key rejected");
            Check((await newDriver.GetAsync("/api/recording/executions")).IsSuccessStatusCode, "new destination key authenticates");
            Check((await to.PostAsJsonAsync("/api/recording/configuration-import/preview", export with { FormatVersion = 999 })).StatusCode == HttpStatusCode.BadRequest, "unknown format rejected");
            var injected = export with
            {
                Configuration = export.Configuration.DeepClone().AsObject()
            };
            injected.Configuration["unknownSetting"] = true;
            Check((await to.PostAsJsonAsync("/api/recording/configuration-import/preview", injected)).StatusCode == HttpStatusCode.BadRequest, "unknown setting rejected");
            var options = Options.Create(new IngestionOptions { DataDirectory = Path.Combine(destinationHome, "data") });
            var journal = new RecordingJournal(options);
            journal.Save(new() { MachineId = machine, MachineName = "DMG", ExecutionId = "active-transfer-check", State = "recording" });
            saved = (await to.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + machine, Json))!;
            Check((await to.PostAsJsonAsync("/api/recording/configuration-import", new RecordingConfigurationImport(export, true, saved.Revision))).StatusCode == HttpStatusCode.Conflict, "active recording blocks import");
            var store = new RecordingConfigurationStore(options, new EphemeralDataProtectionProvider());
            var file = Directory.GetFiles(Path.Combine(destinationHome, "data", "recording-config"), "*.json").Single();
            var bytes = File.ReadAllBytes(file);
            try
            {
                store.Import(machine, saved, saved.Revision, () => throw new IOException("simulated grant failure"));
                throw new Exception("Expected callback failure");
            }
            catch (IOException)
            {
                Check(bytes.SequenceEqual(File.ReadAllBytes(file)), "grant failure restores the exact previous configuration file");
            }

            var newId = Guid.NewGuid();
            Check((await to.PutAsJsonAsync("/api/recording/machines/" + machine + "/identity", new { machineId = newId })).StatusCode == HttpStatusCode.Conflict, "active recording blocks identity change");
            journal.Save(new() { MachineId = machine, MachineName = "DMG", ExecutionId = "active-transfer-check", State = "completed" });
            Check((await to.PutAsJsonAsync("/api/recording/machines/" + machine + "/identity", new { machineId = Guid.Empty })).StatusCode == HttpStatusCode.BadRequest, "empty identity rejected");
            var combined = (await to.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + machine, Json))!;
            combined.RecordingsDirectory = @"E:\Combined save";
            var stale = JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(combined, Json), Json)!;
            stale.Revision++;
            Check((await to.PutAsJsonAsync("/api/recording/machines/" + machine + "/identity", new { machineId = newId, configuration = stale })).StatusCode == HttpStatusCode.Conflict, "stale combined save does not change identity");
            Check((await to.PutAsJsonAsync("/api/recording/machines/" + machine + "/identity", new { machineId = newId, configuration = combined })).IsSuccessStatusCode, "identity and form settings saved together");
            saved.RecordingsDirectory = combined.RecordingsDirectory;
            var identities = (await to.GetFromJsonAsync<JsonObject>("/api/recording/machines"))!["machines"]!.AsArray();
            Check(identities.Count == 1 && identities[0]!.GetValue<Guid>() == newId, "only current identity shown in machine picker");
            var moved = (await to.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/" + newId, Json))!;
            Check(moved.Cameras.Count == 2 && moved.RecordingsDirectory == saved.RecordingsDirectory, "settings retained after identity change");
            Check((await to.GetAsync("/api/recording/execution/" + newId + "/active-transfer-check")).IsSuccessStatusCode, "history follows replacement identity");
            Check((await to.PostAsJsonAsync("/api/recording/machines", new { machineId = newId, machineName = "Duplicate" })).StatusCode == HttpStatusCode.Conflict, "duplicate creation blocked");
            using var clone = await to.PostAsJsonAsync("/api/recording/configuration-import", new RecordingConfigurationImport(export, false, null));
            Check(clone.IsSuccessStatusCode, "released identity reused by imported new machine");
            Check((await to.PutAsJsonAsync("/api/recording/machines/" + newId + "/identity", new { machineId = machine })).StatusCode == HttpStatusCode.Conflict, "identity now assigned to clone cannot be duplicated");
            Check((await to.GetFromJsonAsync<JsonArray>("/api/recording/executions"))!.All(e => e!["machineId"]!.GetValue<Guid>() == newId), "historical executions stay with original machine after released ID reuse");
            Check((await newDriver.GetFromJsonAsync<JsonObject>("/api/recording/machines"))!["machines"]![0]!.GetValue<Guid>() == newId, "Driver key retained with new identity");
            var cloneKey = (await clone.Content.ReadFromJsonAsync<JsonObject>())!["driverKey"]!.GetValue<string>();
            using var cloneDriver = new HttpClient { BaseAddress = to.BaseAddress };
            cloneDriver.DefaultRequestHeaders.Add("X-Api-Key", cloneKey);
            Check((await to.PutAsJsonAsync("/api/recording/access/credentials", new { username = "reuse-admin", password = "reuse-password-2026" })).IsSuccessStatusCode, "account configured for delete/reuse fixture");
            journal.Save(new() { MachineId = machine, MachineName = "Deleted clone", ExecutionId = "deleted-history", State = "completed" });
            Check((await to.PostAsJsonAsync("/api/recording/remove-machine/" + machine, new { confirm = true, password = "reuse-password-2026" })).IsSuccessStatusCode, "clone deleted before identity reuse");
            Check((await to.GetFromJsonAsync<JsonObject>("/api/recording/machine-id/" + machine))!["deleted"]!.GetValue<bool>(), "deleted identifier requires release confirmation");
            Check((await to.PostAsJsonAsync("/api/recording/configuration-import", new RecordingConfigurationImport(export, false, null))).StatusCode == HttpStatusCode.Conflict, "deleted identifier import blocked before confirmation");
            Check((await to.PostAsJsonAsync("/api/recording/machines", new { machineId = machine, machineName = "Reused" })).StatusCode == HttpStatusCode.Conflict, "deleted identifier creation blocked before confirmation");
            Check((await to.PostAsJsonAsync("/api/recording/deleted-machine/" + machine + "/release", new { confirm = false })).StatusCode == HttpStatusCode.BadRequest, "release requires explicit confirmation");
            Check((await cloneDriver.PostAsJsonAsync("/api/recording/deleted-machine/" + machine + "/release", new { confirm = true })).StatusCode == HttpStatusCode.Unauthorized, "deleted Driver key remains revoked");
            using var released = await to.PostAsJsonAsync("/api/recording/deleted-machine/" + machine + "/release", new { confirm = true });
            Check(released.IsSuccessStatusCode, "deleted identity released");
            var archivedId = (await released.Content.ReadFromJsonAsync<JsonObject>())!["archivedMachineId"]!.GetValue<Guid>();
            Check(journal.Find(archivedId, "deleted-history") is not null && journal.Find(machine, "deleted-history") is null, "deleted history archived separately without loss");
            Check((await to.PostAsJsonAsync("/api/recording/configuration-import", new RecordingConfigurationImport(export, false, null))).IsSuccessStatusCode, "released deleted ID can be imported as new machine");
            Check((await cloneDriver.GetAsync("/api/recording/machines")).StatusCode == HttpStatusCode.Unauthorized, "deleted Driver key stays revoked after ID reuse");
            Check(!(await to.GetFromJsonAsync<JsonArray>("/api/recording/executions"))!.Any(e => e!["executionId"]!.GetValue<string>() == "deleted-history"), "archived history does not leak into replacement machine");
            Check(!File.ReadAllText(Path.Combine(destinationHome, "appsettings.Local.json")).Contains(sourceKey), "source Driver key never added to host settings");
        }
        finally
        {
            foreach (var process in new[]
            {
                source,
                destination
            }

            )
                if (!process.HasExited)
                {
                    process.Kill(true);
                    await process.WaitForExitAsync();
                }

            await File.WriteAllTextAsync(Path.Combine(directory, "source.log"), await sourceOutput + await sourceError);
            await File.WriteAllTextAsync(Path.Combine(directory, "destination.log"), await destinationOutput + await destinationError);
        }

        Console.WriteLine($"PASS: {count} portable-configuration and fresh-start checks.");
    }
}
