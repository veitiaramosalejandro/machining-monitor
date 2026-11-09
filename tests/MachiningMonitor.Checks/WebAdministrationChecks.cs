using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MachiningMonitor.Checks;

internal static class WebAdministrationChecks
{
    public static async Task Run(string root, string dll)
    {
        var count = 0;
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException("WEB CHECK: " + message); count++; }
        var home = Path.Combine(root, "web-administration"); Directory.CreateDirectory(home);
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var adminKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var driverKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var otherKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var url = new Uri($"http://127.0.0.1:{port}");
        HttpClient Client(string? key = null, CookieContainer? cookies = null, bool header = true)
        {
            var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies ?? new(), UseCookies = true }) { BaseAddress = url };
            if (key is not null) client.DefaultRequestHeaders.Add("X-Api-Key", key);
            if (header) client.DefaultRequestHeaders.Add("X-MM-Web", "1");
            return client;
        }
        Process Start(bool empty = false)
        {
            var activeHome = empty ? Path.Combine(root, "empty-machine-service") : home;
            Directory.CreateDirectory(activeHome);
            if (empty) File.WriteAllText(Path.Combine(activeHome,"appsettings.Local.json"), JsonSerializer.Serialize(new {
                Urls = url.ToString(),
                Security = new { Clients = new[] { new { Name = "web-admin", KeySha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(adminKey))), CanConfigureRecording = true, MachineIds = Array.Empty<string>(), QualitySources = Array.Empty<string>() } } },
                Ingestion = new { DataDirectory = Path.Combine(activeHome,"data") }
            }));

            var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add(dll);
            info.Environment["DOTNET_ENVIRONMENT"] = "Development"; info.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            info.Environment["ASPNETCORE_URLS"] = url.ToString(); info.Environment["MACHININGMONITOR_HOME"] = activeHome;
            info.Environment["ConnectionStrings__MachiningMonitor"] = "";
            info.Environment["Ingestion__DataDirectory"] = Path.Combine(activeHome, "data");
            foreach (var (index, key, name, machine, canConfigure) in new[] { (0, adminKey, "web-admin", "CNC-01", true), (1, driverKey, "driver", "CNC-01", false), (2, otherKey, "other-admin", "OTHER", true) })
            {
                if (empty && index != 0) continue;
                var prefix = $"Security__Clients__{index}__";
                info.Environment[prefix + "Name"] = name;
                info.Environment[prefix + "KeySha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
                if (!empty) info.Environment[prefix + "MachineIds__0"] = machine; info.Environment[prefix + "CanConfigureRecording"] = canConfigure.ToString();
                info.Environment[prefix + "QualitySources__0"] = "LiveOperator";
            }
            var process = Process.Start(info)!;
            process.OutputDataReceived += (_, _) => { }; process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine(); process.BeginErrorReadLine(); return process;
        }
        async Task Ready(Process process)
        {
            using var client = Client();
            for (var i = 0; i < 150; i++)
            {
                if (process.HasExited) throw new InvalidOperationException("Web test service exited.");
                try { if ((await client.GetAsync("/health/live")).IsSuccessStatusCode) return; } catch (HttpRequestException) { }
                await Task.Delay(100);
            }
            throw new TimeoutException("Web test service startup.");
        }
        var service = Start();
        try
        {
            await Ready(service);
            using var anonymous = Client(); using var admin = Client(adminKey); using var driver = Client(driverKey); using var other = Client(otherKey);
            var recentJournal = new MachiningMonitor.Service.Recording.RecordingJournal(Microsoft.Extensions.Options.Options.Create(new MachiningMonitor.Service.IngestionOptions { DataDirectory = Path.Combine(home,"data") }));
            recentJournal.Save(new() { MachineId = "CNC-01", ExecutionId = "recent-completed", State = "completed", Folder = @"C:\Recordings\CNC-01\20261103_154140" });
            recentJournal.Save(new() { MachineId = "CNC-01", ExecutionId = "recent-active", State = "recording" });
            recentJournal.Save(new() { MachineId = "OTHER", ExecutionId = "recent-completed", State = "completed" });
            Check((await anonymous.PostAsJsonAsync("/api/recording/executions/CNC-01/clear", new { confirm = true })).StatusCode == HttpStatusCode.Unauthorized, "anonymous list clearing denied");
            Check((await driver.PostAsJsonAsync("/api/recording/executions/CNC-01/clear", new { confirm = true })).StatusCode == HttpStatusCode.Forbidden, "Driver cannot clear recent list");
            Check((await other.PostAsJsonAsync("/api/recording/executions/CNC-01/clear", new { confirm = true })).StatusCode == HttpStatusCode.Forbidden, "another scoped administrator cannot clear machine list");
            Check((await admin.PostAsJsonAsync("/api/recording/executions/CNC-01/clear", new { confirm = false })).StatusCode == HttpStatusCode.BadRequest, "list clearing requires explicit confirmation");
            Check(recentJournal.Recent(["CNC-01"]).Count == 2, "cancelled clearing preserves list");
            var clearedResponse = await admin.PostAsJsonAsync("/api/recording/executions/CNC-01/clear", new { confirm = true });
            var cleared = await clearedResponse.Content.ReadFromJsonAsync<JsonElement>();
            Check(clearedResponse.IsSuccessStatusCode && cleared.GetProperty("removed").GetInt32() == 1, "administrator clears completed execution only");
            var recentRead = await admin.GetFromJsonAsync<JsonElement>("/api/recording/executions");
            Check(recentRead.GetArrayLength() == 1 && recentRead[0].GetProperty("executionId").GetString() == "recent-active", "HTTP list preserves active execution and hides finished execution");
            Check(recentJournal.Find("CNC-01","recent-completed") is not null, "HTTP clear preserves execution history");
            Check((await driver.GetAsync("/api/recording/execution/CNC-01/recent-completed")).IsSuccessStatusCode, "Driver can still query a cleared execution status");
            Check((await other.GetAsync("/api/recording/execution/CNC-01/recent-completed")).StatusCode == HttpStatusCode.Forbidden, "single execution lookup remains machine scoped");

            var finishFixture = recentJournal.Find("CNC-01","recent-active")!; finishFixture.State = "completed"; recentJournal.Save(finishFixture);
            var status = await anonymous.GetFromJsonAsync<JsonElement>("/api/recording/access/status");
            Check(!status.GetProperty("passwordEnabled").GetBoolean(), "initial access uses key");
            Check((await anonymous.GetAsync("/api/recording/machines")).StatusCode == HttpStatusCode.Unauthorized, "anonymous configuration denied");
            var credentials = new { username = "fixture-admin", password = "Teste123" };
            Check((await driver.PutAsJsonAsync("/api/recording/access/credentials", credentials)).StatusCode == HttpStatusCode.Forbidden, "Driver cannot set web password");
            Check((await admin.PutAsJsonAsync("/api/recording/access/credentials", new { username = "a", password = "short" })).StatusCode == HttpStatusCode.BadRequest, "short password rejected");
            Check((await admin.PutAsJsonAsync("/api/recording/access/credentials", credentials)).IsSuccessStatusCode, "key configures web credentials");
            var persisted = File.ReadAllText(Path.Combine(home, "web-administration.json"));
            Check(!persisted.Contains(credentials.password, StringComparison.Ordinal), "password stored as salted hash only");
            var jar = new CookieContainer(); using var browser = Client(cookies: jar);
            var login = await browser.PostAsJsonAsync("/api/recording/access/login", credentials);
            Check(login.IsSuccessStatusCode, "password login succeeds");
            var cookie = login.Headers.GetValues("Set-Cookie").Single();
            Check(cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase) && cookie.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase), "session cookie is HttpOnly and SameSite Strict");
            Check((await browser.GetAsync("/api/recording/machines")).IsSuccessStatusCode, "session accesses configuration");
            Check((await browser.PostAsJsonAsync("/api/v6/events", new { })).StatusCode == HttpStatusCode.Unauthorized, "web session cannot submit Driver events");
            using var csrf = Client(cookies: jar, header: false);
            Check((await csrf.PostAsJsonAsync("/api/recording/machines", new { machineId = "CSRF" })).StatusCode == HttpStatusCode.Unauthorized, "session mutation requires custom header");
            using var foreign = Client(cookies: jar); foreign.DefaultRequestHeaders.Add("Origin", "https://unrelated.invalid");
            Check((await foreign.GetAsync("/api/recording/machines")).StatusCode == HttpStatusCode.Unauthorized, "foreign origin denied");
            Check((await other.PutAsJsonAsync("/api/recording/access/credentials", credentials)).StatusCode == HttpStatusCode.Forbidden, "scoped administrator cannot take over web account");
            var createdResponse = await browser.PostAsJsonAsync("/api/recording/machines", new { machineId = "CNC-NEW" });
            Check(createdResponse.IsSuccessStatusCode, "administrator adds machine without restart");
            var created = await createdResponse.Content.ReadFromJsonAsync<JsonElement>();
            var newKey = created.GetProperty("driverKey").GetString()!;
            persisted = File.ReadAllText(Path.Combine(home, "web-administration.json"));
            Check(!persisted.Contains(newKey, StringComparison.Ordinal), "new Driver key persisted as hash only");
            var recoveredResponse = await browser.GetAsync("/api/recording/driver-key/CNC-NEW");
            var recovered = await recoveredResponse.Content.ReadFromJsonAsync<JsonElement>();
            Check(recovered.GetProperty("driverKey").GetString() == newKey, "saved Driver key can be recovered exactly");
            Check(recoveredResponse.Headers.CacheControl?.NoStore == true, "key retrieval is never cached");
            Check(persisted.Contains("ProtectedDriverKey", StringComparison.Ordinal), "Driver key is encrypted at rest");
            Check((await anonymous.GetAsync("/api/recording/driver-key/CNC-NEW")).StatusCode == HttpStatusCode.Unauthorized, "anonymous key retrieval denied");
            Check((await driver.GetAsync("/api/recording/driver-key/CNC-NEW")).StatusCode == HttpStatusCode.Forbidden, "Driver cannot retrieve keys");
            Check((await other.GetAsync("/api/recording/driver-key/CNC-NEW")).StatusCode == HttpStatusCode.Forbidden, "other administrator cannot retrieve key");
            var external = await admin.GetFromJsonAsync<JsonElement>("/api/recording/driver-key/CNC-01");
            Check(!external.GetProperty("available").GetBoolean() && !external.GetProperty("canRotate").GetBoolean(), "external security key cannot be recovered or replaced silently");

            Check((await browser.GetAsync("/api/recording/configuration/CNC-NEW")).IsSuccessStatusCode, "new machine immediately configurable");
            Check((await other.GetAsync("/api/recording/configuration/CNC-NEW")).StatusCode == HttpStatusCode.Forbidden, "other scoped administrator cannot access new machine");
            Check((await driver.PostAsJsonAsync("/api/recording/machines", new { machineId = "NO" })).StatusCode == HttpStatusCode.Forbidden, "Driver cannot add machine");
            Check((await browser.PostAsJsonAsync("/api/recording/machines", new { machineId = "cnc-new" })).StatusCode == HttpStatusCode.Conflict, "duplicate machine rejected ignoring case");
            using var newDriver = Client(newKey);
            var machineList = await newDriver.GetFromJsonAsync<JsonElement>("/api/recording/machines");
            Check(machineList.GetProperty("machines").EnumerateArray().Select(x => x.GetString()).SequenceEqual(["CNC-NEW"]), "new Driver scoped to exactly one machine");
            Check(!machineList.GetProperty("canConfigure").GetBoolean(), "generated Driver has no administration permission");
            Check((await newDriver.GetAsync("/api/recording/configuration/CNC-NEW")).StatusCode == HttpStatusCode.Forbidden, "generated Driver cannot read configuration");
            Check((await newDriver.GetAsync("/api/v6/messages/" + Guid.NewGuid())).StatusCode == HttpStatusCode.NotFound, "generated Driver key authenticates ingestion API");
            using (var simulator = new DriverSimulator.SimulationSession(url.ToString(), "CNC-NEW", newKey, "SIMULATION.NC"))
            {
                await simulator.StartAsync(); Check(simulator.StartAccepted, "graphical simulator lifecycle authenticates real service start");
                await simulator.StopAsync(); Check(simulator.EndAccepted, "graphical simulator lifecycle authenticates real service end");
            }
            object Event(string machine) => new { schemaVersion = 6, eventId = Guid.NewGuid(), machineId = machine, driverSessionId = Guid.NewGuid(), sequence = 1, occurredAtUtc = DateTimeOffset.UtcNow, executionId = "new-machine-check", category = "Execution", occurrence = "ExecutionStarted" };
            Check((await newDriver.PostAsJsonAsync("/api/v6/events", Event("CNC-NEW"))).IsSuccessStatusCode, "new Driver can submit its machine execution");
            Check((await newDriver.PostAsJsonAsync("/api/v6/events", Event("CNC-01"))).StatusCode == HttpStatusCode.Forbidden, "new Driver cannot submit another machine execution");
            Check((await driver.PostAsJsonAsync("/api/v6/events", Event("CNC-NEW"))).StatusCode == HttpStatusCode.Forbidden, "existing Driver cannot submit new machine execution");
            JsonElement journal = default;
            for (var i = 0; i < 50; i++)
            {
                journal = await browser.GetFromJsonAsync<JsonElement>("/api/recording/executions");
                if (journal.EnumerateArray().Any(x => x.GetProperty("machineId").GetString() == "CNC-NEW")) break;
                await Task.Delay(100);
            }
            Check(journal.EnumerateArray().Any(x => x.GetProperty("machineId").GetString() == "CNC-NEW" && x.GetProperty("state").GetString() == "disabled"), "worker receives new machine immediately with recording disabled by default");
            var changed = new { username = "recovered-admin", password = "recovered-test-password-2026" };
            Check((await admin.PutAsJsonAsync("/api/recording/access/credentials", changed)).IsSuccessStatusCode, "recovery key resets username and password");
            Check((await browser.GetAsync("/api/recording/machines")).StatusCode == HttpStatusCode.Unauthorized, "password reset revokes previous sessions");
            Check((await browser.PostAsJsonAsync("/api/recording/access/login", credentials)).StatusCode == HttpStatusCode.Unauthorized, "old password denied after recovery");
            Check((await browser.PostAsJsonAsync("/api/recording/access/login", changed)).IsSuccessStatusCode, "new password works after recovery");
            await browser.PostAsJsonAsync("/api/recording/access/logout", new { });
            Check((await browser.GetAsync("/api/recording/machines")).StatusCode == HttpStatusCode.Unauthorized, "logout revokes session");
            for (var i = 0; i < 5; i++) await anonymous.PostAsJsonAsync("/api/recording/access/login", credentials);
            Check((await anonymous.PostAsJsonAsync("/api/recording/access/login", credentials)).StatusCode == HttpStatusCode.TooManyRequests, "password attempts throttled");
            Check((await admin.GetAsync("/api/recording/machines")).IsSuccessStatusCode, "recovery key remains available during password throttle");
            service.Kill(true); await service.WaitForExitAsync(); service.Dispose(); service = Start(); await Ready(service);
            Check((await browser.PostAsJsonAsync("/api/recording/access/login", changed)).IsSuccessStatusCode, "web credentials survive service restart");
            Check((await browser.GetAsync("/api/recording/configuration/CNC-NEW")).IsSuccessStatusCode, "machine grant survives service restart");
            Check((await newDriver.GetAsync("/api/v6/messages/" + Guid.NewGuid())).StatusCode == HttpStatusCode.NotFound, "generated Driver key survives service restart");
            var afterRestart = await admin.GetFromJsonAsync<JsonElement>("/api/recording/driver-key/CNC-NEW");
            Check(afterRestart.GetProperty("driverKey").GetString() == newKey, "encrypted key remains recoverable after restart");
            Check((await admin.PostAsJsonAsync("/api/recording/driver-key/CNC-NEW", new { confirm = false })).StatusCode == HttpStatusCode.BadRequest, "key replacement requires explicit confirmation");
            Check((await newDriver.GetAsync("/api/v6/messages/" + Guid.NewGuid())).StatusCode == HttpStatusCode.NotFound, "cancelled replacement preserves existing key");
            // Simulate an actual v14 persisted machine: only its hash existed.
            service.Kill(true); await service.WaitForExitAsync(); service.Dispose();
            var legacyFile = Path.Combine(home, "web-administration.json");
            var legacyState = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(legacyFile))!;
            legacyState["Machines"]![0]!.AsObject().Remove("ProtectedDriverKey");
            File.WriteAllText(legacyFile, legacyState.ToJsonString());
            service = Start(); await Ready(service);
            var legacyKey = await admin.GetFromJsonAsync<JsonElement>("/api/recording/driver-key/CNC-NEW");
            Check(!legacyKey.GetProperty("available").GetBoolean() && legacyKey.GetProperty("canRotate").GetBoolean(), "v14 hash-only machine offers explicit replacement");
            Check((await other.PostAsJsonAsync("/api/recording/driver-key/CNC-NEW", new { confirm = true })).StatusCode == HttpStatusCode.Forbidden, "other administrator cannot replace key");
            var replacementResponse = await admin.PostAsJsonAsync("/api/recording/driver-key/CNC-NEW", new { confirm = true });
            var replacement = await replacementResponse.Content.ReadFromJsonAsync<JsonElement>();
            var replacementKey = replacement.GetProperty("driverKey").GetString()!;
            Check(replacementKey != newKey, "replacement generates a different key");
            Check((await newDriver.GetAsync("/api/v6/messages/" + Guid.NewGuid())).StatusCode == HttpStatusCode.Unauthorized, "replaced key is revoked immediately");
            using var replacementDriver = Client(replacementKey);
            Check((await replacementDriver.GetAsync("/api/v6/messages/" + Guid.NewGuid())).StatusCode == HttpStatusCode.NotFound, "replacement key authenticates Driver");
            var replacementRead = await admin.GetFromJsonAsync<JsonElement>("/api/recording/driver-key/CNC-NEW");
            Check(replacementRead.GetProperty("driverKey").GetString() == replacementKey, "replacement key is saved for later recovery");
            Check(!File.ReadAllText(legacyFile).Contains(replacementKey, StringComparison.Ordinal), "replacement key is never persisted as plaintext");
            Check((await replacementDriver.PostAsJsonAsync("/api/recording/remove-machine/CNC-NEW", new { confirm = true })).StatusCode == HttpStatusCode.Forbidden, "Driver cannot delete machines");
            Check((await other.PostAsJsonAsync("/api/recording/remove-machine/CNC-NEW", new { confirm = true })).StatusCode == HttpStatusCode.Forbidden, "other scoped administrator cannot delete machine");
            Check((await admin.PostAsJsonAsync("/api/recording/remove-machine/CNC-NEW", new { confirm = false })).StatusCode == HttpStatusCode.BadRequest, "machine removal requires confirmation");
            var deletionAccount = await admin.GetFromJsonAsync<JsonElement>("/api/recording/access/current");
            Check(deletionAccount.GetProperty("username").GetString() == changed.username && deletionAccount.GetProperty("canConfirm").GetBoolean(), "deletion confirmation identifies the page user");
            Check((await driver.GetAsync("/api/recording/access/current")).StatusCode == HttpStatusCode.Forbidden, "Driver cannot read confirmation account");
            Check((await admin.PostAsJsonAsync("/api/recording/remove-machine/CNC-NEW", new { confirm = true })).StatusCode == HttpStatusCode.BadRequest, "machine deletion requires account password");
            for (var attempt = 0; attempt < 5; attempt++)
                Check((await admin.PostAsJsonAsync("/api/recording/remove-machine/CNC-NEW", new { confirm = true, password = "incorrect-password" })).StatusCode == HttpStatusCode.Forbidden, "wrong deletion password is refused " + attempt);
            Check((await admin.PostAsJsonAsync("/api/recording/remove-machine/CNC-NEW", new { confirm = true, password = changed.password })).StatusCode == HttpStatusCode.TooManyRequests, "deletion password attempts are throttled");
            Check((await admin.GetAsync("/api/recording/configuration/CNC-NEW")).IsSuccessStatusCode, "failed confirmation does not delete machine");
            Check((await admin.PutAsJsonAsync("/api/recording/access/credentials", changed)).IsSuccessStatusCode, "recovery key can reset credentials after confirmation throttle");
            var journalStore = new MachiningMonitor.Service.Recording.RecordingJournal(Microsoft.Extensions.Options.Options.Create(new MachiningMonitor.Service.IngestionOptions { DataDirectory = Path.Combine(home,"data") }));
            var activeExecution = new MachiningMonitor.Service.Recording.ExecutionRecording { MachineId = "CNC-NEW", ExecutionId = "delete-active-fixture", State = "starting" };
            journalStore.Save(activeExecution);
            Check((await admin.PostAsJsonAsync("/api/recording/remove-machine/CNC-NEW", new { confirm = true, password = changed.password })).StatusCode == HttpStatusCode.Conflict, "active machine cannot be deleted");
            activeExecution.State = "completed"; journalStore.Save(activeExecution);
            using var confirmationBrowser = Client();
            Check((await confirmationBrowser.PostAsJsonAsync("/api/recording/access/login", changed)).IsSuccessStatusCode, "browser session can authenticate before password-confirmed deletion");
            Check((await confirmationBrowser.PostAsJsonAsync("/api/recording/remove-machine/CNC-NEW", new { confirm = true, password = changed.password })).IsSuccessStatusCode, "browser user can delete machine with correct page password");
            Check((await replacementDriver.GetAsync("/api/v6/messages/" + Guid.NewGuid())).StatusCode == HttpStatusCode.Unauthorized, "deleting managed machine revokes Driver key");
            Check(journalStore.All().Any(e => e.ExecutionId == "delete-active-fixture"), "machine removal preserves history");
            Check((await admin.PostAsJsonAsync("/api/recording/remove-machine/CNC-01", new { confirm = true, password = changed.password })).IsSuccessStatusCode, "inherited machine can be deleted");
            Check((await driver.PostAsJsonAsync("/api/v6/events", Event("CNC-01"))).StatusCode == HttpStatusCode.Forbidden, "deleting inherited machine revokes legacy scope");
            var emptyList = await admin.GetFromJsonAsync<JsonElement>("/api/recording/machines");
            Check(emptyList.GetProperty("machines").GetArrayLength() == 0, "administrator remains authenticated with zero machines");
            service.Kill(true); await service.WaitForExitAsync(); service.Dispose(); service = Start(); await Ready(service);
            emptyList = await admin.GetFromJsonAsync<JsonElement>("/api/recording/machines");
            Check(emptyList.GetProperty("machines").GetArrayLength() == 0, "deleted inherited machine does not return after restart");
            Check((await driver.PostAsJsonAsync("/api/v6/events", Event("CNC-01"))).StatusCode == HttpStatusCode.Forbidden, "legacy scope stays revoked after restart");
            var recreated = await admin.PostAsJsonAsync("/api/recording/machines", new { machineId = "CNC-01" });
            Check(recreated.IsSuccessStatusCode, "deleted inherited identifier can be recreated as managed machine");
            Check((await driver.PostAsJsonAsync("/api/v6/events", Event("CNC-01"))).StatusCode == HttpStatusCode.Forbidden, "recreation never restores old legacy Driver grant");
            var recreatedConfig = await admin.GetFromJsonAsync<JsonElement>("/api/recording/configuration/CNC-01");
            Check(!recreatedConfig.GetProperty("enabled").GetBoolean(), "recreated machine starts with recording disabled");
            var recreatedSecret = await admin.GetFromJsonAsync<JsonElement>("/api/recording/driver-key/CNC-01");
            Check(recreatedSecret.GetProperty("available").GetBoolean(), "recreated inherited machine has recoverable Driver key");
            service.Kill(true); await service.WaitForExitAsync(); service.Dispose(); service = Start(empty: true); await Ready(service);
            emptyList = await admin.GetFromJsonAsync<JsonElement>("/api/recording/machines");
            Check(emptyList.GetProperty("canConfigure").GetBoolean() && emptyList.GetProperty("machines").GetArrayLength() == 0, "first startup works with an administrator and no machines");
            Check((await admin.PostAsJsonAsync("/api/recording/machines", new { machineId = "FIRST-MACHINE" })).IsSuccessStatusCode, "first machine can be added after empty startup");
            Check((await admin.PostAsJsonAsync("/api/recording/remove-machine/FIRST-MACHINE", new { confirm = true, password = "some-password" })).StatusCode == HttpStatusCode.Conflict, "key login cannot bypass setting page credentials for deletion");



        }
        finally { if (!service.HasExited) { service.Kill(true); await service.WaitForExitAsync(); } service.Dispose(); }
        Console.WriteLine($"PASS: {count} web administration checks (authentication, recovery, sessions, machine scopes and restart persistence).");
    }
}
