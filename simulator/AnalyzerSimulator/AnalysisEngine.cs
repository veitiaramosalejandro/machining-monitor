using System.Diagnostics;
using MachiningMonitor.Contracts;

namespace AnalyzerSimulator;

public sealed class AnalysisEngine(string ffmpegPath, Action<string> report) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly HashSet<Guid> ended = [];
    private CancellationTokenSource? cancellation;
    private Task? reader;
    private Guid current;
    private string state = "À escuta";

    public async Task<AnalysisAccepted> StartAsync(AnalysisStart request)
    {
        if (request.SessionId == Guid.Empty || !Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || url.Scheme != "rtsp") throw new ArgumentException("URL RTSP ou sessão inválidos.");
        await gate.WaitAsync();
        try
        {
            if (request.SessionId == current || ended.Contains(request.SessionId)) return new(request.SessionId, state);
            await StopCurrent();
            current = request.SessionId; state = "Iniciar análise";
            report(state + " | URL: " + request.Url + " | Utilizador: " + request.Username);
            cancellation = new CancellationTokenSource();
            reader = ReadAudio(request, cancellation.Token);
            return new(current, state);
        }
        finally { gate.Release(); }
    }

    public async Task<AnalysisAccepted> StopAsync(Guid session)
    {
        await gate.WaitAsync();
        try
        {
            if (session == current) await StopCurrent();
            else ended.Add(session);
            return new(session, "Análise terminada");
        }
        finally { gate.Release(); }
    }

    private async Task StopCurrent()
    {
        if (current == Guid.Empty) return;
        var previous = current; current = Guid.Empty;
        cancellation?.Cancel();
        if (reader is not null) try { await reader; } catch (OperationCanceledException) { }
        cancellation?.Dispose(); cancellation = null; reader = null;
        if (ended.Count > 1024) ended.Clear();
        ended.Add(previous); state = "Análise terminada"; report(state);
    }

    private async Task ReadAudio(AnalysisStart request, CancellationToken token)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        var url = new UriBuilder(request.Url);
        if (!string.IsNullOrEmpty(request.Username)) { url.UserName = Uri.EscapeDataString(request.Username); url.Password = Uri.EscapeDataString(request.Password); }
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-fflags", "nobuffer", "-flags", "low_delay", "-probesize", "32", "-analyzeduration", "0", "-rtsp_transport", "tcp", "-timeout", "5000000", "-i", url.Uri.AbsoluteUri, "-vn", "-f", "s16le", "-ac", "1", "-ar", "16000", "pipe:1" }) process.StartInfo.ArgumentList.Add(argument);
        try
        {
            process.Start();
            using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
            var errors = process.StandardError.ReadToEndAsync();
            var bytes = new byte[3200]; bool received = false; long frames = 0;
            while (await process.StandardOutput.BaseStream.ReadAsync(bytes, token) is var count && count > 0)
            {
                token.ThrowIfCancellationRequested(); frames += count / 2;
                if (!received) { received = true; state = "A analisar áudio..."; report(state); }
            }
            await process.WaitForExitAsync(token);
            var error = await errors;
            if (!token.IsCancellationRequested) report(process.ExitCode != 0 ? "Erro ao receber áudio: " + error.Replace(request.Password.Length > 0 ? request.Password : "\0", "***").Trim() : $"Stream terminado ({frames} amostras). A aguardar comando de paragem.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { if (!token.IsCancellationRequested) report("Erro ao receber áudio: " + e.Message); }
        finally { try { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } } catch (InvalidOperationException) { } }
    }

    public async ValueTask DisposeAsync() { await gate.WaitAsync(); try { await StopCurrent(); } finally { gate.Release(); gate.Dispose(); } }
}
