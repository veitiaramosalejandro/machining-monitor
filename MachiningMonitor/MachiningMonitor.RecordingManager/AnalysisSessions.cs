using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MachiningMonitor.RecordingManager;

/// <summary>Carries Service connection and manager-owned audio publication settings.</summary>
public sealed record AnalysisSettings(string Host, int Port, Guid MachineId, string BroadcastHost, int BroadcastPort,
    string CertificateSha256, double Position, bool Paused, string ApiKey, string Source = "external", int OffsetMs = 0, int AudioRate = 48000);

/// <summary>Carries the current player position, manual pause state, and projected context.</summary>
public sealed record AnalysisPosition(double Position, bool Paused, double Speed, JsonObject Context);

/// <summary>Stores one playback session without owning a direct connection to the Analyzer.</summary>
internal sealed class AnalysisSession : IDisposable
{
    public Guid Id { get; } = Guid.NewGuid();
    public required string Owner { get; init; }
    public required string Folder { get; init; }
    public required AnalysisSettings Settings { get; init; }
    public required ServiceAnalysisClient Connection { get; init; }
    public string Username { get; } = "session_" + Guid.NewGuid().ToString("N");
    public string Password { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public DateTimeOffset Expires { get; set; } = DateTimeOffset.UtcNow.AddDays(3);
    public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Opened { get; } = DateTimeOffset.UtcNow;
    public required string Directory { get; init; }
    public Process? Server { get; set; }
    public Process? Encoder { get; set; }
    public AnalysisPosition? Latest { get; set; }
    public PlaybackAnalysisRequest? Pending { get; set; }
    public WebSocket? AudioSocket { get; set; }
    public long AudioBytesReceived;
    public long Sequence { get; set; }
    public JsonObject? Acknowledged { get; set; }
    public double AcknowledgedPosition { get; set; }
    public DateTimeOffset LastSentAt { get; set; } = DateTimeOffset.MinValue;
    public bool LastPausedSent { get; set; }
    public string State { get; set; } = "starting";
    public string Message { get; set; } = "A preparar emissão e ligação ao serviço…";
    public CancellationTokenSource Cancellation { get; } = new();
    public SemaphoreSlim Gate { get; } = new(1);
    public readonly object Sync = new();

    /// <summary>Releases the resources owned by this instance.</summary>
    public void Dispose()
    {
        Cancellation.Cancel(); AudioSocket?.Abort(); Connection.Dispose();
        Kill(Encoder); Kill(Server);
        if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, true);
    }

    /// <summary>Terminates an owned media process and disposes its process handle.</summary>
    internal static void Kill(Process? process)
    { if (process is null) return; try { if (!process.HasExited) { process.Kill(true); process.WaitForExit(2000); } } catch (InvalidOperationException) { } finally { process.Dispose(); } }
}

/// <summary>Owns playback audio publication and the bounded HTTPS analysis request lifecycle.</summary>
public sealed class AnalysisSessions(ManagerOptions options, Catalog catalog) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, AnalysisSession> sessions = new();
    private readonly SemaphoreSlim creation = new(1);

    /// <summary>Reports whether an analysis session is currently reading the supplied recording.</summary>
    public bool UsesFolder(string folder) => sessions.Values.Any(s => s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the status of an analysis session belonging to the authenticated browser session.</summary>
    public object Status(Guid id, string owner)
    {
        var session = Get(id, owner);
        return new { id, session.State, session.Message, session.Expires, session.AcknowledgedPosition, audioBytesReceived = Interlocked.Read(ref session.AudioBytesReceived) };
    }

    /// <summary>Resolves a session only when its browser owner matches the requesting identity.</summary>
    private AnalysisSession Get(Guid id, string owner) => sessions.TryGetValue(id, out var session) && session.Owner == owner ? session : throw new FileNotFoundException("Sessão de análise não encontrada.");

    /// <summary>Validates and starts the requested operation while preserving its session or work identity.</summary>
    public async Task<object> Start(string library, string id, string owner, AnalysisSettings settings, CancellationToken token)
    {
        if (Uri.CheckHostName(settings.Host) == UriHostNameType.Unknown || Uri.CheckHostName(settings.BroadcastHost) == UriHostNameType.Unknown ||
            settings.Port is < 1 or > 65535 || settings.BroadcastPort is < 1024 or > 65535 || settings.BroadcastPort is 7443 or 7444 or 7445 || settings.MachineId == Guid.Empty ||
            !double.IsFinite(settings.Position) || settings.Position < 0 || settings.OffsetMs is < -3600000 or > 3600000 ||
            settings.AudioRate is < 8000 or > 192000 || settings.Source is not ("external" or "camera" or "mixed") || settings.CertificateSha256 is null ||
            string.IsNullOrWhiteSpace(settings.ApiKey) || settings.ApiKey.Length > 1024 || settings.ApiKey.Any(char.IsControl) ||
            (settings.CertificateSha256.Length != 0 && (settings.CertificateSha256.Length != 64 || !settings.CertificateSha256.All(Uri.IsHexDigit))))
            throw new ArgumentException("Destino ou definições de análise inválidos.");
        var folder = catalog.Folder(library, id); catalog.RequireWritable(folder);
        var contexts = Catalog.ReadObject(Path.Combine(folder, "contexts.json"));
        var metadata = Catalog.ReadObject(Path.Combine(folder, "metadata.json"));
        var initial = contexts["contexts"]?.AsArray().FirstOrDefault()?["context"] ?? metadata["Context"];
        if (Guid.TryParse(initial?["MachineId"]?.ToString(), out var recordedMachine) && recordedMachine != Guid.Empty && recordedMachine != settings.MachineId)
            throw new ArgumentException("O MachineId selecionado não corresponde à máquina desta gravação.");
        await creation.WaitAsync(token);
        try
        {
            if (sessions.Values.Any(s => s.Owner == owner)) throw new InvalidOperationException("Desative a sessão anterior antes de iniciar outra.");
            if (sessions.Values.Any(s => s.Settings.BroadcastPort == settings.BroadcastPort)) throw new InvalidOperationException("A porta RTSP já está em utilização por outra sessão.");
            var session = new AnalysisSession { Folder = folder, Owner = owner, Settings = settings,
                Connection = new(settings.Host, settings.Port, settings.CertificateSha256, settings.ApiKey),
                Directory = Path.Combine(options.DataPath, "sessions", Guid.NewGuid().ToString("N")) };
            System.IO.Directory.CreateDirectory(session.Directory);
            try
            {
                var config = Path.Combine(session.Directory, "mediamtx.yml");
                // Publish only from loopback using a separate credential. Reader credentials
                // are hashed in the transient server file and kept stable during renewal.
                var yaml = $"""
logLevel: error
logDestinations: [stdout]
rtsp: true
rtspAddress: :{settings.BroadcastPort}
rtspTransports: [tcp]
rtspAuthMethods: [basic]
rtmp: false
hls: false
webrtc: false
srt: false
api: false
metrics: false
pprof: false
playback: false
authMethod: internal
authInternalUsers:
  - user: {Hash("publisher")}
    pass: {Hash(session.Password + "publisher")}
    ips: ['127.0.0.1']
    permissions:
      - action: publish
        path: audio
  - user: {Hash(session.Username)}
    pass: {Hash(session.Password)}
    ips: []
    permissions:
      - action: read
        path: audio
paths:
  audio:
    source: publisher
    overridePublisher: false
""";
                await File.WriteAllTextAsync(config, yaml, token);
                // Check binding before launch. MediaMTX must then survive its readiness wait.
                var probe = new TcpListener(IPAddress.Any, settings.BroadcastPort);
                try { probe.Start(); } finally { probe.Stop(); }
                session.Server = Launch(options.MediaMtxPath, [config]);
                await Task.Delay(250, token);
                if (session.Server.HasExited) throw new IOException("Não foi possível iniciar a emissão RTSP. Verifique a porta configurada.");
                StartEncoder(session);
                sessions[session.Id] = session;
                return new { id = session.Id, state = session.State };
            }
            catch { session.Dispose(); throw; }
        }
        finally { creation.Release(); }
    }

    /// <summary>Produces the MediaMTX credential hash used in transient publication configuration.</summary>
    private static string Hash(string value) => "sha256:" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Starts a tracked media process and drains its redirected diagnostic streams.</summary>
    private static Process Launch(string executable, IEnumerable<string> arguments, bool input = false)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input };
        if (input) start.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar a emissão.");
        ProcessOwner.Track(process);
        // Drain both pipes without retaining/logging URL credentials from FFmpeg diagnostics.
        process.OutputDataReceived += (_, _) => { }; process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine(); process.BeginErrorReadLine(); return process;
    }

    /// <summary>Publishes the exact stereo PCM samples produced by browser playback after mixing and filtering.</summary>
    private void StartEncoder(AnalysisSession session)
    {
        var publishUrl = $"rtsp://publisher:{session.Password}publisher@127.0.0.1:{session.Settings.BroadcastPort}/audio";
        session.Encoder = Launch(options.FFmpegPath, ["-nostdin", "-hide_banner", "-loglevel", "error", "-f", "s16le", "-ar",
            session.Settings.AudioRate.ToString(CultureInfo.InvariantCulture), "-ac", "2", "-i", "pipe:0", "-vn", "-c:a", "aac", "-b:a", "192k",
            "-f", "rtsp", "-rtsp_transport", "tcp", publishUrl], input: true);
    }

    /// <summary>Feeds a single authenticated browser audio stream to RTSP without waiting for Service analysis acknowledgments.</summary>
    public async Task ReceiveAudio(Guid id, string owner, WebSocket socket, CancellationToken token)
    {
        var session = Get(id, owner);
        lock (session.Sync)
        {
            if (session.AudioSocket is { State: WebSocketState.Open }) throw new InvalidOperationException("A sessão já recebe áudio de outro leitor.");
            session.Cancellation.Token.ThrowIfCancellationRequested();
            if (session.Encoder is null || session.Encoder.HasExited) StartEncoder(session);
            session.AudioSocket = socket;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, session.Cancellation.Token);
        var buffer = new byte[32768];
        var messageBytes = 0;
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var frame = await socket.ReceiveAsync(buffer.AsMemory(), linked.Token);
                if (frame.MessageType == WebSocketMessageType.Close) break;
                messageBytes += frame.Count;
                if (frame.MessageType != WebSocketMessageType.Binary || messageBytes > 65536 || (frame.EndOfMessage && messageBytes % 4 != 0))
                    throw new InvalidDataException("Formato de áudio inválido.");
                if (frame.EndOfMessage) messageBytes = 0;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                var encoder = session.Encoder ?? throw new IOException("A emissão foi encerrada.");
                await encoder.StandardInput.BaseStream.WriteAsync(buffer.AsMemory(0, frame.Count), deadline.Token);
                await encoder.StandardInput.BaseStream.FlushAsync(deadline.Token);
                Interlocked.Add(ref session.AudioBytesReceived, frame.Count);
            }
        }
        catch (Exception error) when (error is IOException or WebSocketException or OperationCanceledException) { }
        finally
        {
            Process? encoder = null;
            lock (session.Sync)
                if (ReferenceEquals(session.AudioSocket, socket)) { session.AudioSocket = null; encoder = session.Encoder; session.Encoder = null; }
            AnalysisSession.Kill(encoder);
            socket.Abort();
        }
    }

    /// <summary>Retains the latest player snapshot and renews browser activity without waiting for analysis.</summary>
    public void Update(Guid id, string owner, AnalysisPosition position)
    {
        if (!double.IsFinite(position.Position) || position.Position < 0 || position.Speed is < .25 or > 2 || !double.IsFinite(position.Speed)) throw new ArgumentException("Posição ou velocidade inválida.");
        var session = Get(id, owner);
        lock (session.Sync)
        {
            session.LastSeen = DateTimeOffset.UtcNow;
            session.Latest = position with { Context = position.Context.DeepClone().AsObject() };
        }
    }

    /// <summary>Stops the identified analysis session and revokes its manager-owned audio resources.</summary>
    public async Task Stop(Guid id, string owner)
    {
        if (!sessions.TryGetValue(id, out var session)) return;
        if (session.Owner != owner) throw new FileNotFoundException("Sessão de análise não encontrada.");
        if (!sessions.TryRemove(new KeyValuePair<Guid, AnalysisSession>(id, session))) return;
        session.Cancellation.Cancel(); session.AudioSocket?.Abort();
        await session.Gate.WaitAsync();
        try
        {
            // Credentials and publisher are revoked even when the Analyzer is unavailable.
            AnalysisSession.Kill(session.Encoder); session.Encoder = null; AnalysisSession.Kill(session.Server); session.Server = null;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await session.Connection.Stop(session.Settings.MachineId, session.Id, stop.Token); }
            catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException) { }
        }
        finally { session.Dispose(); session.Gate.Release(); }
    }

    /// <summary>Maintains active sessions and releases their resources during host shutdown.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.WhenAll(sessions.Values.Select(session => Advance(session, stoppingToken)));
                await Task.Delay(50, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { foreach (var session in sessions.Values) session.Dispose(); sessions.Clear(); }
    }

    /// <summary>Advances the existing state through one validated command while preserving retry identity.</summary>
    private async Task Advance(AnalysisSession session, CancellationToken stoppingToken)
    {
        if (DateTimeOffset.UtcNow - session.LastSeen > TimeSpan.FromSeconds(30) || session.Expires <= DateTimeOffset.UtcNow)
        { if (sessions.ContainsKey(session.Id)) await Stop(session.Id, session.Owner); return; }
        if (!await session.Gate.WaitAsync(0, stoppingToken)) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, session.Cancellation.Token);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            AnalysisPosition? latest; lock (session.Sync) latest = session.Latest;
            if (latest is null) return;
            if (session.Expires <= DateTimeOffset.UtcNow.AddDays(2))
            {
                session.Expires = DateTimeOffset.UtcNow.AddDays(3);
                // Renewal changes only credential lifetime metadata; a pending context keeps
                // its original session, secret, sequence, position, and projected values.
                if (session.Pending is not null) session.Pending = session.Pending with { ExpiresAtUtc = session.Expires };
            }
            // Browser PCM already includes source selection, gains, filters, speed, seek,
            // and block alignment. Analysis never starts a separate file-based player.
            if (session.AudioSocket is not { State: WebSocketState.Open })
            { session.State = "waitingAudio"; session.Message = "A aguardar o áudio do leitor Web…"; return; }
            if (session.Pending is null)
            {
                // The Service alone maps contexts and speaks to the Analyzer. Paused edits
                // are retained locally until explicit resume, as in PowerShell v366.
                var context = latest.Paused && session.Acknowledged is not null ? session.Acknowledged : latest.Context;
                if (session.Acknowledged is not null && JsonNode.DeepEquals(context, session.Acknowledged) && latest.Paused == session.LastPausedSent &&
                    DateTimeOffset.UtcNow - session.LastSentAt < TimeSpan.FromSeconds(5)) return;
                session.Pending = new PlaybackAnalysisRequest(session.Settings.MachineId, session.Id, session.Id.ToString("N"), session.Password, session.Username,
                    session.Expires, ++session.Sequence, latest.Position, JsonSerializer.SerializeToElement(context), [],
                    DateTimeOffset.UtcNow, Paused: latest.Paused && session.Acknowledged is not null);
            }
            if (session.Pending is not null)
            {
                // Preserve this exact packet and sequence across retry; latest UI state remains
                // a single replaceable snapshot until the outstanding packet is acknowledged.
                await session.Connection.Playback(session.Pending, linked.Token);
                session.Acknowledged = JsonNode.Parse(session.Pending.Context.GetRawText())!.AsObject(); session.AcknowledgedPosition = session.Pending.PositionSeconds;
                session.LastSentAt = DateTimeOffset.UtcNow; session.LastPausedSent = session.Pending.Paused;
                session.Pending = null;
            }
            session.State = "connected"; session.Message = "Análise ligada · " + (latest.Paused ? "reprodução em pausa" : "a acompanhar reprodução");
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested && error is IOException or HttpRequestException or SocketException or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            session.State = "retrying";
            session.Message = error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                ? "O serviço recusou o acesso. Verifique a chave da API e a autorização para esta máquina."
                : error is HttpRequestException { StatusCode: HttpStatusCode.Conflict }
                    ? "Verifique no serviço se a análise de reprodução está ativa e se a fonte RTSP gravada corresponde a este gestor."
                    : "IA indisponível ou a recuperar áudio. A reprodução continua; a sessão e o pedido pendente são conservados.";
        }
        finally { session.Gate.Release(); }
    }
}
