// Modulo: RecordingLog.cs
// Apresentacao e composicao de mensagens de diagnostico da captura; separa detalhes tecnicos de resumos legiveis.

using System.Text.RegularExpressions;

namespace MachiningMonitor.Service.Recording;

public static class RecordingLog
{
    public static string Redact(string text)
    {
        text = Regex.Replace(text, @"(?im)^.*(?:Authorization|Proxy-Authorization)\s*:.*$", "[autenticação ocultada]");
        text = Regex.Replace(text, @"(?i)rtsps?://[^\s\x22<>]+", "[endereço RTSP ocultado]");
        return text;
    }
    public static async Task<(string Text, bool Truncated)> Read(string path, CancellationToken token)
    {
        const int limit = 128 * 1024;
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var truncated = file.Length > limit;
        if (truncated) file.Seek(-limit, SeekOrigin.End);
        using var reader = new StreamReader(file);
        if (truncated) await reader.ReadLineAsync(token); // Avoid exposing a partial credential-bearing line.
        var buffer = new char[limit]; var count = await reader.ReadBlockAsync(buffer.AsMemory(), token);
        var text = new string(buffer, 0, count);
        return (Redact(text), truncated);
    }
}
