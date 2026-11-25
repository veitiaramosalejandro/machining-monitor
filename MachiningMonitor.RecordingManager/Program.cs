using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using MachiningMonitor.RecordingManager;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();
var options = builder.Configuration.GetSection("RecordingManager").Get<ManagerOptions>() ?? new();
var workspacePath = Path.Combine(Path.GetFullPath(options.DataPath, builder.Environment.ContentRootPath), "workspace.json");
if (File.Exists(workspacePath))
{
    var workspace = Catalog.ReadObject(workspacePath);
    options.RecordingsPath = workspace["recordingsPath"]?.ToString() ?? options.RecordingsPath;
    options.ExtractedRecordingsPath = workspace["extractedRecordingsPath"]?.ToString() ?? options.ExtractedRecordingsPath;
}
options.Resolve(builder.Environment.ContentRootPath);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<Catalog>();
builder.Services.AddSingleton(new RecordingEngine(options.DataPath, options.FFmpegPath, options.ExtractedRecordingsPath, options.PowerShellPath));
builder.Services.AddSingleton<Jobs>();
builder.Services.AddSingleton<AnalysisSessions>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AnalysisSessions>());
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataPath, "keys"))).SetApplicationName("MachiningMonitor.RecordingManager");
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(cookie =>
{
    cookie.Cookie.Name = "__Host-MMRecordingManager";
    cookie.Cookie.HttpOnly = true; cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always; cookie.Cookie.SameSite = SameSiteMode.Strict;
    cookie.ExpireTimeSpan = TimeSpan.FromMinutes(options.IdleMinutes); cookie.SlidingExpiration = true;
    cookie.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    cookie.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(limiter => limiter.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
    http.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 8, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
var keyPath = Path.Combine(options.DataPath, "initial-access-key.txt");
if (!File.Exists(keyPath)) await File.WriteAllTextAsync(keyPath, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
var keyDigest = SHA256.HashData(Encoding.UTF8.GetBytes((await File.ReadAllTextAsync(keyPath)).Trim()));
var app = builder.Build();
app.Lifetime.ApplicationStopped.Register(ProcessOwner.Close);
app.Use(async (http, next) =>
{
    http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    http.Response.Headers["Referrer-Policy"] = "same-origin";
    http.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; media-src 'self' blob:; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (!http.Request.IsHttps) { http.Response.StatusCode = 400; await http.Response.WriteAsync("É necessário HTTPS."); return; }
    if (http.Request.Path.StartsWithSegments("/api"))
    {
        http.Response.Headers.CacheControl = "no-store";
        // HTTP/2 WebSockets use CONNECT. The authenticated audio route performs its
        // own exact-origin check because browser WebSocket APIs cannot add custom headers.
        var audioConnect = HttpMethods.IsConnect(http.Request.Method) && http.Request.Path.StartsWithSegments("/api/analysis") &&
            http.Request.Path.Value?.EndsWith("/audio", StringComparison.Ordinal) == true;
        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && !audioConnect)
        {
            if (http.Request.Headers["X-RecordingManager"] != "1" ||
                (http.Request.Headers.TryGetValue("Origin", out var origin) && origin.ToString() != $"{http.Request.Scheme}://{http.Request.Host}"))
            { http.Response.StatusCode = 403; return; }
        }
    }
    try { await next(); }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException or FileNotFoundException or IOException or System.Text.Json.JsonException or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception)
    {
        if (http.Response.HasStarted) throw;
        var status = error is FileNotFoundException ? 404 : error is InvalidOperationException ? 409 : 400;
        await Results.Problem(title: error.Message, statusCode: status).ExecuteAsync(http);
    }
});
app.UseStaticFiles();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter();
app.MapPost("/api/login", async (LoginRequest request, HttpContext http) =>
{
    var digest = SHA256.HashData(Encoding.UTF8.GetBytes(request.Key ?? ""));
    if (!CryptographicOperations.FixedTimeEquals(digest, keyDigest)) return Results.Unauthorized();
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "RecordingManager"), new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("N"))], CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Ok(new { });
}).RequireRateLimiting("login");
var api = app.MapGroup("/api").RequireAuthorization();
api.MapPost("/logout", async (HttpContext http) => { await http.SignOutAsync(); return Results.Ok(); });
api.MapGet("/session", () => new { name = "MachiningMonitor.RecordingManager", basis = "v138", compatibility = "PowerShell v366", port = 7445 });
api.MapGet("/libraries", () => new[] { new { id = "recordings", name = "Gravações" }, new { id = "extracted", name = "Extrações" } });
api.MapGet("/workspace", () => new { options.RecordingsPath, options.ExtractedRecordingsPath });
api.MapPut("/workspace", async (WorkspaceRequest request, Catalog catalog, RecordingEngine engine, Jobs jobs, CancellationToken token) =>
{
    var recordings = Path.GetFullPath(request.RecordingsPath);
    var extracted = Path.GetFullPath(request.ExtractedRecordingsPath);
    if (!Directory.Exists(recordings) || !Directory.Exists(extracted)) throw new ArgumentException("Escolha pastas existentes no computador do gestor.");
    Catalog.CheckLinks(recordings); Catalog.CheckLinks(extracted);
    if (recordings.Equals(extracted, StringComparison.OrdinalIgnoreCase) || recordings.StartsWith(extracted + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        extracted.StartsWith(recordings + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("As duas bibliotecas devem usar pastas separadas.");
    if (jobs.List().Any(job => job.State is "running" or "queued")) throw new InvalidOperationException("Aguarde pelo processamento antes de mudar as localizações.");
    await catalog.Gate.WaitAsync(token);
    try
    {
        var data = new JsonObject { ["recordingsPath"] = recordings, ["extractedRecordingsPath"] = extracted };
        await File.WriteAllTextAsync(workspacePath + ".tmp", data.ToJsonString(), token); File.Move(workspacePath + ".tmp", workspacePath, true);
        options.RecordingsPath = recordings; options.ExtractedRecordingsPath = extracted; engine.DestinationPath = extracted;
        return Results.Ok();
    }
    finally { catalog.Gate.Release(); }
});
api.MapGet("/libraries/{library}/trash", (string library, Catalog catalog) =>
{
    var trash = Path.Combine(catalog.Root(library), ".trash");
    if (!Directory.Exists(trash)) return Array.Empty<object>(); Catalog.CheckLinks(trash);
    return Directory.EnumerateFiles(trash, "*.json").Select(file => new { ticket = Path.GetFileNameWithoutExtension(file), name = Catalog.ReadObject(file)["name"]?.ToString() }).Cast<object>().ToArray();
});
api.MapGet("/options", () => ContractOptions.All);
api.MapGet("/libraries/{library}", (string library, Catalog catalog) => catalog.List(library));
api.MapGet("/libraries/{library}/{id}", async (string library, string id, Catalog catalog, RecordingEngine bridge, CancellationToken token) =>
{
    await catalog.Gate.WaitAsync(token);
    try
    {
        var folder = catalog.Folder(library, id); Catalog.CheckTree(folder);
        var revision = Catalog.Revision(folder);
        var detail = (await bridge.Run("inspect", folder, null, token)).AsObject();
        detail["metadata"] = Catalog.ReadObject(Path.Combine(folder, "metadata.json"));
        detail["preferences"] = Catalog.ReadObject(Path.Combine(folder, "playback.json"));
        detail["revision"] = revision;
        detail["name"] = Path.GetFileName(folder); detail["active"] = Catalog.Active(folder);
        detail["projections"] = RecordingTimeline.Build(id, detail["contexts"]![0]!["context"]!.AsObject(), detail["events"]!.AsArray());
        return Results.Json(detail);
    }
    finally { catalog.Gate.Release(); }
});
api.MapGet("/libraries/{library}/{id}/tracks", async (string library, string id, Catalog catalog, CancellationToken token) => await catalog.Tracks(library, id, token));
api.MapGet("/libraries/{library}/{id}/media/{name}", (string library, string id, string name, Catalog catalog) =>
{
    var path = catalog.MediaFile(catalog.Folder(library, id), name);
    return Results.File(path, Path.GetExtension(path).ToLowerInvariant() switch { ".wav" => "audio/wav", ".mkv" => "video/x-matroska", _ => "video/mp4" }, enableRangeProcessing: true);
});
api.MapGet("/libraries/{library}/{id}/download/{name}", (string library, string id, string name, Catalog catalog) =>
{
    var folder = catalog.Folder(library, id); Catalog.CheckTree(folder);
    var path = name is "metadata.json" or "events.json" or "contexts.json" or "playback.json" or "audio_alignment.json" or "recording.log"
        ? Path.Combine(folder, name) : catalog.MediaFile(folder, name);
    return Results.File(path, "application/octet-stream", name, enableRangeProcessing: true);
});
api.MapPost("/libraries/{library}/{id}/rename", async (string library, string id, RenameRequest request, Catalog catalog, AnalysisSessions analysis, CancellationToken token) =>
{
    await catalog.Gate.WaitAsync(token);
    try { var folder = catalog.Folder(library, id); if (analysis.UsesFolder(folder)) throw new InvalidOperationException("Desative a análise desta gravação antes de a renomear."); catalog.RequireWritable(folder); Catalog.CheckRevision(folder, request.Revision);
        Catalog.CheckName(request.Name); var target = Path.Combine(catalog.Root(library), request.Name);
        if (Directory.Exists(target) || File.Exists(target)) throw new InvalidOperationException("Já existe uma gravação com esse nome.");
        Directory.Move(folder, target); return Results.Ok(new { id = Catalog.Encode(request.Name) }); }
    finally { catalog.Gate.Release(); }
});
api.MapPost("/libraries/{library}/{id}/delete", async (string library, string id, DeleteRequest request, Catalog catalog, AnalysisSessions analysis, CancellationToken token) =>
{
    await catalog.Gate.WaitAsync(token);
    try { var folder = catalog.Folder(library, id); if (analysis.UsesFolder(folder)) throw new InvalidOperationException("Desative a análise desta gravação antes de a eliminar."); catalog.RequireWritable(folder); Catalog.CheckRevision(folder, request.Revision);
        if (request.Name != Path.GetFileName(folder)) throw new ArgumentException("Confirme o nome da gravação.");
        // Reversible removal: keep the complete recording in an adjacent trash directory.
        var trash = Path.Combine(catalog.Root(library), ".trash"); Directory.CreateDirectory(trash); Catalog.CheckLinks(trash);
        var ticket = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N");
        var target = Path.Combine(trash, ticket); Directory.Move(folder, target);
        await File.WriteAllTextAsync(Path.Combine(trash, ticket + ".json"), new JsonObject { ["name"] = request.Name }.ToJsonString(), token);
        return Results.Ok(new { ticket }); }
    finally { catalog.Gate.Release(); }
});
api.MapPost("/libraries/{library}/restore/{ticket}", async (string library, string ticket, Catalog catalog, CancellationToken token) =>
{
    if (!System.Text.RegularExpressions.Regex.IsMatch(ticket, @"^\d{14}-[a-f0-9]{32}$")) throw new ArgumentException("Identificador inválido.");
    await catalog.Gate.WaitAsync(token);
    try { var trash = Path.Combine(catalog.Root(library), ".trash"); Catalog.CheckLinks(trash);
        var folder = Path.Combine(trash, ticket); Catalog.CheckTree(folder);
        var name = Catalog.ReadObject(folder + ".json")["name"]?.ToString() ?? throw new ArgumentException("Nome em falta.");
        Catalog.CheckName(name); var target = Path.Combine(catalog.Root(library), name);
        Directory.Move(folder, target); File.Delete(folder + ".json"); return Results.Ok(); }
    finally { catalog.Gate.Release(); }
});
api.MapPut("/libraries/{library}/{id}/{kind}", async (string library, string id, string kind, SaveRequest request, Catalog catalog, RecordingEngine bridge, CancellationToken token) =>
{
    if (kind is not ("events" or "contexts" or "preferences" or "filters")) throw new ArgumentException("Editor inválido.");
    await catalog.Gate.WaitAsync(token);
    try
    {
        var folder = catalog.Folder(library, id); catalog.RequireWritable(folder); Catalog.CheckRevision(folder, request.Revision);
        if (kind == "preferences")
        {
            var target = Path.Combine(folder, "playback.json"); var old = Catalog.ReadObject(target);
            foreach (var field in request.Payload) old[field.Key] = field.Value?.DeepClone();
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(temp, old.ToJsonString(new() { WriteIndented = true }), token);
            if (File.Exists(target)) File.Copy(target, target + ".bak", true); File.Move(temp, target, true);
        }
        else await bridge.Run(kind, folder, request.Payload, token);
        return Results.Ok(new { revision = Catalog.Revision(folder) });
    }
    finally { catalog.Gate.Release(); }
});
api.MapPost("/libraries/{library}/{id}/jobs/{kind}", (string library, string id, string kind, SaveRequest request, Catalog catalog, RecordingEngine bridge, Jobs jobs) =>
{
    if (kind is not ("extract" or "align")) throw new ArgumentException("Operação inválida.");
    var folder = catalog.Folder(library, id); catalog.RequireWritable(folder); Catalog.CheckRevision(folder, request.Revision);
    ManagerJob? queued = null;
    queued = jobs.Start(kind, async token =>
    {
        await catalog.Gate.WaitAsync(token);
        try { catalog.RequireWritable(folder); Catalog.CheckRevision(folder, request.Revision); return await bridge.Run(kind, folder, request.Payload, token, progress =>
            { if (queued is not null) { queued.Progress = Math.Clamp((int)Catalog.Number(progress["Percent"]), 0, 100); queued.Message = progress["Text"]?.ToString(); } }); }
        finally { catalog.Gate.Release(); }
    });
    return Results.Accepted("/api/jobs", queued);
});
api.MapGet("/jobs", (Jobs jobs) => jobs.List());
api.MapPost("/jobs/{id}/cancel", (string id, Jobs jobs) => { jobs.Cancel(id); return Results.Ok(); });
api.MapPost("/libraries/{library}/{id}/analysis", async (string library, string id, AnalysisSettings request, HttpContext http, AnalysisSessions analysis, CancellationToken token) =>
    await analysis.Start(library, id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, request, token));
api.MapGet("/analysis/{id:guid}", (Guid id, HttpContext http, AnalysisSessions analysis) => analysis.Status(id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
api.MapMethods("/analysis/{id:guid}/audio", ["GET", "CONNECT"], async (Guid id, HttpContext http, AnalysisSessions analysis) =>
{
    if (!http.WebSockets.IsWebSocketRequest || http.Request.Headers.Origin.ToString() != $"https://{http.Request.Host}")
    { http.Response.StatusCode = 403; return; }
    analysis.Status(id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    using var socket = await http.WebSockets.AcceptWebSocketAsync();
    await analysis.ReceiveAudio(id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, socket, http.RequestAborted);
});
api.MapPost("/analysis/{id:guid}/position", (Guid id, AnalysisPosition request, HttpContext http, AnalysisSessions analysis) =>
{ analysis.Update(id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, request); return Results.Ok(); });
api.MapPost("/analysis/{id:guid}/stop", async (Guid id, HttpContext http, AnalysisSessions analysis) =>
{ await analysis.Stop(id, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!); return Results.Ok(); });
app.MapFallbackToFile("index.html");
app.Run();

/// <summary>Carries the local manager access key for browser session creation.</summary>
public sealed record LoginRequest(string? Key);

/// <summary>Carries a replacement directory name and the editor's expected recording revision.</summary>
public sealed record RenameRequest(string Name, string Revision);

/// <summary>Carries the explicit recording-name confirmation and expected revision for recoverable removal.</summary>
public sealed record DeleteRequest(string Name, string Revision);

/// <summary>Carries editable recording data and its optimistic concurrency revision.</summary>
public sealed record SaveRequest(string Revision, JsonObject Payload);

/// <summary>Carries existing server-side library paths selected by the manager administrator.</summary>
public sealed record WorkspaceRequest(string RecordingsPath, string ExtractedRecordingsPath);

/// <summary>Provides the independent HTTPS application entry point.</summary>
public partial class Program;
