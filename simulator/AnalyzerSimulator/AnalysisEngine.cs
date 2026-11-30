using System.Diagnostics;
using MachiningMonitor.Contracts;

namespace AnalyzerSimulator;

/// <summary>
/// Owns the RTSP audio reader and reconnection loop for one analysis session, independently of TLS
/// context delivery.
/// </summary>
internal sealed class AudioSession(string ffmpegPath, Action<string> report, Func<Guid, string>? machineName = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly HashSet<Guid> ended = [];
    private CancellationTokenSource? cancellation;
    private Task? reader;
    private Guid current;
    private AnalysisStart? currentRequest;
    private string state = "À escuta";
    private volatile bool receiving;
    public bool IsReceiving => receiving;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Validates the session/source and starts its audio reader; accepting the request does not yet
    /// prove audio readiness.
    /// </summary>
    public async Task<AnalysisAccepted> StartAsync(AnalysisStart request)
    {
        if (request.SessionId == Guid.Empty || !Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || url.Scheme is not ("rtsp" or "rtsps") || !string.IsNullOrEmpty(url.UserInfo)) throw new ArgumentException("URL RTSP ou sessão inválidos.");
        await gate.WaitAsync();
        try
        {
            if (request.SessionId == current || ended.Contains(request.SessionId)) return new(request.SessionId, state);
            await StopCurrent();
            current = request.SessionId; currentRequest = request; state = "Início de receção de dados";
            report(state + " | Sessão: " + request.SessionId + " | Origem: " + request.Origin + " | Máquina: " + MachineLabel(request.MachineId));
            cancellation = new CancellationTokenSource();
            reader = ReadAudio(request, cancellation.Token);
            return new(current, state);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Waits for the first decoded audio bytes within a bounded deadline and stops waiting if the
    /// session is cancelled.
    /// </summary>
    public async Task WaitUntilReady()
    {
        CancellationToken stopped;
        await gate.WaitAsync();
        try { if (cancellation is null) throw new IOException("Analysis was stopped before audio became ready."); stopped = cancellation.Token; }
        finally { gate.Release(); }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopped);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try { await ready.Task.WaitAsync(deadline.Token); }
        catch (OperationCanceledException) { throw new IOException("Audio was stopped or did not become ready within three seconds."); }
    }

    /// <summary>
    /// Stops the matching audio session idempotently or remembers an already-ended session identity.
    /// </summary>
    public async Task<AnalysisAccepted> StopAsync(Guid session)
    {
        await gate.WaitAsync();
        try
        {
            if (session == current) await StopCurrent();
            else ended.Add(session);
            return new(session, "Fim de receção de dados");
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Cancels and joins the owned audio reader before disposing its cancellation source and reporting
    /// the session audio end.
    /// </summary>
    private async Task StopCurrent()
    {
        if (current == Guid.Empty) return;
        var previous = current; var previousRequest = currentRequest; current = Guid.Empty; currentRequest = null;
        cancellation?.Cancel();
        if (reader is not null) try { await reader; } catch (OperationCanceledException) { }
        cancellation?.Dispose(); cancellation = null; reader = null;
        if (ended.Count > 1024) ended.Clear();
        ended.Add(previous); state = "Fim de receção de dados"; report(state + " | Origem: " + previousRequest?.Origin + " | Máquina: " + (previousRequest is null ? "" : MachineLabel(previousRequest.MachineId)));
    }

    /// <summary>
    /// Decodes RTSP audio through FFmpeg, reports a bounded interruption cause and reconnects until
    /// explicit session cancellation.
    /// </summary>
    private async Task ReadAudio(AnalysisStart request, CancellationToken token)
    {
        // Keep the reader alive across a temporary RTSP EOF/disconnect. A stopped
        // analysis cancels this loop; it can never reconnect after cancellation.
        bool interrupted = false;
        while (!token.IsCancellationRequested)
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            var url = new UriBuilder(request.Url);
            if (!string.IsNullOrEmpty(request.Username)) { url.UserName = Uri.EscapeDataString(request.Username); url.Password = Uri.EscapeDataString(request.Password); }
            foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-flags", "low_delay", "-probesize", "32768", "-analyzeduration", "100000", "-rtsp_transport", "tcp", "-timeout", "2000000", "-i", url.Uri.AbsoluteUri, "-vn", "-f", "s16le", "-ac", "1", "-ar", "16000", "pipe:1" }) process.StartInfo.ArgumentList.Add(argument);
            bool started = false;
            var failure = "a origem terminou o fluxo de áudio";
            try
            {
                process.Start(); started = true;
                using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
                var errors = process.StandardError.ReadToEndAsync();
                var bytes = new byte[3200]; bool received = false;
                while (await process.StandardOutput.BaseStream.ReadAsync(bytes, token) is var count && count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (!received)
                    {
                        received = true; receiving = true; state = "A receber áudio"; ready.TrySetResult();
                        report((interrupted ? "Receção de áudio RTSP restabelecida." : "A receber áudio RTSP.") + " | URL: " + AudioEndpoint(request.Url) + " | Máquina: " + MachineLabel(request.MachineId));
                        interrupted = false;
                    }
                }
                await process.WaitForExitAsync(token);
                failure = AudioFailure(await errors, process.ExitCode);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { failure = "falha no leitor de áudio (" + e.GetType().Name + ")"; }
            finally
            {
                if (started) try { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } } catch (InvalidOperationException) { }
            }
            receiving = false;
            if (token.IsCancellationRequested) break;
            // Contexts arrive independently over TLS. A failed RTSP reader neither
            // terminates their reception nor resets the machining session/sequence.
            if (!interrupted) report("Receção de áudio RTSP interrompida: " + failure + ". A tentar restabelecer o áudio; a receção de contextos mantém-se ativa.");
            interrupted = true; state = "A restabelecer áudio";
            try { await Task.Delay(250, token); } catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
        }
    }

    /// <summary>Identifies a machine by its current directory name and permanent GUID.</summary>
    private string MachineLabel(Guid machine)
    {
        var name = machineName?.Invoke(machine);
        return string.IsNullOrWhiteSpace(name) || name == machine.ToString("D") ? machine.ToString("D") : name + " (" + machine + ")";
    }

    /// <summary>Shows the source endpoint without credentials, query tokens or fragment data.</summary>
    private static string AudioEndpoint(string source)
    {
        var endpoint = new UriBuilder(source) { UserName = "", Password = "", Query = "", Fragment = "" };
        return endpoint.Uri.AbsoluteUri;
    }

    /// <summary>
    /// Maps FFmpeg diagnostics to a safe failure category without echoing an authenticated RTSP URL.
    /// </summary>
    private static string AudioFailure(string errors, int exitCode)
    {
        // Never echo raw FFmpeg stderr: it can contain the authenticated RTSP URL.
        // Report a useful, bounded category instead of discarding the failure cause.
        if (errors.Contains("401", StringComparison.OrdinalIgnoreCase) || errors.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase))
            return "autenticação da origem RTSP recusada (401)";
        if (errors.Contains("404", StringComparison.OrdinalIgnoreCase)) return "origem RTSP não encontrada (404)";
        if (errors.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)) return "ligação à origem RTSP recusada";
        if (errors.Contains("timed out", StringComparison.OrdinalIgnoreCase) || errors.Contains("timeout", StringComparison.OrdinalIgnoreCase))
            return "a origem RTSP não respondeu dentro do prazo";
        if (errors.Contains("does not contain any stream", StringComparison.OrdinalIgnoreCase) || errors.Contains("matches no streams", StringComparison.OrdinalIgnoreCase))
            return "a origem RTSP não fornece um canal de áudio";
        return exitCode == 0 ? "a origem terminou o fluxo de áudio" : "o leitor de áudio terminou (código " + exitCode + ")";
    }

    /// <summary>
    /// Serializes final audio shutdown with session operations before disposing the synchronization
    /// gate.
    /// </summary>
    public async ValueTask DisposeAsync() { await gate.WaitAsync(); try { await StopCurrent(); } finally { gate.Release(); gate.Dispose(); } }
}


// Each session owns its audio reader and ordering; recorded playback cannot stop live analysis.

/// <summary>
/// Keeps concurrent live/playback analysis sessions, context ordering and audio ownership independent
/// while supervising control leases.
/// </summary>
/// <remarks>
/// RTSP audio availability and TLS context reception are independent. Missing Driver control heartbeats
/// do not establish that physical machining has ended; an explicit stop remains authoritative.
/// </remarks>
public sealed class AnalysisEngine : IAsyncDisposable
{

    /// <summary>
    /// Stores one session&apos;s audio reader, source request, accepted context sequence and
    /// control-lease state.
    /// </summary>
    private sealed class Entry(AudioSession audio, AnalysisStart start)
    {
        public AudioSession Audio { get; } = audio;
        public AnalysisStart Start { get; } = start;
        public bool ControlInterrupted { get; set; }
        public long Sequence { get; set; }
        public string? LastData { get; set; }
        public MachiningContext? PreviousContext { get; set; }
        public DateTimeOffset Lease { get; set; } = DateTimeOffset.UtcNow.AddSeconds(start.LeaseSeconds);
    }
    private readonly string ffmpeg;
    private readonly Action<string> report;
    private readonly AnalyzerDisplay? display;
    private readonly SemaphoreSlim gate = new(1);
    private readonly Dictionary<Guid, Entry> active = [];
    private readonly HashSet<Guid> ended = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task watchdog;

    /// <summary>
    /// Creates the session engine and starts its lease watchdog using the selected FFmpeg executable and
    /// log callback.
    /// </summary>
    public AnalysisEngine(string ffmpegPath, Action<string> reporter, AnalyzerDisplay? display=null) { ffmpeg = ffmpegPath; report = reporter; this.display=display; watchdog = Watch(); }

    /// <summary>
    /// Starts or renews an unchanged session identity and optionally waits for audio readiness without
    /// blocking independent session stops.
    /// </summary>
    public async Task<AnalysisAccepted> StartAsync(AnalysisStart request)
    {
        if (request.LeaseSeconds is < 5 or > 60 || request.SessionId == Guid.Empty || request.Username is null || request.Password is null ||
            request.Username.Length > 1024 || request.Password.Length > 4096 || request.Origin is not ("Driver" or "RecordingManager")) throw new ArgumentException("Invalid analysis session.");
        AudioSession selected;
        await gate.WaitAsync();
        try
        {
            if (ended.Contains(request.SessionId)) throw new ArgumentException("Session already ended; create a new session.");
            if (active.TryGetValue(request.SessionId, out var old))
            {
                // Readiness is a per-command wait preference, not a source/session identity.
                if (old.Start with { WaitForAudio = request.WaitForAudio } != request) throw new ArgumentException("Session identity conflict.");
                Contact(old); selected = old.Audio;
            }
            else
            {
                if (active.Count >= 128) throw new ArgumentException("Analysis session limit reached.");
                selected = new AudioSession(ffmpeg, line=>{if(display?.IsVisible(request.MachineId)!=false)report(line);}, id=>display?.Name(id)??id.ToString("D"));
                try { await selected.StartAsync(request); active.Add(request.SessionId, new(selected, request)); }
                catch { await selected.DisposeAsync(); throw; }
            }
        }
        finally { gate.Release(); }
        // Do not hold the engine gate while RTSP connects: stop can cancel a
        // warming session immediately, including an unavailable audio source.
        if (request.WaitForAudio) await selected.WaitUntilReady();
        return new(request.SessionId, request.WaitForAudio ? "audioReady" : "accepted");
    }

    /// <summary>
    /// Accepts ordered complete contexts, rejects conflicting sequence reuse and logs initial data or
    /// field changes without restarting audio.
    /// </summary>
    public async Task<AnalysisAccepted> DataAsync(AnalysisData data)
    {
        if (data.Sequence < 1 || !double.IsFinite(data.PositionSeconds) || data.PositionSeconds < 0 || data.Kind != "context" || data.Data.ValueKind != System.Text.Json.JsonValueKind.Object) throw new ArgumentException("Invalid analysis data.");
        await gate.WaitAsync();
        try
        {
            if (!active.TryGetValue(data.SessionId, out var entry)) throw new ArgumentException("Unknown session.");
            var context = AnalysisContextJson.Read(data.Data);
            if (context.MachineId != entry.Start.MachineId) throw new ArgumentException("Context machine does not match the analysis session.");
            var payload = System.Text.Json.JsonSerializer.Serialize(data);
            if (data.Sequence < entry.Sequence || (data.Sequence == entry.Sequence && payload != entry.LastData)) throw new ArgumentException("Out of order or conflicting data.");
            if (data.Sequence > entry.Sequence)
            {
                entry.Sequence = data.Sequence; entry.LastData = payload;
            }
            display?.Observe(context);
            // Filtering is presentation-only. Sequence validation, context updates,
            // RTSP readers and acknowledgments still run for every machine.
            if(display?.IsVisible(context.MachineId)!=false)
            {
                var header=entry.PreviousContext is null ? "Contexto inicial recebido" : "Contexto recebido | origem " + entry.Start.Origin;
                report(display is null?header:header+" | Máquina: "+display.Name(context.MachineId)+" ("+context.MachineId+") | Origem: "+entry.Start.Origin);
                foreach (var line in ContextDiagnostics.Changes(entry.PreviousContext, context)) report("    " + line.Replace(Environment.NewLine, Environment.NewLine + "    "));
            }
            entry.PreviousContext = context;
            Contact(entry);
            return new(data.SessionId, entry.Audio.IsReceiving ? "dataAccepted" : "audioReconnecting");
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Renews a known session&apos;s control lease and reports whether audio is receiving or
    /// reconnecting.
    /// </summary>
    public async Task<AnalysisAccepted> HeartbeatAsync(Guid session)
    {
        await gate.WaitAsync();
        try { if (!active.TryGetValue(session, out var entry)) throw new ArgumentException("Unknown session."); Contact(entry); return new(session, entry.Audio.IsReceiving ? "alive" : "audioReconnecting"); }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Serializes explicit session termination and acknowledges repeated stop requests without
    /// resurrecting ended sessions.
    /// </summary>
    public async Task<AnalysisAccepted> StopAsync(Guid session)
    {
        await gate.WaitAsync();
        try { await Stop(session); return new(session, "stopped"); }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Removes the session and disposes its audio reader, optionally retaining its identity to reject a
    /// later restart.
    /// </summary>
    private async Task Stop(Guid session, bool remember = true)
    {
        if (active.Remove(session, out var entry)) { if(display?.IsVisible(entry.Start.MachineId)!=false)report(remember ? "Sessão terminada" : "Receção de dados interrompida"); await entry.Audio.DisposeAsync(); }
        if (ended.Count >= 10000) ended.Clear();
        if (remember) ended.Add(session);
    }

    /// <summary>
    /// Renews the control lease and reports restored control after a temporary interruption without
    /// replacing the session.
    /// </summary>
    private void Contact(Entry entry)
    {
        entry.Lease = DateTimeOffset.UtcNow.AddSeconds(entry.Start.LeaseSeconds);
        if (!entry.ControlInterrupted) return;
        entry.ControlInterrupted = false;
        if(display?.IsVisible(entry.Start.MachineId)!=false)report("Ligação de controlo restabelecida; sessão de maquinagem preservada.");
    }

    /// <summary>
    /// Preserves Driver machining sessions after missed control heartbeats while expiring abandoned
    /// recording-manager sessions.
    /// </summary>
    private async Task Watch()
    {
        try
        {
            while (true)
            {
                await Task.Delay(1000, lifetime.Token);
                await gate.WaitAsync(lifetime.Token);
                try
                {
                    foreach (var (id, entry) in active.Where(p => p.Value.Lease <= DateTimeOffset.UtcNow).ToArray())
                    {
                        // A missing control connection says nothing about whether the machine
                        // has finished. Keep its audio, context and sequence until explicit stop.
                        if (entry.Start.Origin == "Driver")
                        {
                            if (!entry.ControlInterrupted)
                            {
                                entry.ControlInterrupted = true;
                                if(display?.IsVisible(entry.Start.MachineId)!=false)report("Ligação de controlo interrompida; análise de maquinagem mantida em curso.");
                            }
                        }
                        else await Stop(id, false); // Abandoned recording-manager sessions.
                    }
                }
                finally { gate.Release(); }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    /// <summary>
    /// Cancels the lease watchdog and terminates owned session audio readers before releasing engine
    /// resources.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); await watchdog; await gate.WaitAsync();
        try { foreach (var id in active.Keys.ToArray()) await Stop(id); }
        finally { gate.Release(); gate.Dispose(); lifetime.Dispose(); }
    }
}
