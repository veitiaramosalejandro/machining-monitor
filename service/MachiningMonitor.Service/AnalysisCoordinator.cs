using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Persistence;
using MachiningMonitor.Service.Recording;

namespace MachiningMonitor.Service;

// Recorded data never enters the production inbox or the recording worker.
// Acknowledgments mean the Analyzer accepted the command; network failures remain retryable.

/// <summary>Routes Driver and playback analysis through Service-owned authenticated Analyzer channels.</summary>
public sealed class AnalysisCoordinator(LocalInbox inbox, RecordingConfigurationStore configurations,
    RecordingJournal journal, ILogger<AnalysisCoordinator> logger, DriverSocketServer? deviceSockets = null, WebAdministration? administration=null) : BackgroundService
{

    /// <summary>Stores Service-owned analysis routing and session lifecycle state.</summary>
    private sealed class Session(AnalysisStart start, string host, int port, string owner, string certificate = "")
    {
        public AnalysisStart Start { get; } = start;
        public DateTimeOffset OpenedAtUtc { get; } = DateTimeOffset.UtcNow;
        public string Host { get; } = host;
        public int Port { get; } = port;
        public string Owner { get; } = owner;
        public string Certificate { get; } = certificate;
        public bool CompletionPending { get; set; }
        public DateTimeOffset? CompletionDeadline { get; set; }
        public bool FinalContextAcknowledged { get; set; }
        public long Sequence { get; set; }
        public MachiningContext? LastPlaybackContext { get; set; }
        public MachiningContext? SubmittedPlaybackContext { get; set; }
        public long SubmittedPlaybackSequence { get; set; }
        public double PlaybackPosition { get; set; }
        public MachiningContext? FinalPlaybackContext { get; set; }
        public PlaybackDeviceDelivery PlaybackDevices { get; } = new();
        public DateTimeOffset Lease { get; set; } = DateTimeOffset.UtcNow.AddSeconds(20);
        public DateTimeOffset Expires { get; set; } = DateTimeOffset.MaxValue;
        public Guid DriverSessionId { get; set; }
        public CancellationTokenSource Pending { get; } = new();
        public SemaphoreSlim Gate { get; } = new(1);
        public DateTimeOffset Renewed { get; set; } = DateTimeOffset.UtcNow;
    }
    private readonly SemaphoreSlim gate = new(1);
    private readonly ConcurrentDictionary<Guid, Session> sessions = new();
    private readonly ConcurrentDictionary<Guid, (Guid Machine, string Owner, DateTimeOffset At)> stopped = new();
    private readonly ConcurrentDictionary<(Guid Machine, string Host, int Port, string Pin, bool Priority), AnalyzerConnection> channels = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> playbackProbes = new();
    private readonly Dictionary<(Guid Machine, Guid Driver, string? Execution), MachiningContext> latestContexts = [];
    private long cursor;

    /// <summary>Resolves the serialized Analyzer connection owned exclusively by the Service.</summary>
    private AnalyzerConnection Channel(Guid machine, string host, int port, string pin, bool priority = false) =>
        channels.GetOrAdd((machine, host, port, pin, priority), key => new(key.Host, key.Port, key.Pin, administration is null?null:()=>administration.Clients().SelectMany(c=>c.MachineIds).Distinct().Order().Select(id=>new AnalysisMachine(id,configurations.Read(id).MachineName)).ToArray()));

    /// <summary>Sends an ordered analysis command through the Service-owned channel.</summary>
    private async Task<bool> Send(Session session, string type, object payload, CancellationToken token, bool finishing = false)
    {
        var playback = session.Start.Origin == "RecordingManager";
        var config = configurations.Read(session.Start.MachineId);
        // Device delivery uses its existing authenticated socket and must not wait
        // for an Analyzer connection, audio availability or protocol acknowledgment.
        if (type == "analysis.data" && !playback) deviceSockets?.SendControlDeviceData(session.Start.MachineId, JsonSerializer.SerializeToElement(payload, SocketProtocol.Json), playback);
        if (!(playback ? config.AnalyzerPlaybackEnabled : config.AnalyzerRealtimeEnabled)) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, type == AnalysisProtocol.Stop || finishing ? CancellationToken.None : session.Pending.Token);
        var channel = Channel(session.Start.MachineId, session.Host, session.Port, session.Certificate, type == AnalysisProtocol.Stop || finishing);
        try {
            var accepted = await channel.Send(type, payload, deadline.Token, type == AnalysisProtocol.Stop ? null : finishing ? session.Start with { WaitForAudio = false } : session.Start, requireAudio: !finishing);
            return accepted;
        }
        catch (Exception e) when (type == AnalysisProtocol.Stop && !deadline.IsCancellationRequested && e is IOException or SocketException)
        {
            // Stop is idempotent. Recover an idle priority connection once without
            // putting stop behind the data channel or reviving the session.
            return await channel.Send(type, payload, deadline.Token);
        }
    }

    /// <summary>Checks the configured playback analysis channels without starting a recording session.</summary>
    private async Task Prepare(Guid machine, CancellationToken token)
    {
        var config = configurations.Read(machine);
        if (!config.AnalyzerPlaybackEnabled && !config.ControlDevicePlaybackEnabled) throw new InvalidOperationException("Playback data delivery disabled.");
        if (!config.AnalyzerPlaybackEnabled) return;
        configurations.ApplyAnalyzerService(config);
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
        playbackProbes.AddOrUpdate(machine, probe, (_, old) => { old.Cancel(); return probe; });
        try
        {
            await Task.WhenAll(
                Channel(machine, config.AnalyzerHost, config.AnalyzerPort, config.AnalyzerCertificateSha256).Send("analysis.ping", new { }, probe.Token),
                Channel(machine, config.AnalyzerHost, config.AnalyzerPort, config.AnalyzerCertificateSha256, true).Send("analysis.ping", new { }, probe.Token));
        }
        finally { playbackProbes.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(machine, probe)); }
    }

    /// <summary>Cancels obsolete playback preparation after analysis configuration changes.</summary>
    public void ConfigurationChanged(Guid machine, bool playbackEnabled)
    {
        if (!playbackEnabled && playbackProbes.TryRemove(machine, out var probe))
        {
            probe.Cancel();
        }
    }

    /// <summary>Applies the active playback credentials only to a matching machine and selected broadcast URL.</summary>
    public bool ApplyPlaybackSourceCredentials(Guid machine, MachineRecordingConfiguration snapshot)
    {
        var now = DateTimeOffset.UtcNow;
        var session = sessions.Values
            .Where(s => s.Start.MachineId == machine && s.Start.Origin == "RecordingManager"
                && s.Expires > now && s.Lease > now && !s.Pending.IsCancellationRequested
                && !stopped.ContainsKey(s.Start.SessionId)
                && Uri.TryCreate(s.Start.Url, UriKind.Absolute, out var activeUrl)
                && Uri.TryCreate(snapshot.AudioRtspUrl, UriKind.Absolute, out var selectedUrl)
                && activeUrl.Equals(selectedUrl))
            .OrderByDescending(s => s.Lease).FirstOrDefault();
        if (session is null) return false;
        snapshot.AudioRtspUsername = session.Start.Username;
        snapshot.AudioRtspPassword = session.Start.Password;
        return true;
    }

    /// <summary>Carries a draft Analyzer destination used only by the Service connection check.</summary>
    // Revision is accepted for already open v174/v175 pages, but a probe never saves settings.
    public sealed record AnalyzerProbeRequest(string Host, int Port, string CertificateSha256, long Revision = 0);

    /// <summary>Registers the Service analysis preparation, playback, and explicit-stop HTTP endpoints.</summary>
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/recording/analyzer-service", (HttpContext http, RecordingConfigurationStore store) =>
            ApiSecurity.Client(http).CanConfigureRecording ? Results.Ok(store.ReadAnalyzerService()) : Results.StatusCode(403));
        app.MapPut("/api/recording/analyzer-service", (HttpContext http, AnalyzerServiceConfiguration settings, RecordingConfigurationStore store) =>
        {
            if (!ApiSecurity.Client(http).CanConfigureRecording) return Results.StatusCode(403);
            try { return Results.Ok(store.SaveAnalyzerService(settings)); }
            catch (ConfigurationConflictException) { return Results.Problem(statusCode:409,title:"A configuração global foi alterada. Recarregue antes de guardar."); }
            catch (ArgumentException error) { return Results.Problem(statusCode:400,title:error.Message); }
        });
        app.MapPost("/api/recording/analyzer-service/check", async (HttpContext http, AnalyzerProbeRequest draft, CancellationToken token) =>
        {
            if (!ApiSecurity.Client(http).CanConfigureRecording) return Results.StatusCode(403);
            try
            {
                var settings = new AnalyzerServiceConfiguration { Host=draft.Host, Port=draft.Port, CertificateSha256=draft.CertificateSha256??"" }; settings.Validate();
                using var probe = new AnalyzerConnection(settings.Host,settings.Port,settings.CertificateSha256);
                await probe.Send("analysis.ping",new{},token);
                return Results.Ok(new { message="Ligação ao módulo de análise verificada (TLS e resposta do protocolo)." });
            }
            catch (ArgumentException error) { return Results.Problem(statusCode:400,title:error.Message); }
            catch (Exception error) when (error is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException)
            { return Results.Problem(statusCode:503,title:"Não foi possível confirmar a ligação TLS ao módulo de análise."); }
        });
        app.MapPost("/api/recording/analyzer-check/{machine:guid}", async (Guid machine, AnalyzerProbeRequest request, HttpContext http, CancellationToken token) =>
        {
            if (!http.Request.IsHttps) return Results.Problem(statusCode: 400, title: "HTTPS is required.");
            var client = ApiSecurity.Client(http);
            if (!client.CanConfigureRecording || !ApiSecurity.CanAccess(client, machine)) return Results.StatusCode(403);
            if (string.IsNullOrWhiteSpace(request.Host) || request.Host.Length > 253 || request.Host.Any(char.IsWhiteSpace) || request.Host.Any(char.IsControl) || request.Port is < 1 or > 65535 || request.CertificateSha256 is null ||
                (request.CertificateSha256.Length != 0 && (request.CertificateSha256.Length != 64 || !request.CertificateSha256.All(Uri.IsHexDigit))))
                return Results.Problem(statusCode: 400, title: "Destino do Analyzer inválido.");
            try
            {
                // A separate short-lived channel cannot disrupt active analysis or start audio.
                using var probe = new AnalyzerConnection(request.Host, request.Port, request.CertificateSha256);
                await probe.Send("analysis.ping", new { }, token);
                return Results.Ok(new { message = "Ligação ao módulo de análise verificada (TLS e resposta do protocolo)." });
            }
            catch (System.Security.Authentication.AuthenticationException)
            { return Results.Problem(statusCode: 503, title: "Falha na validação TLS do módulo de análise. Verifique o nome, a confiança e o SHA-256 do certificado."); }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
            { return Results.Problem(statusCode: 503, title: "Não foi possível ligar ao módulo de análise ou obter uma resposta válida."); }
        });
        app.MapPost("/api/analysis/playback/{machine:guid}/prepare", async (Guid machine, HttpContext http, AnalysisCoordinator coordinator, RecordingConfigurationStore configurations, CancellationToken token) =>
        {
            if (!http.Request.IsHttps) return Results.Problem(statusCode: 400, title: "HTTPS is required.");
            if (!ApiSecurity.CanAccess(ApiSecurity.Client(http), machine)) return Results.StatusCode(403);
            try
            {
                await coordinator.Prepare(machine, token);
                return Results.Ok(new { state = "ready", playbackDeviceEvents = true, playbackEventProtocol = 1 });
            }
            catch (InvalidOperationException) { return Results.Problem(statusCode: 409, title: "Análise ao reproduzir gravações desativada para esta máquina."); }
            catch (Exception e) when (e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException)
            { return configurations.Read(machine).AnalyzerPlaybackEnabled
                ? Results.Problem(statusCode: 503, title: "Analyzer connection unavailable or TLS validation failed.")
                : Results.Problem(statusCode: 409, title: "Análise ao reproduzir gravações desativada para esta máquina."); }
        });
        app.MapPost("/api/analysis/playback", async (PlaybackAnalysisRequest request, HttpContext http, AnalysisCoordinator coordinator, CancellationToken token) =>
        {
            if (!http.Request.IsHttps) return Results.Problem(statusCode: 400, title: "HTTPS is required.");
            if (!ApiSecurity.CanAccess(ApiSecurity.Client(http), request.MachineId)) return Results.StatusCode(403);
            // Only machine administrators may supply a session-owned audio endpoint.
            // Ordinary Driver credentials retain their existing configured-source scope.
            if (request.AudioUrl is not null && !ApiSecurity.Client(http).CanConfigureRecording)
                return Results.Problem(statusCode: 403, title: "A service configuration key is required for a playback audio URL.");
            try { await coordinator.Playback(request, ApiSecurity.Client(http).Name, token); return Results.Ok(new { state = "analyzerAccepted", request.SessionId, request.Sequence }); }
            catch (ArgumentException e) { return Results.Problem(statusCode: 400, title: e.Message); }
            catch (InvalidOperationException e) { return Results.Problem(statusCode: 409, title: e.Message); }
            catch (Exception e) when (e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException)
            { return Results.Problem(statusCode: 503, title: "Analyzer unavailable or TLS validation failed; retry the same request."); }
        });
        app.MapPost("/api/analysis/playback/{machine:guid}/{session:guid}/stop", async (Guid machine, Guid session, HttpContext http, AnalysisCoordinator coordinator, CancellationToken token) =>
        {
            if (!http.Request.IsHttps) return Results.Problem(statusCode: 400, title: "HTTPS is required.");
            if (!ApiSecurity.CanAccess(ApiSecurity.Client(http), machine)) return Results.StatusCode(403);
            var owner = ApiSecurity.Client(http).Name;
            if (coordinator.sessions.TryGetValue(session, out var pending) && (pending.Start.MachineId != machine || pending.Owner != owner)) return Results.StatusCode(403);
            if (coordinator.stopped.TryGetValue(session, out var previous) && (previous.Machine != machine || previous.Owner != owner)) return Results.StatusCode(403);
            coordinator.stopped.TryAdd(session, (machine, owner, DateTimeOffset.UtcNow));
            if (pending is not null) pending.Pending.Cancel();
            if (pending is null) return Results.Ok(new { state = "stopped" });
            // A canceled HTTP request must not prevent the service from
            // finalizing a stop that it has already accepted.
            await pending.Gate.WaitAsync();
            try
            {
                if (coordinator.sessions.TryGetValue(session, out var item))
                {
                    try { await coordinator.CompletePlayback(item, CancellationToken.None); await coordinator.Send(item, AnalysisProtocol.Stop, new AnalysisStop(session), CancellationToken.None); }
                    catch (Exception e) when (e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException)
                    {
                        // The Analyzer may already be gone. The local stop and
                        // token revocation must still complete without a 500.
                    }
                    if (item.FinalContextAcknowledged || item.SubmittedPlaybackContext is null) coordinator.sessions.TryRemove(session, out _);
                    else item.Lease = DateTimeOffset.UtcNow;
                }
                return Results.Ok(new { state = "stopped" });
            }
            finally { pending.Gate.Release(); }
        });
    }

    /// <summary>Submits the shared playback request to the existing Service endpoint.</summary>
    private async Task Playback(PlaybackAnalysisRequest request, string owner, CancellationToken token)
    {
        if (request.MachineId == Guid.Empty || request.SessionId == Guid.Empty || string.IsNullOrWhiteSpace(request.ExecutionId) || request.ExecutionId.Length > 256 ||
            request.Token is null || request.Token.Length is < 43 or > 128 || !request.Token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            string.IsNullOrEmpty(request.Username) || request.Username.Length > 128 || request.Username.Any(c => char.IsControl(c) || c == ':') ||
            request.ExpiresAtUtc <= DateTimeOffset.UtcNow || request.ExpiresAtUtc > DateTimeOffset.UtcNow.AddDays(3) || request.Sequence < 1 ||
            !double.IsFinite(request.PositionSeconds) || request.PositionSeconds < 0 || request.Events is null || request.Events.Length > 1000 || request.Context.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Invalid playback session, token, expiry or timeline.");
        if (request.AudioUrl is not null && (!Uri.TryCreate(request.AudioUrl, UriKind.Absolute, out var audioUri)
            || audioUri.Scheme != "rtsp" || string.IsNullOrEmpty(audioUri.Host) || audioUri.Port < 1024
            || !string.IsNullOrEmpty(audioUri.UserInfo) || !string.IsNullOrEmpty(audioUri.Fragment)
            || !string.IsNullOrEmpty(audioUri.Query) || audioUri.AbsolutePath != "/audio"))
            throw new ArgumentException("Invalid playback audio URL; supply an RTSP broadcast endpoint without credentials.");
        if (stopped.ContainsKey(request.SessionId)) throw new InvalidOperationException("Playback session already stopped; create a new session.");
        var config = configurations.Read(request.MachineId);
        if (!config.AnalyzerPlaybackEnabled && !config.ControlDevicePlaybackEnabled) throw new InvalidOperationException("Envio de dados ao reproduzir gravações desativado para esta máquina.");
        if (!sessions.TryGetValue(request.SessionId, out var session))
        {
            if (request.Paused) throw new InvalidOperationException("Playback session has not started.");
            if (sessions.Count >= 128) throw new InvalidOperationException("Too many analysis sessions.");
            if (config.AnalyzerPlaybackEnabled) configurations.ApplyAnalyzerService(config);
            var source = string.IsNullOrWhiteSpace(config.RecordedAudioProfile) ? null : config.AudioRtspProfiles.SingleOrDefault(p => p.Name == config.RecordedAudioProfile);
            var audioUrl = request.AudioUrl ?? source?.AudioRtspUrl;
            if (config.AnalyzerPlaybackEnabled && string.IsNullOrWhiteSpace(audioUrl)) throw new ArgumentException("Configure the recorded audio source on the service.");
            var candidate = new Session(new(request.SessionId, audioUrl ?? "", request.Username, request.Token, request.MachineId, "RecordingManager", request.ExecutionId, WaitForAudio: true), config.AnalyzerHost, config.AnalyzerPort, owner, config.AnalyzerCertificateSha256) { Expires = request.ExpiresAtUtc };
            session = sessions.GetOrAdd(request.SessionId, candidate);
        }
        await session.Gate.WaitAsync(token);
        try
        {
            if (stopped.ContainsKey(request.SessionId)) throw new InvalidOperationException("Playback session already stopped; create a new session.");
            if (session.Owner != owner || session.Start.MachineId != request.MachineId || session.Start.Password != request.Token || session.Start.ExecutionId != request.ExecutionId)
                throw new InvalidOperationException("Session identity conflict.");
            // A URL is immutable within a session; a new profile starts a new session.
            if (request.AudioUrl is not null && !new Uri(session.Start.Url).Equals(new Uri(request.AudioUrl)))
                throw new InvalidOperationException("Playback audio URL changed; create a new session.");
            // Client activity, rather than an AI acknowledgment, renews the playback lease.
            // A retry may still carry the previous expiry: never shorten a renewed credential.
            if (request.ExpiresAtUtc > session.Expires) session.Expires = request.ExpiresAtUtc;
            session.Lease = DateTimeOffset.UtcNow.AddSeconds(20);
            if (request.Sequence < session.Sequence) throw new InvalidOperationException("Out of order playback packet.");
            if (request.Paused && session.LastPlaybackContext is null)
                throw new InvalidOperationException("Playback session has no confirmed context.");
            // A paused player may have edited annotations; apply them only when playback resumes.
            var context = request.Paused ? session.LastPlaybackContext! : PlaybackContextMapper.Map(request, session.OpenedAtUtc);
            var changed = session.LastPlaybackContext is null || !PlaybackContextMapper.SameValues(session.LastPlaybackContext, context);
            if (session.LastPlaybackContext is not null && request.Sequence == session.Sequence && changed)
                throw new InvalidOperationException("Conflicting playback packet sequence.");
            if (!request.Paused)
            {
                session.SubmittedPlaybackContext = context; session.SubmittedPlaybackSequence = request.Sequence; session.PlaybackPosition = request.PositionSeconds;
            }
            session.PlaybackDevices.Deliver(deviceSockets, context, request.Sequence, request.Paused ? [] : request.Events);
            if (!changed)
            {
                // Keep the audio/readiness checks without resending the unchanged snapshot.
                var restored = await Send(session, "analysis.heartbeat", new AnalysisStop(request.SessionId), token);
                if (restored)
                    await Send(session, "analysis.data", new AnalysisData(request.SessionId, request.Sequence, "context", AnalysisContextJson.Write(session.LastPlaybackContext!), request.PositionSeconds), token);

            }
            else
            {
                await Send(session, "analysis.data", new AnalysisData(request.SessionId, request.Sequence, "context", AnalysisContextJson.Write(context), request.PositionSeconds), token);
                // Analyzer failures remain retryable. Device-only delivery commits after
                // queuing the context and never opens an Analyzer or audio connection.
                session.LastPlaybackContext = context;
            }
            session.Sequence = request.Sequence;
            session.Lease = DateTimeOffset.UtcNow.AddSeconds(20);
        }
        finally { session.Gate.Release(); }
    }

    /// <summary>Confirms the final Idle snapshot before ending playback, with device events independent of Analyzer availability.</summary>
    private async Task CompletePlayback(Session session, CancellationToken token)
    {
        if (session.SubmittedPlaybackContext is null || session.FinalContextAcknowledged) return;
        if (session.FinalPlaybackContext is null)
        {
            var final = AnalysisContextJson.Read(AnalysisContextJson.Write(session.SubmittedPlaybackContext));
            final.ContextId = Guid.NewGuid(); final.Sequence = Math.Max(session.Sequence, session.SubmittedPlaybackSequence) + 1; final.OccurredAtUtc = DateTimeOffset.UtcNow;
            final.MachineState = MachineState.Idle; final.MachineActivity = MachineActivity.Idle;
            session.FinalPlaybackContext = final;
        }
        var context = session.FinalPlaybackContext;
        session.PlaybackDevices.Deliver(deviceSockets, context, context.Sequence, [], true);
        await Send(session, "analysis.data", new AnalysisData(session.Start.SessionId, context.Sequence, "context", AnalysisContextJson.Write(context), session.PlaybackPosition), token, finishing: true);
        session.FinalContextAcknowledged = true;
    }

    /// <summary>Maintains active sessions and releases their resources during host shutdown.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var inventory=PublishDirectory(stoppingToken);
        // Start from current inbox tail: a service restart must not replay old production executions.
        // A control interruption does not prove machining ended; explicit execution lifecycle stops remain authoritative.
        while (true) { var tail = inbox.ReadAfter(cursor, 1000); if (tail.Count == 0) break; cursor = tail[^1].Ordinal; }
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await gate.WaitAsync(stoppingToken);
                    try
                    {
                        // Run before forwarding: failed context delivery must not prevent timeout cleanup.
                        foreach (var (id, session) in sessions.Where(p => p.Value.CompletionDeadline <= DateTimeOffset.UtcNow).ToArray())
                        {
                            logger.LogWarning("Analysis session {SessionId} reached its 30-second completion timeout. Final inactive context acknowledged: {Acknowledged}.", id, session.FinalContextAcknowledged);
                            try
                            {
                                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                                await Send(session, AnalysisProtocol.Stop, new AnalysisStop(id), timeout.Token);
                            }
                            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                            { logger.LogWarning("Could not confirm forced analysis stop for {SessionId} ({Type}).", id, e.GetType().Name); }
                            finally
                            {
                                sessions.TryRemove(id, out _);
                                latestContexts.Remove((session.Start.MachineId, session.DriverSessionId, session.Start.ExecutionId));
                            }
                        }
                        foreach (var entry in inbox.ReadAfter(cursor, 10))
                        {
                            await Driver(entry.Message, entry.Ordinal, stoppingToken);
                            cursor = entry.Ordinal;
                        }
                        foreach (var (id, session) in sessions.ToArray())
                        {
                            if (session.Expires <= DateTimeOffset.UtcNow || session.Lease <= DateTimeOffset.UtcNow)
                            {
                                await session.Gate.WaitAsync(stoppingToken);
                                try
                                {
                                    if (session.Expires <= DateTimeOffset.UtcNow || session.Lease <= DateTimeOffset.UtcNow)
                                    {
                                        stopped.TryAdd(id, (session.Start.MachineId, session.Owner, DateTimeOffset.UtcNow)); session.Pending.Cancel();
                                        if (session.Start.Origin == "RecordingManager") await CompletePlayback(session, stoppingToken);
                                        await Send(session, AnalysisProtocol.Stop, new AnalysisStop(id), stoppingToken); sessions.TryRemove(id, out _);
                                    }
                                }
                                finally { session.Gate.Release(); }
                            }
                            else if (session.Start.Origin == "Driver" && DateTimeOffset.UtcNow - session.Renewed >= TimeSpan.FromSeconds(5))
                            {
                                await Send(session, "analysis.heartbeat", new AnalysisStop(id), stoppingToken);
                                session.Renewed = DateTimeOffset.UtcNow;
                            }
                        }
                    }
                    finally { gate.Release(); }
                    foreach (var entry in stopped.Where(p => DateTimeOffset.UtcNow - p.Value.At > TimeSpan.FromHours(1)).ToArray()) stopped.TryRemove(entry.Key, out _);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                { logger.LogWarning("Analysis forwarding retry required ({Type}).", e.GetType().Name); }
                await Task.Delay(100, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown can cancel the loop delay, a gate wait or an in-flight
            // heartbeat/send. It is normal completion, not an analysis failure.
            // Transport deadlines while the host is running still use retry handling.
        }
        finally { await inventory; }
    }

    /// <summary>Publishes the inventory on separate idle channels so the Analyzer menu is ready without a program execution.</summary>
    private async Task PublishDirectory(CancellationToken token)
    {
        if(administration is null)return;
        try
        {
            while(!token.IsCancellationRequested)
            {
                var enabled = administration.Clients().SelectMany(c=>c.MachineIds).Distinct().Select(id=>configurations.Read(id)).Any(c=>c.AnalyzerRealtimeEnabled||c.AnalyzerPlaybackEnabled);
                var destination = configurations.ReadAnalyzerService();
                if (enabled && !destination.RequiresSelection)
                {
                    try { await Channel(Guid.Empty,destination.Host,destination.Port,destination.CertificateSha256,true).Send("analysis.ping",new{},token); }
                    catch(Exception error)when(error is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException or ObjectDisposedException)
                    { if(token.IsCancellationRequested)return;logger.LogDebug("Analyzer inventory connection unavailable ({Type}).",error.GetType().Name); }
                }
                await Task.Delay(1000,token);
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){ }
    }

    /// <summary>Processes a Driver notification while preserving the active analysis session identity.</summary>
    private async Task Driver(MessageEnvelope message, long ordinal, CancellationToken token)
    {
        var contextChanged = false;
        var item = message.Kind == "event" ? JsonSerializer.Deserialize<MachiningEvent>(message.Payload, MessageEnvelope.Json) : null;
        if (item?.Occurrence == EventOccurrence.ExecutionStarted)
        {
            latestContexts[(message.MachineId, message.DriverSessionId, message.ExecutionId)] = ContextProjection.Initial(item);
            contextChanged = true;
        }
        else if (item is not null)
        {
            var before = (item.Occurrence == EventOccurrence.QualityClassificationChanged ? latestContexts.Where(p => p.Key.Machine == message.MachineId && p.Key.Execution == message.ExecutionId).Select(p => p.Value).FirstOrDefault() ?? journal.LatestContext(message.MachineId, message.OccurredAtUtc, message.ExecutionId) : null) ?? latestContexts.GetValueOrDefault((message.MachineId, message.DriverSessionId, message.ExecutionId))
                ?? journal.Context(message.MachineId, message.DriverSessionId, message.OccurredAtUtc);
            if (before is not null && ContextProjection.Advance(before, item) is { } after)
            {
                latestContexts[(message.MachineId, after.DriverSessionId, message.ExecutionId)] = after;
                contextChanged = true;
            }
        }
        if (item?.Occurrence == EventOccurrence.ExecutionStarted && !sessions.ContainsKey(item.EventId))
        {
            if (DateTimeOffset.UtcNow - message.OccurredAtUtc > TimeSpan.FromSeconds(60)) return;
            var config = configurations.Read(message.MachineId, true);
            if (!config.AnalyzerRealtimeEnabled) return;
            configurations.ApplyAnalyzerService(config);
            if (config.AudioSourceType != "RTSP" || string.IsNullOrWhiteSpace(config.AudioRtspUrl)) throw new InvalidOperationException("Real-time analysis requires an RTSP audio source.");
            var session = new Session(new(item.EventId, config.AudioRtspUrl, config.AudioRtspUsername, config.AudioRtspPassword ?? "", message.MachineId, "Driver", item.ExecutionId), config.AnalyzerHost, config.AnalyzerPort, "Driver", config.AnalyzerCertificateSha256) { Lease = DateTimeOffset.MaxValue, DriverSessionId = message.DriverSessionId };
            sessions.TryAdd(item.EventId, session);
        }
        foreach (var (id, session) in sessions.Where(p => p.Value.Start.Origin == "Driver" && (p.Value.DriverSessionId == message.DriverSessionId || item?.Occurrence == EventOccurrence.QualityClassificationChanged) && p.Value.Start.MachineId == message.MachineId && (message.ExecutionId is null || p.Value.Start.ExecutionId == message.ExecutionId)).ToArray())
        {
            var context = latestContexts.GetValueOrDefault((message.MachineId, session.DriverSessionId, session.Start.ExecutionId))
                ?? journal.Context(message.MachineId, message.DriverSessionId, message.OccurredAtUtc);
            if (item?.Occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
            {
                session.CompletionPending = true;
                session.CompletionDeadline ??= DateTimeOffset.UtcNow.AddSeconds(30);
            }
            var finalIdle = session.CompletionPending && context is { MachineState: MachineState.Idle, MachineActivity: MachineActivity.Idle }
                && context.ExecutionId == session.Start.ExecutionId;
            if (!session.FinalContextAcknowledged && context is not null && (contextChanged || finalIdle) && (!session.CompletionPending || finalIdle))
            {
                await Send(session, "analysis.data", new AnalysisData(id, ordinal, "context", AnalysisContextJson.Write(context)), token);
                if (finalIdle) session.FinalContextAcknowledged = true;
            }
            // Keep a confirmed final snapshot across stop retries; never resend data to an already stopped Analyzer.
            if (session.CompletionPending && session.FinalContextAcknowledged)
            { await Send(session, AnalysisProtocol.Stop, new AnalysisStop(id), token); sessions.TryRemove(id, out _); latestContexts.Remove((message.MachineId, message.DriverSessionId, session.Start.ExecutionId)); }
        }
    }

    /// <summary>Releases the resources owned by this instance.</summary>
    public override void Dispose()
    {
        base.Dispose();
        foreach (var channel in channels.Values) channel.Dispose();
    }
}
