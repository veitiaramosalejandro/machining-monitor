// Module: DriverSimulatorChecks.cs
// Simulator checks: identities, HTTP retries, settings and state presentation.
using DriverSimulator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace MachiningMonitor.Checks;

/// <summary>
/// Exercises simulator event values, identities, context updates and recording feedback through isolated
/// service fixtures.
/// </summary>
internal static class DriverSimulatorChecks
{

    /// <summary>Checks simulator lifecycle, uncertainty handling and encrypted preferences using isolated test data.</summary>
    public static async Task Run(string root)
    {
        var count = 0;
        // Summary: Stops this isolated test scenario when its expected behavior is not observed.
        void Check(bool condition, string description)
        {
            if (!condition)
                throw new InvalidOperationException("SIMULATOR CHECK: " + description);
            count++;
        }

        var contextA = SimulatedContext.Create(Guid.Parse("c48a51d0-e640-bfcd-f6f9-01ef50f527a3"), "FIXED.NC", Guid.NewGuid(), Guid.Parse("00000000-0000-0000-0000-000000000001"), "run-a", DateTimeOffset.UtcNow);
        var contextB = SimulatedContext.Create(Guid.Parse("c48a51d0-e640-bfcd-f6f9-01ef50f527a3"), "FIXED.NC", Guid.NewGuid(), Guid.Parse("00000000-0000-0000-0000-000000000002"), "run-b", DateTimeOffset.UtcNow);
        Check(contextA.ContextId != contextB.ContextId, "new simulation creates a distinct context");
        Check(System.Text.RegularExpressions.Regex.IsMatch(contextA.Part!, @"^[0-9]{3}-[1-9]$") && System.Text.RegularExpressions.Regex.IsMatch(contextA.Operator!, @"^Operador [1-4]$"), "simulated workpiece and operator use simple display names");
        Check(contextA.ProgramName == contextB.ProgramName && contextA.ProgramName == "FIXED.NC", "new context preserves user-selected program name");
        Check(contextA.ProgrammedSpindleRpm != contextB.ProgrammedSpindleRpm || contextA.ProgrammedFeedMmPerMin != contextB.ProgrammedFeedMmPerMin || contextA.Tool != contextB.Tool, "simulation data changes across executions");
        for (var i = 0; i < 30; i++)
        {
            var varied = SimulatedContext.Create(Guid.Parse("c48a51d0-e640-bfcd-f6f9-01ef50f527a3"), "FIXED.NC", Guid.NewGuid(), Guid.NewGuid(), "sample-" + i, DateTimeOffset.UtcNow);
            Check(MachiningMonitor.Service.ContractValidator.Validate(varied).Count == 0, "varied simulated context satisfies contract " + i);
        }

        Check(SimulatorLog.Describe("completed", "Gravação concluída. Dispositivos em falha: Câmara 1.") == "Gravação concluída. Dispositivos em falha: Câmara 1.", "completed description is not repeated before final summary");
        Check(SimulatorLog.Describe("completed", "Gravação concluída com sucesso.") == "Gravação concluída com sucesso.", "success description is not repeated");
        Check(SimulatorLog.Describe("disabled", "Gravação automática desativada para esta máquina.") == "Gravação automática desativada para esta máquina.", "disabled description appears once");
        Check(SimulatorLog.Describe("recording", "O dispositivo falhou: Câmara 1.") == "A gravar. O dispositivo falhou: Câmara 1.", "live notification retains state and reason");
        Check(SimulatorLog.IsWarning("interrupted", null) && SimulatorLog.IsWarning("completed", "Dispositivos em falha: Câmara 1."), "interruption and completed-with-errors use warning indication");
        Check(!SimulatorLog.IsWarning("completed", "Gravação concluída com sucesso."), "successful recording keeps normal indication");
        var logAt = new DateTimeOffset(2026, 11, 6, 12, 34, 56, TimeSpan.Zero);
        var formatted = SimulatorLog.Format(logAt, "First notification\r\ncontinued") + SimulatorLog.Format(logAt.AddSeconds(1), "Second notification");
        var logLines = formatted.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Check(logLines.Length == 2 && logLines[0].EndsWith("First notification continued") && logLines[1].EndsWith("Second notification"), "one physical line per notification even when message contains newlines");
        Check(logLines.All(line => System.Text.RegularExpressions.Regex.IsMatch(line, @"^\[\d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}\] ")) && logLines[0].StartsWith("[" + logAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)), "every log notification includes local date and time from original timestamp");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        var requests = new List<(string Kind, string Body)>();
        var starts = 0;
        var ends = 0;
        string execution = "";
        var fixtureKey = new string ('K', 64);
        app.MapPost("/api/v6/{kind}", async (HttpContext http, string kind) =>
        {
            if (http.Request.Headers["X-Api-Key"] != fixtureKey)
                return Results.StatusCode(401);
            using var reader = new StreamReader(http.Request.Body);
            var body = await reader.ReadToEndAsync();
            requests.Add((kind, body));
            if (kind == "events")
            {
                using var json = JsonDocument.Parse(body);
                var occurrence = json.RootElement.GetProperty("occurrence").GetString();
                execution = json.RootElement.GetProperty("executionId").GetString()!;
                if (occurrence == "ExecutionStarted" && ++starts == 1)
                    return Results.StatusCode(500);
                if (occurrence == "ExecutionCompleted" && ++ends == 1)
                    return Results.StatusCode(503);
            }

            return Results.Json(new { status = "accepted" }, statusCode: 202);
        });
        string fixtureState = "recording";
        app.MapGet("/api/recording/execution/{machine}/{id}", () => Results.Json(new { machineName = "Test machine", machineId = "c48a51d0-e640-bfcd-f6f9-01ef50f527a3", executionId = execution, state = fixtureState, durationSeconds = 0 }));
        var notificationFault = true;
        app.MapGet("/api/recording/notifications/{machine}/{id}", (HttpContext http) =>
        {
            var after = long.Parse(http.Request.Query["after"].ToString());
            if (after == 1 && notificationFault)
            {
                notificationFault = false;
                return Results.StatusCode(503);
            }

            var id = after + 1;
            var items = id <= 3 ? new[]
            {
                new SimulationNotification
                {
                    Id = id,
                    AtUtc = DateTimeOffset.UtcNow,
                    State = id == 3 ? "interrupted" : "recording",
                    Detail = id == 1 ? "First warning" : id == 2 ? "Second warning" : "Final interruption"
                }
            }

            : Array.Empty<SimulationNotification>();
            return Results.Json(new { items, nextCursor = items.Length > 0 ? id : after, hasMore = id < 3 });
        });
        await app.StartAsync();
        using var session = new SimulationSession($"http://127.0.0.1:{port}", Guid.Parse("c48a51d0-e640-bfcd-f6f9-01ef50f527a3"), fixtureKey, "PROGRAMA-TESTE.NC", "Demo machine");
        try
        {
            await session.StartAsync();
            Check(false, "initial failed start must be reported");
        }
        catch (HttpRequestException)
        {
            Check(session.StartAttempted && !session.StartAccepted, "unconfirmed start remains retryable");
        }

        await session.StartAsync();
        Check(session.StartAccepted, "start can be retried successfully");
        var startBodies = requests.Where(x => x.Body.Contains("ExecutionStarted", StringComparison.Ordinal)).Select(x => x.Body).ToArray();
        Check(startBodies.Length == 2 && startBodies[0] == startBodies[1], "start retry preserves complete payload and event identity");
        Check(requests.Count(x => x.Kind == "contexts") == 1, "accepted context is not resent on start retry");
        var capturedContext = JsonSerializer.Deserialize<MachiningMonitor.Contracts.MachiningContext>(requests.Single(x => x.Kind == "contexts").Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Check(capturedContext.ProgramName == "PROGRAMA-TESTE.NC" && session.ProgramName == capturedContext.ProgramName, "program entered by user is included in execution context");
        Check(typeof(MachiningMonitor.Contracts.MachiningContext).GetProperties().All(property => property.GetValue(capturedContext)is not null), "every context field has a simulated value");
        Check(MachiningMonitor.Service.ContractValidator.Validate(capturedContext).Count == 0, "complete simulated context satisfies service contract validation");
        Check(capturedContext.ExecutionId == session.ExecutionId && capturedContext.MachineId == session.Machine && capturedContext.MachineName == "Demo machine", "context belongs to selected execution and machine");
        Check(capturedContext.ProgrammedSpindleRpm is not null && capturedContext.SpindleOverridePercent is not null && capturedContext.ProgrammedFeedMmPerMin is not null && capturedContext.FeedOverridePercent is not null, "simulated programmed parameters and overrides are available while adjusted fields are suspended");
        Check(capturedContext.Notes!.Contains("DriverSimulator", StringComparison.Ordinal), "context identifies simulated origin");
        var exported = MachiningMonitor.Service.Recording.RecordingArtifacts.Context(capturedContext, Guid.Parse("c48a51d0-e640-bfcd-f6f9-01ef50f527a3"));
        Check(exported["ProgramName"]!.GetValue<string>() == "PROGRAMA-TESTE.NC" && exported["Work"]!.GetValue<string>() == "PROGRAMA-TESTE.NC", "exported context includes program for explicit field and v319 program column");
        Check((await session.StatusAsync())?.State == "recording", "recording status is read from service");
        try
        {
            await session.StopAsync();
            Check(false, "initial failed end must be reported");
        }
        catch (HttpRequestException)
        {
            Check(!session.EndAccepted, "unconfirmed end remains retryable");
        }

        await session.StopAsync();
        Check(session.EndAccepted, "end can be retried successfully");
        var endBodies = requests.Where(x => x.Body.Contains("ExecutionCompleted", StringComparison.Ordinal)).Select(x => x.Body).ToArray();
        Check(endBodies.Length == 2 && endBodies[0] == endBodies[1], "end retry preserves complete payload and event identity");
        using var startJson = JsonDocument.Parse(startBodies[0]);
        using var endJson = JsonDocument.Parse(endBodies[0]);
        Check(startJson.RootElement.GetProperty("executionId").GetString() == endJson.RootElement.GetProperty("executionId").GetString(), "manual start and end belong to same execution");
        var before = requests.Count;
        await session.StopAsync();
        Check(requests.Count == before, "confirmed end is idempotent");
        try
        {
            await session.StartAsync();
            Check(false, "completed session must not restart");
        }
        catch (InvalidOperationException)
        {
            Check(true, "completed session cannot restart");
        }

        using (var notificationSession = new SimulationSession($"http://127.0.0.1:{port}", Guid.Parse("c48a51d0-e640-bfcd-f6f9-01ef50f527a3"), fixtureKey, "HISTORY.NC"))
        {
            var serviceMessages = new List<SimulationNotification>();
            notificationSession.ServiceNotificationReceived += serviceMessages.Add;
            try
            {
                await notificationSession.NotificationsAsync();
                Check(false, "failed notification page reported");
            }
            catch (HttpRequestException)
            {
                Check(true, "failed notification page reported");
            }

            var notices = await notificationSession.NotificationsAsync();
            Check(notices.Select(n => n.Detail).SequenceEqual(new[] { "First warning", "Second warning", "Final interruption" }), "notification retry retains earlier pages and same-state messages in order");
            Check(serviceMessages.Select(n => n.Id).SequenceEqual(notices.Select(n => n.Id)), "UI receives each service notification once after a successful history read");
            Check((await notificationSession.NotificationsAsync()).Count == 0, "repeated notification polling does not duplicate history");
            await notificationSession.StatusAsync();
            await notificationSession.StatusAsync();
            Check(serviceMessages.Count == 3, "status polling and empty history do not create duplicate service confirmations");
            Check(SimulatorLog.ServiceConfirmation(notificationSession.TransportName, notices[0]).StartsWith("Serviço: ", StringComparison.Ordinal), "service confirmation is concise and identifies its service origin");
        }

        if (OperatingSystem.IsWindows())
        {
            using (var interruptedSession = new SimulationSession($"http://127.0.0.1:{port}", Guid.Parse("c48a51d0-e640-bfcd-f6f9-01ef50f527a3"), fixtureKey, "INTERRUPTED.NC"))
            {
                await interruptedSession.StartAsync();
                fixtureState = "interrupted";
                Check((await interruptedSession.StatusAsync())?.State == "interrupted" && interruptedSession.Finished && !interruptedSession.EndAccepted, "service interruption ends simulator session without inventing a Driver end");
                var endCount = ends;
                await interruptedSession.StopAsync();
                Check(ends == endCount, "stopping an interrupted simulation does not send a false completion");
            }

            fixtureState = "recording";
            var oldHome = Environment.GetEnvironmentVariable("DRIVERSIMULATOR_HOME");
            try
            {
                var home = Path.Combine(root, "simulator-settings");
                Directory.CreateDirectory(home);
                Environment.SetEnvironmentVariable("DRIVERSIMULATOR_HOME", home);
                new SimulatorSettings
                {
                    ServiceUrl = "https://localhost:7243",
                    Machine = "SAVED-CNC",
                    Program = "SAVED.NC"
                }.Save(fixtureKey);
                Check(!File.ReadAllText(SimulatorSettings.SettingsPath).Contains(fixtureKey, StringComparison.Ordinal), "saved Driver key is encrypted");
                var saved = SimulatorSettings.Load();
                Check(saved.Machine == "SAVED-CNC" && saved.Program == "SAVED.NC", "machine and program are restored");
                Check(saved.ReadKey() == fixtureKey, "saved Driver key is restored for same Windows user");
                saved.Save("");
                Check(SimulatorSettings.Load().ReadKey() == "", "clearing key removes saved secret");
            }
            finally
            {
                Environment.SetEnvironmentVariable("DRIVERSIMULATOR_HOME", oldHome);
            }
        }

        await app.StopAsync();
        Console.WriteLine($"PASS: {count} DriverSimulator checks (manual lifecycle, retry identities and encrypted settings).");
    }
}
