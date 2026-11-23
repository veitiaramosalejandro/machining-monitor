using System.Diagnostics;
using MachiningMonitor.Contracts;

namespace AnalyzerSimulator;

internal sealed class AudioSession(string ffmpegPath, Action<string> report) : IAsyncDisposable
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

    public async Task<AnalysisAccepted> StartAsync(AnalysisStart request)
    {
        if (request.SessionId == Guid.Empty || !Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || url.Scheme is not ("rtsp" or "rtsps") || !string.IsNullOrEmpty(url.UserInfo)) throw new ArgumentException("URL RTSP ou sessão inválidos.");
        await gate.WaitAsync();
        try
        {
            if (request.SessionId == current || ended.Contains(request.SessionId)) return new(request.SessionId, state);
            await StopCurrent();
            current = request.SessionId; currentRequest = request; state = "Início de receção de dados";
            report(state + " | Sessão: " + request.SessionId + " | Origem: " + request.Origin + " | Máquina: " + request.MachineId);
            cancellation = new CancellationTokenSource();
            reader = ReadAudio(request, cancellation.Token);
            return new(current, state);
        }
        finally { gate.Release(); }
    }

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

    private async Task StopCurrent()
    {
        if (current == Guid.Empty) return;
        var previous = current; var previousRequest = currentRequest; current = Guid.Empty; currentRequest = null;
        cancellation?.Cancel();
        if (reader is not null) try { await reader; } catch (OperationCanceledException) { }
        cancellation?.Dispose(); cancellation = null; reader = null;
        if (ended.Count > 1024) ended.Clear();
        ended.Add(previous); state = "Fim de receção de dados"; report(state + " | Sessão: " + previous + " | Origem: " + previousRequest?.Origin + " | Máquina: " + previousRequest?.MachineId);
    }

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
            try
            {
                process.Start(); started = true;
                using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
                var errors = process.StandardError.ReadToEndAsync();
                var bytes = new byte[3200]; bool received = false;
                while (await process.StandardOutput.BaseStream.ReadAsync(bytes, token) is var count && count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (!received) { received = true; receiving = true; state = "A receber áudio"; ready.TrySetResult(); interrupted = false; }
                }
                await process.WaitForExitAsync(token); await errors;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { if (!token.IsCancellationRequested && !interrupted) report("Receção de dados interrompida (" + e.GetType().Name + ")."); }
            finally
            {
                if (started) try { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } } catch (InvalidOperationException) { }
            }
            receiving = false;
            if (token.IsCancellationRequested) break;
            if (!interrupted) report("Receção de dados interrompida");
            interrupted = true; state = "A restabelecer áudio";
            try { await Task.Delay(250, token); } catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
        }
    }

    public async ValueTask DisposeAsync() { await gate.WaitAsync(); try { await StopCurrent(); } finally { gate.Release(); gate.Dispose(); } }
}


// Each session owns its audio reader and ordering; recorded playback cannot stop live analysis.
public sealed class AnalysisEngine : IAsyncDisposable
{
    private sealed class Entry(AudioSession audio, AnalysisStart start)
    {
        public AudioSession Audio { get; } = audio;
        public AnalysisStart Start { get; } = start;
        public long Sequence { get; set; }
        public string? LastData { get; set; }
        public DateTimeOffset Lease { get; set; } = DateTimeOffset.UtcNow.AddSeconds(start.LeaseSeconds);
        public bool ExecutionCompleted { get; set; }
    }
    private readonly string ffmpeg;
    private readonly Action<string> report;
    private readonly SemaphoreSlim gate = new(1);
    private readonly Dictionary<Guid, Entry> active = [];
    private readonly HashSet<Guid> ended = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task watchdog;
    public AnalysisEngine(string ffmpegPath, Action<string> reporter) { ffmpeg = ffmpegPath; report = reporter; watchdog = Watch(); }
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
                if (old.Start != request) throw new ArgumentException("Session identity conflict.");
                old.Lease = DateTimeOffset.UtcNow.AddSeconds(request.LeaseSeconds); selected = old.Audio;
            }
            else
            {
                if (active.Count >= 128) throw new ArgumentException("Analysis session limit reached.");
                selected = new AudioSession(ffmpeg, text => report(request.SessionId + " | " + text));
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
    public async Task<AnalysisAccepted> DataAsync(AnalysisData data)
    {
        if (data.Sequence < 1 || !double.IsFinite(data.PositionSeconds) || data.PositionSeconds < 0 || data.Kind is not ("context" or "event" or "playback")) throw new ArgumentException("Invalid analysis data.");
        await gate.WaitAsync();
        try
        {
            if (!active.TryGetValue(data.SessionId, out var entry)) throw new ArgumentException("Unknown session.");
            var payload = System.Text.Json.JsonSerializer.Serialize(data);
            if (data.Sequence < entry.Sequence || (data.Sequence == entry.Sequence && payload != entry.LastData)) throw new ArgumentException("Out of order or conflicting data.");
            if (data.Sequence > entry.Sequence)
            {
                entry.Sequence = data.Sequence; entry.LastData = payload;
                // Context/event values are deliberately excluded from console diagnostics.
                // Keep the sequence diagnostic available for later use.
                bool reportSequences = false;
                if (reportSequences) report(data.SessionId + " | " + data.Kind + " | sequência " + data.Sequence + " | posição " + data.PositionSeconds);
                foreach (var occurrence in Occurrences(data))
                {
                    if (occurrence == 1) report(data.SessionId + " | Início de execução do programa");
                    if (occurrence == 2) { entry.ExecutionCompleted = true; report(data.SessionId + " | Fim de execução do programa"); }
                }
            }
            entry.Lease = DateTimeOffset.UtcNow.AddSeconds(entry.Start.LeaseSeconds);
            return new(data.SessionId, entry.Audio.IsReceiving ? "dataAccepted" : "audioReconnecting");
        }
        finally { gate.Release(); }
    }
    public async Task<AnalysisAccepted> HeartbeatAsync(Guid session)
    {
        await gate.WaitAsync();
        try { if (!active.TryGetValue(session, out var entry)) throw new ArgumentException("Unknown session."); entry.Lease = DateTimeOffset.UtcNow.AddSeconds(entry.Start.LeaseSeconds); return new(session, "alive"); }
        finally { gate.Release(); }
    }
    public async Task<AnalysisAccepted> StopAsync(Guid session)
    {
        await gate.WaitAsync();
        try { await Stop(session); return new(session, "stopped"); }
        finally { gate.Release(); }
    }
    private static IEnumerable<int> Occurrences(AnalysisData data)
    {
        using var document = System.Text.Json.JsonDocument.Parse(data.Data.GetRawText());
        var root = document.RootElement;
        if (data.Kind == "event" && (root.TryGetProperty("message", out var message) || root.TryGetProperty("Message", out message)) && message.TryGetProperty("occurrence", out var occurrence))
            yield return occurrence.ValueKind == System.Text.Json.JsonValueKind.Number ? occurrence.GetInt32() : occurrence.GetString() switch { "ExecutionStarted" => 1, "ExecutionCompleted" => 2, _ => 0 };
        if (data.Kind == "playback" && root.TryGetProperty("Events", out var events) && events.ValueKind == System.Text.Json.JsonValueKind.Array)
            foreach (var item in events.EnumerateArray())
                if (item.TryGetProperty("occurrence", out var value))
                    yield return value.ValueKind == System.Text.Json.JsonValueKind.Number ? value.GetInt32() : value.GetString() switch { "ExecutionStarted" => 1, "ExecutionCompleted" => 2, _ => 0 };
    }
    private async Task Stop(Guid session, bool remember = true)
    {
        if (active.Remove(session, out var entry)) { if (!entry.ExecutionCompleted) report(session + " | Receção de dados interrompida"); await entry.Audio.DisposeAsync(); }
        if (ended.Count >= 10000) ended.Clear();
        if (remember) ended.Add(session);
    }
    private async Task Watch()
    {
        try { while (true) { await Task.Delay(1000, lifetime.Token); await gate.WaitAsync(lifetime.Token); try { foreach (var id in active.Where(p => p.Value.Lease <= DateTimeOffset.UtcNow).Select(p => p.Key).ToArray()) await Stop(id, false); } finally { gate.Release(); } } }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); await watchdog; await gate.WaitAsync();
        try { foreach (var id in active.Keys.ToArray()) await Stop(id); }
        finally { gate.Release(); gate.Dispose(); lifetime.Dispose(); }
    }
}
