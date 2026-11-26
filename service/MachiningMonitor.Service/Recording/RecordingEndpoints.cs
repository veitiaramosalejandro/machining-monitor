// Module: RecordingEndpoints.cs
// HTTP routes for configuration, recording status, notifications and queries; enforce machine authorization before exposing data.
namespace MachiningMonitor.Service.Recording;

/// <summary>
/// Maps the authenticated recording configuration, diagnostics and history endpoints used by the service
/// settings page.
/// </summary>
public static class RecordingEndpoints
{

    /// <summary>
    /// Carries explicit confirmation before hiding completed executions from the recent list.
    /// </summary>
    public sealed record ClearRecentRequest(bool Confirm);

    /// <summary>Registers configuration, source checks, status, notifications and recording-list HTTP endpoints.</summary>
    public static void MapRecordingEndpoints(this WebApplication app)
    {
        // Authorize each operation for its machine and return public configuration snapshots rather than stored secrets.
        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/settings" || context.Request.Path == "/recording" || context.Request.Path.StartsWithSegments("/api/recording"))
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' blob:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
            }

            await next(context);
        });
        app.MapGet("/recording", (HttpContext http) => Results.Redirect("/settings" + http.Request.QueryString));
        app.MapGet("/settings", () => Results.Content(RecordingPage.Html, "text/html; charset=utf-8"));
        app.MapGet("/api/recording/machines", (HttpContext http, RecordingConfigurationStore store) =>
        {
            var client = ApiSecurity.Client(http);
            return Results.Ok(new { machines = client.MachineIds, canConfigure = client.CanConfigureRecording, machineNames = client.MachineIds.ToDictionary(id => id.ToString("D"), id => store.Read(id).MachineName) });
        });
        app.MapGet("/api/recording/executions", (HttpContext http, RecordingJournal journal) => Results.Ok(journal.Recent(ApiSecurity.Client(http).MachineIds)));
        app.MapGet("/api/recording/execution/{machine}/{execution}", (Guid machine, string execution, HttpContext http, RecordingJournal journal) =>
        {
            if (!ApiSecurity.CanAccess(ApiSecurity.Client(http), machine))
                return Results.StatusCode(403);
            var record = journal.Find(machine, execution);
            return record is null ? Results.NotFound() : Results.Ok(record);
        });
        app.MapGet("/api/recording/notifications/{machine}/{execution}", (Guid machine, string execution, long? after, int? limit, HttpContext http, RecordingJournal journal) =>
        {
            if (!ApiSecurity.CanAccess(ApiSecurity.Client(http), machine))
                return Results.StatusCode(403);
            var cursor = after ?? 0;
            var pageSize = limit ?? 100;
            if (cursor < 0 || pageSize is < 1 or > 200)
                return Results.Problem(statusCode: 400, title: "Cursor ou tamanho de página inválido.");
            if (journal.Find(machine, execution)is null)
                return Results.NotFound();
            var items = journal.Notifications(machine, execution, cursor, pageSize + 1);
            var more = items.Count > pageSize;
            if (more)
                items.RemoveAt(items.Count - 1);
            return Results.Ok(new { items, nextCursor = items.Count > 0 ? items[^1].Id : cursor, hasMore = more });
        });
        app.MapGet("/api/recording/log/{machine}/{execution}", async (Guid machine, string execution, HttpContext http, RecordingJournal journal, CancellationToken token) =>
        {
            if (!Authorized(http, machine))
                return Results.Problem(statusCode: 403, title: "Permissão de configuração necessária.");
            var record = journal.Find(machine, execution);
            if (record?.Folder is null)
                return Results.Problem(statusCode: 404, title: "O log desta gravação não está disponível.");
            try
            {
                var log = await RecordingLog.Read(Path.Combine(record.Folder, "ffmpeg.log"), token);
                return Results.Ok(new { text = log.Text, truncated = log.Truncated });
            }
            catch (Exception error)when (error is IOException or UnauthorizedAccessException)
            {
                return Results.Problem(statusCode: 404, title: "O log desta gravação não está disponível.");
            }
        });
        app.MapPost("/api/recording/executions/{machine}/clear", (Guid machine, ClearRecentRequest request, HttpContext http, RecordingJournal journal) =>
        {
            if (!Authorized(http, machine))
                return Results.Problem(statusCode: 403, title: "Permissão de configuração necessária.");
            if (!request.Confirm)
                return Results.Problem(statusCode: 400, title: "Confirme a limpeza da lista de execuções recentes.");
            return Results.Ok(new { removed = journal.ClearRecent(machine) });
        });
        app.MapGet("/api/recording/configuration/{machine}", (Guid machine, HttpContext http, RecordingConfigurationStore store) =>
        {
            if (!Authorized(http, machine))
                return Results.Problem(statusCode: 403, title: "Permissão de configuração necessária.");
            return Results.Ok(store.Read(machine));
        });
        app.MapGet("/api/recording/configuration-export/{machine}", (Guid machine, HttpContext http, RecordingConfigurationStore store) =>
        {
            if (!Authorized(http, machine))
                return Results.StatusCode(403);
            return Results.Ok(RecordingConfigurationTransfer.Export(machine, store.Read(machine)));
        });
        app.MapPost("/api/recording/configuration-export/{machine}", (Guid machine, MachineRecordingConfiguration draft, HttpContext http) =>
        {
            if (!Authorized(http, machine)) return Results.StatusCode(403);
            try { draft.Validate(); return Results.Ok(RecordingConfigurationTransfer.Export(machine, draft)); }
            catch (ArgumentException error) { return Results.Problem(statusCode: 400, title: error.Message); }
        });
        app.MapPost("/api/recording/configuration-import/preview", (RecordingConfigurationFile file, HttpContext http, RecordingConfigurationStore store) =>
        {
            var client = ApiSecurity.Client(http);
            if (!client.CanConfigureRecording)
                return Results.StatusCode(403);
            try
            {
                var draft = RecordingConfigurationTransfer.Prepare(file);
                var exists = client.MachineIds.Contains(file.MachineId);
                if (exists) draft.MachineName = store.Read(file.MachineId).MachineName;
                return Results.Ok(new { machineId = file.MachineId, machineName = draft.MachineName, exists, revision = exists ? (long? )store.Read(file.MachineId).Revision : null, recordingsDirectory = draft.RecordingsDirectory, cameraCount = draft.Cameras.Count, audioProfileCount = draft.AudioRtspProfiles.Count });
            }
            catch (Exception error)when (error is ArgumentException or System.Text.Json.JsonException or UriFormatException)
            {
                return Results.Problem(statusCode: 400, title: "O ficheiro de configuração é inválido ou incompatível.");
            }
        });
        app.MapPost("/api/recording/configuration-import", (RecordingConfigurationImport request, HttpContext http, WebAdministration administration, RecordingConfigurationStore store, RecordingJournal journal) =>
        {
            try
            {
                return administration.ImportConfiguration(http, request, store, journal);
            }
            catch (ConfigurationConflictException)
            {
                return Results.Problem(statusCode: 409, title: "A configuração mudou. Reveja a importação antes de substituir.");
            }
            catch (Exception error)when (error is ArgumentException or System.Text.Json.JsonException or UriFormatException)
            {
                return Results.Problem(statusCode: 400, title: "O ficheiro de configuração é inválido ou incompatível.");
            }
        });
        app.MapPost("/api/recording/check-sources/{machine}", async (Guid machine, string? source, MachineRecordingConfiguration config, HttpContext http, RecordingConfigurationStore store, AnalysisCoordinator analysis, RecordingJournal journal, Microsoft.Extensions.Options.IOptions<RecordingOptions> options, CancellationToken token) =>
        {
            if (!Authorized(http, machine))
                return Results.Problem(statusCode: 403, title: "Permissão de configuração necessária.");
            if (journal.All([machine]).Any(e => e.State is "starting" or "recording" or "stopping"))
                return Results.Problem(statusCode: 409, title: "Aguarde o fim da gravação desta máquina antes de verificar as fontes.");
            try
            {
                var snapshot = store.ForSourceCheck(machine, config, source);
                // A normal broadcast has no analysis session and uses its configured credentials.
                // Use configured access when supplied; a token is a fallback for profiles without a password.
                if (source == "recorded-audio" && string.IsNullOrEmpty(snapshot.AudioRtspPassword))
                    analysis.ApplyPlaybackSourceCredentials(machine, snapshot);
                var results = await RecordingSources.Check(options.Value.FFmpegPath, snapshot, options.Value.AudioBufferMilliseconds, token);
                if (token.IsCancellationRequested)
                    return Results.StatusCode(499);
                return results is null ? Results.Problem(statusCode: 409, title: "Já existe uma verificação de fontes em curso. Aguarde e tente novamente.") : Results.Ok(new { sources = results });
            }
            catch (ArgumentException error)
            {
                return Results.Problem(statusCode: 400, title: error.Message);
            }
        });
        app.MapPut("/api/recording/configuration/{machine}", (Guid machine, MachineRecordingConfiguration config, HttpContext http, RecordingConfigurationStore store, AnalysisCoordinator analysis) =>
        {
            if (!Authorized(http, machine))
                return Results.Problem(statusCode: 403, title: "Permissão de configuração necessária.");
            try
            {
                var saved = store.Save(machine, config);
                analysis.ConfigurationChanged(machine, saved.AnalyzerPlaybackEnabled);
                return Results.Ok(saved);
            }
            catch (ConfigurationConflictException)
            {
                return Results.Problem(statusCode: 409, title: "A configuração mudou. Recarregue antes de guardar.");
            }
            catch (ArgumentException error)
            {
                return Results.Problem(statusCode: 400, title: error.Message);
            }
        });
    }

    /// <summary>Requires both configuration authority and access to the requested permanent machine GUID.</summary>
    private static bool Authorized(HttpContext http, Guid machine) => ApiSecurity.Client(http).CanConfigureRecording && ApiSecurity.CanAccess(ApiSecurity.Client(http), machine);
}
