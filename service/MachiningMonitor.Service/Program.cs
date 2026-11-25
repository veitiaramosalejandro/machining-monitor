// Module: Program.cs
// Bootstraps configuration, service hosting, SQL initialization, authentication, ingestion endpoints, and diagnostics.
using System.Text.Json.Serialization;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using MachiningMonitor.Service.Recording;

var initializeDatabase = args.Contains("--initialize-database", StringComparer.Ordinal);
var writeSqlScript = args.Contains("--write-sql-script", StringComparer.Ordinal);
var prepareLocalData = args.Contains("--prepare-local-data", StringComparer.Ordinal);
var hostArgs = args.Where(x => x is not ("--initialize-database" or "--write-sql-script" or "--prepare-local-data")).ToArray();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = hostArgs, ContentRootPath = AppContext.BaseDirectory, EnvironmentName = prepareLocalData ? Environments.Production : null });
// A service may have a different working directory from the executable directory.
builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json"), optional: true).AddEnvironmentVariables();
if (!writeSqlScript)
    PersistentSettings.Configure(builder.Configuration);
if (!writeSqlScript)
    MachineIdentityUpgrade.Validate(builder.Configuration);
if (prepareLocalData)
{
    // The installer prepares settings without starting workers or creating a DPAPI key ring under the installer account.
    Console.WriteLine("Local data prepared: " + PersistentSettings.Root);
    return;
}

builder.Services.AddWindowsService(options => options.ServiceName = "MachiningMonitor");
builder.Services.AddSystemd();
builder.Logging.ClearProviders();
builder.Logging.AddProvider(new RollingFileLoggerProvider(Path.Combine(PersistentSettings.Root, "logs")));
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
    options.UseUtcTimestamp = true;
});
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1024 * 1024);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    options.SerializerOptions.TypeInfoResolver = MachiningContextCompatibility.CreateResolver();
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi(ApiSwagger.Configure);
builder.Services.AddOptions<IngestionOptions>().BindConfiguration("Ingestion").Validate(x => !string.IsNullOrWhiteSpace(x.DataDirectory) && x.MaximumPendingMessages > 0 && x.DeliveryIntervalSeconds is >= 1 and <= 3600 && x.BatchSize is >= 1 and <= 1000, "Invalid ingestion settings.").ValidateOnStart();
var connectionString = builder.Configuration.GetConnectionString("MachiningMonitor");
builder.Services.AddDbContextFactory<MonitorDbContext>(options => options.UseSqlServer(connectionString, sql => sql.CommandTimeout(10).EnableRetryOnFailure(2, TimeSpan.FromSeconds(2), null)));
// Exports the same complete, empty-database creation script distributed with the source package.
if (writeSqlScript)
{
    Console.Write(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "database", "001_CreateMachiningMonitor.sql")));
    return;
}

if (initializeDatabase)
{
    if (string.IsNullOrWhiteSpace(connectionString))
        throw new InvalidOperationException("Configure ConnectionStrings:MachiningMonitor first.");
    await using var db = new MonitorDbContext(new DbContextOptionsBuilder<MonitorDbContext>().UseSqlServer(connectionString).Options);
    await db.Database.MigrateAsync();
    Console.WriteLine("MachiningMonitor SQL schema initialized successfully.");
    return;
}

builder.Services.AddOptions<SecurityOptions>().BindConfiguration("Security").Validate(ApiSecurity.IsValid, "Configure at least one named API client with a SHA-256 key hash, authorized machines and valid quality sources.").ValidateOnStart();
builder.Services.AddSingleton<WebAdministration>();
builder.Services.AddSingleton<LocalInbox>();
builder.Services.AddSingleton<IngestionService>();
// The same singleton serves the TCP worker and send endpoint, avoiding two independent listeners.
builder.Services.Configure<DriverSocketOptions>(builder.Configuration.GetSection("DriverSocket"));
builder.Services.AddSingleton<DriverSocketServer>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<DriverSocketServer>());
var keyDirectory = Path.Combine(Path.GetFullPath(builder.Configuration["Ingestion:DataDirectory"] ?? Path.Combine(PersistentSettings.Root, "data"), AppContext.BaseDirectory), "keys");
var protection = builder.Services.AddDataProtection().SetApplicationName("MachiningMonitor").PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
if (OperatingSystem.IsWindows())
    protection.ProtectKeysWithDpapi();
builder.Services.AddOptions<RecordingOptions>().BindConfiguration("Recording") // Resolve from the EXE directory even when the Windows service starts in System32.
.PostConfigure(options => RecordingTools.Configure(options, AppContext.BaseDirectory)).Validate(x => !string.IsNullOrWhiteSpace(x.FFmpegPath) && x.StartupTimeoutSeconds is >= 5 and <= 300 && x.StopTimeoutSeconds is >= 1 and <= 120 && x.MaximumStartAgeSeconds is >= 1 and <= 300 && x.AudioBufferMilliseconds is >= 0 and <= 2000, "Invalid recording settings.").ValidateOnStart();
builder.Services.AddSingleton<RecordingConfigurationStore>();
builder.Services.AddSingleton<RecordingJournal>();
builder.Services.AddSingleton<AnalysisCoordinator>();
builder.Services.AddHostedService(p => p.GetRequiredService<AnalysisCoordinator>());
builder.Services.AddHostedService<RecordingWorker>();
builder.Services.Configure<HostOptions>(x => x.ShutdownTimeout = TimeSpan.FromSeconds(150));
builder.Services.AddSingleton<SqlStore>();
builder.Services.AddSingleton<DeliveryHealth>();
builder.Services.AddHostedService<DeliveryWorker>();
var app = builder.Build();
AnalysisCoordinator.Map(app);
DriverSocketServer.Map(app);
// Converts request binding errors and unexpected failures into consistent, non-sensitive problem responses.
app.UseExceptionHandler(handler => handler.Run(context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    return Results.Problem(statusCode: error is BadHttpRequestException bad ? bad.StatusCode : 500, title: error is BadHttpRequestException ? "Invalid request body." : "The request could not be completed.").ExecuteAsync(context);
}));
// Authenticates requests before their endpoints deserialize and accept CNC payloads.
app.Use((context, next) => ApiSecurity.AuthenticateAsync(context, next, app.Services.GetRequiredService<IOptions<SecurityOptions>>().Value, app.Environment.IsDevelopment(), app.Services.GetRequiredService<WebAdministration>()));
// Reports process liveness without requiring database access or an API key.
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" }));
// Reports SQL availability and queue counts scoped to the authenticated client's machines.
app.MapGet("/health/ready", async (LocalInbox inbox, IDbContextFactory<MonitorDbContext> factory, DeliveryHealth health, HttpContext http, CancellationToken token) =>
{
    // A machine-scoped client can see only its own queue statistics.
    var client = ApiSecurity.Client(http);
    var counts = inbox.Counts(client.MachineIds);
    try
    {
        await using var db = await factory.CreateDbContextAsync(token);
        await db.Messages.AsNoTracking().Select(x => x.MessageId).Take(1).ToListAsync(token);
        var degraded = counts["blocked"] > 0;
        return Results.Json(new { status = degraded ? "degraded" : "ready", sqlServer = "available", queue = counts, delivery = health.Snapshot() }, statusCode: degraded ? 503 : 200);
    }
    catch (OperationCanceledException)when (token.IsCancellationRequested)
    {
        throw;
    }
    catch
    {
        return Results.Json(new { status = "degraded", sqlServer = "unavailable", queue = counts, delivery = health.Snapshot() }, statusCode: 503);
    }
});
var api = app.MapGroup("/api/v6");
app.MapRecordingEndpoints();
WebAdministration.Map(app);
// Receives a complete context snapshot through the shared durable acceptance pipeline.
api.MapPost("/contexts", (MachiningContext context, HttpContext http, IngestionService ingestion, CancellationToken token) => ReceiveAsync(context, http, ingestion, token)).WithName("ReceiveContext").WithSummary("Durably accept a complete CNC context snapshot.").Produces<MessageReceipt>(202).Produces<MessageReceipt>(200).ProducesValidationProblem().ProducesProblem(401).ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
// Receives a typed machining occurrence through the same validation and persistence pipeline.
api.MapPost("/events", (MachiningEvent item, HttpContext http, IngestionService ingestion, CancellationToken token) => ReceiveAsync(item, http, ingestion, token)).WithName("ReceiveEvent").WithSummary("Durably accept a CNC occurrence or quality change.").Produces<MessageReceipt>(202).Produces<MessageReceipt>(200).ProducesValidationProblem().ProducesProblem(401).ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
// Returns a retained delivery receipt only when its machine belongs to the authenticated client.
api.MapGet("/messages/{id:guid}", (Guid id, HttpContext http, LocalInbox inbox) =>
{
    var receipt = inbox.Find(id);
    if (receipt is null || !ApiSecurity.CanAccess(ApiSecurity.Client(http), receipt.Message.MachineId))
        return Results.NotFound();
    return Results.Ok(ToReceipt(receipt));
}).WithName("GetMessageReceipt").WithSummary("Read local queue or SQL delivery status; does not indicate recording state.");
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    // Serves the local API test console only in the development environment.
    app.UseSwaggerUI(options =>
    {
        options.RoutePrefix = "docs";
        options.SwaggerEndpoint("../openapi/v1.json", "MachiningMonitor API — contracts v6");
        options.DocumentTitle = "MachiningMonitor API";
        options.DisplayRequestDuration();
    });
    app.MapGet("/docs/console", () => Results.Content(ApiDocumentation.Html, "text/html")).ExcludeFromDescription();
}

// Live delivery only: 202 means queued to connected sockets, not durably delivered or executed.
api.MapPost("/drivers/{machine:guid}/send", (Guid machine, System.Text.Json.JsonElement data, HttpContext http, DriverSocketServer sockets) =>
{
    // Only administrators explicitly authorized for this machine may originate data for the Driver.
    var client = ApiSecurity.Client(http);
    if (!client.CanConfigureRecording || !ApiSecurity.CanAccess(client, machine)) return Results.Problem(statusCode: 403, title: "An authorized machine administrator is required.");
    if (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(data).Length > 65536) return Results.Problem(statusCode: 413, title: "Live data is limited to 64 KiB.");
    var count = sockets.Send(machine, data);
    return count == 0 ? Results.Problem(statusCode: 409, title: "No authenticated Driver is connected.") : Results.Json(new { connections = count, durable = false }, statusCode: 202);
});
await app.RunAsync();
// Validates and authorizes a context or event, then returns a receipt only after durable local acceptance.
// Converts identity conflicts, full capacity, and storage failures into explicit HTTP problem responses.
// Summary: Validates the incoming contract, persists it in the local inbox and returns its durable receipt.
static async Task<IResult> ReceiveAsync(object contract, HttpContext http, IngestionService ingestion, CancellationToken token)
{
    // HTTP adapter: preserves status codes, receipt bodies, Location, and Retry-After used by existing Drivers.
    var result = await ingestion.ReceiveAsync(contract, ApiSecurity.Client(http), token);
    if (result.Errors is not null) return Results.ValidationProblem(result.Errors);
    if (result.Receipt is not null)
    {
        http.Response.Headers.Location = $"/api/v6/messages/{result.Receipt.MessageId}";
        return Results.Json(result.Receipt, statusCode: result.Code);
    }
    if (result.Code == 503) http.Response.Headers.RetryAfter = "10";
    return Results.Problem(statusCode: result.Code, title: result.Title);
}
// Projects an internal inbox receipt into the public acknowledgment without exposing the CNC payload.
// Summary: Maps local inbox acceptance state into the public acknowledgment returned to the Driver.
static MessageReceipt ToReceipt(LocalReceipt receipt) => new(receipt.Message.MessageId, receipt.State, receipt.Duplicate, receipt.Message.ReceivedAtUtc);

/// <summary>Returns the immutable message identity, delivery status, retry indicator, and original receipt time.</summary>
public sealed record MessageReceipt(Guid MessageId, string Status, bool Duplicate, DateTimeOffset ReceivedAtUtc);

/// <summary>Exposes the service entry point as a public type for hosting and integration tooling.</summary>
public partial class Program;
