namespace MachiningMonitor.Service.Recording;

/// <summary>
/// Builds operator-facing capture failure explanations using process diagnostics and current source
/// availability.
/// </summary>
public static class RecordingFailureDiagnosis
{

    /// <summary>Explains a required source that was never configured, before launching an availability probe.</summary>
    public static string? Missing(MachineRecordingConfiguration config)
    {
        var missing = new List<string>();
        if (config.Mode != "AUDIO" && !config.Cameras.Any(c => c.Enabled))
            missing.Add("Não existem câmaras selecionadas.");
        if (config.Mode != "VIDEO" && string.IsNullOrWhiteSpace(config.AudioRtspUrl))
            missing.Add("Não existe uma fonte de áudio RTSP selecionada.");
        return missing.Count == 0 ? null : string.Join(" ", missing);
    }

    /// <summary>Combines a capture failure with source checks to distinguish unavailable devices from processing failures.</summary>
    public static async Task<string> Explain(string ffmpeg, MachineRecordingConfiguration config, string reason, Action<RecordingSources.Availability[]>? onChecked = null, RecordingSources.Availability[]? knownSources = null)
    {
        // Reuse known availability results when supplied so a finalization message does not unnecessarily probe devices again.
        if (Missing(config)is { } missing)
            return "A gravação falhou ao iniciar. " + missing;
        try
        {
            // Probe only after capture has released its inputs. Availability now is evidence,
            // not proof of a transient failure at an earlier instant.
            var sources = knownSources ?? await RecordingSources.Check(ffmpeg, config, config.AudioBufferMilliseconds, CancellationToken.None);
            if (sources is null)
                return reason + " Não foi possível verificar as fontes: existe outra verificação em curso.";
            onChecked?.Invoke(sources);
            var unavailable = sources.Where(s => !s.Available).ToArray();
            if (unavailable.Length == 0)
                return reason + " As fontes responderam à verificação após a falha. A causa não foi confirmada. Consulte o log.";
            return reason + " Verificação após a falha: " + string.Join(" ", unavailable.Select(s => (s.Kind == "camera" ? "Câmara" : "Áudio") + " «" + s.Name + "»: " + s.Information));
        }
        catch (Exception error)when (error is not OutOfMemoryException)
        {
            return reason + " Não foi possível concluir a verificação das fontes. Consulte o log.";
        }
    }
}
