using System.Globalization;
using System.Text.Json;

namespace MachiningMonitor.Service.Recording;

/// <summary>
/// Preserves timeline offsets, source identities and merged segment lists when capture continues with a
/// reduced set of available inputs.
/// </summary>
public static class RecordingContinuation
{

    /// <summary>Creates an independent configuration snapshot so source reduction does not mutate the original recording settings.</summary>
    public static MachineRecordingConfiguration Clone(MachineRecordingConfiguration config) => JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(config, RecordingConfigurationStore.Json), RecordingConfigurationStore.Json)!;

    /// <summary>Moves selected cameras into the initial primary-output order before any capture filenames are assigned.</summary>
    public static void PrepareInitialCameraOrder(MachineRecordingConfiguration config)
    {
        // The first selected camera is the primary output for this recording.
        // Do this only before the initial launch; later continuations retain file identities.
        config.Cameras = config.Cameras.OrderByDescending(camera => camera.Enabled).ToList();
    }

    /// <summary>Removes unavailable sources from the working configuration and selects the remaining capture mode.</summary>
    public static bool Reduce(MachineRecordingConfiguration config, RecordingSources.Availability[] sources)
    {
        // Keep the surviving sources only; return whether a usable reduced capture configuration remains.
        var cameras = config.Mode == "AUDIO" ? [] : config.Cameras.Where(c => c.Enabled).ToArray();
        for (var i = 0; i < cameras.Length; i++)
            if (!sources[i].Available)
                cameras[i].Enabled = false;
        var haveVideo = config.Mode != "AUDIO" && config.Cameras.Any(c => c.Enabled);
        var haveAudio = config.Mode != "VIDEO" && sources.Any(s => s.Kind == "audio" && s.Available);
        if (!haveVideo && !haveAudio)
            return false;
        config.Mode = haveVideo && haveAudio ? "VIDEO_AUDIO" : haveVideo ? "VIDEO" : "AUDIO";
        return true;
    }

    /// <summary>Checks whether a confirmed source failure can be recovered under the selected policy.</summary>
    public static bool CanContinueAfterFailure(MachineRecordingConfiguration config, RecordingSources.Availability[] sources)
    {
        // Healthy-source encoder/storage failures must never cause an automatic restart loop.
        if (!sources.Any(source => !source.Available) || !sources.Any(source => source.Available))
            return false;
        if (config.StopOnlyWhenAllDevicesUnavailable)
            return true;
        // The narrower fallback permits losing cameras, but still requires external audio.
        return config.Mode == "VIDEO_AUDIO" && config.AllowAudioOnlyFallback && sources.Any(source => source.Kind == "camera" && !source.Available) && sources.Any(source => source.Kind == "audio" && source.Available);
    }

    /// <summary>Accumulates source-specific failures across continuation attempts without losing earlier diagnostics.</summary>
    public static void RememberFailures(MachineRecordingConfiguration config, RecordingSources.Availability[] sources, Dictionary<string, RecordingSources.Availability> failures)
    {
        var cameras = config.Mode == "AUDIO" ? [] : config.Cameras.Where(c => c.Enabled).ToArray();
        var cameraIndex = 0;
        foreach (var source in sources)
        {
            var key = "audio";
            if (source.Kind == "camera")
            {
                var camera = cameras[cameraIndex++];
                key = "camera:" + camera.Url + "\n" + camera.Username;
            }

            if (!source.Available)
                failures[key] = source;
        }
    }

    /// <summary>Builds a readable summary of the sources that failed during this recording.</summary>
    public static string FailureSummary(IEnumerable<RecordingSources.Availability> failures)
    {
        var items = failures.ToArray();
        return items.Length == 0 ? "" : " Dispositivos em falha durante esta gravação: " + string.Join("; ", items.Select(s => (s.Kind == "camera" ? "Câmara" : "Áudio") + " «" + s.Name + "»")) + ". A gravação pode não conter todos os dados necessários.";
    }

    /// <summary>Formats the partial-source warning while naming each unavailable input.</summary>
    public static string Warning(IEnumerable<RecordingSources.Availability> sources) => string.Join(" ", sources.Where(s => !s.Available).Select(s => "O dispositivo falhou: «" + s.Name + "».")) + " A gravação continua com os dispositivos disponíveis e pode não conter todos os dados necessários.";

    /// <summary>Rebuilds merged segment lists from persisted continuation metadata after an interrupted finalization.</summary>
    public static void RecoverLists(string folder)
    {
        var manifest = Path.Combine(folder, "recording_parts.json");
        if (!File.Exists(manifest))
            return;
        using var document = JsonDocument.Parse(File.ReadAllText(manifest));
        foreach (var part in document.RootElement.EnumerateArray())
            MergeLists(folder, part.GetProperty("Part").GetInt32(), part.GetProperty("TimelineOffsetSeconds").GetDouble());
    }

    /// <summary>Merges one continuation part&apos;s segment timing into the shared recording timeline without duplicating entries.</summary>
    public static void MergeLists(string folder, int part, double offset)
    {
        // Shift part-local times by the persisted offset and use merge markers to make recovery repeatable.
        if (part == 0)
            return;
        foreach (var path in Directory.GetFiles(folder, $"*_segments_part{part:00}.csv"))
        {
            var destination = path.Replace($"_part{part:00}.csv", ".csv", StringComparison.Ordinal);
            // A marker prevents retries from duplicating timeline entries.
            if (File.Exists(path + ".merged"))
                continue;
            var lines = new List<string>();
            foreach (var line in File.ReadLines(path))
            {
                var pieces = line.Split(',');
                if (pieces.Length < 3 || !double.TryParse(pieces[^2], CultureInfo.InvariantCulture, out var from) || !double.TryParse(pieces[^1], CultureInfo.InvariantCulture, out var to))
                    continue;
                pieces[^2] = (from + offset).ToString("F6", CultureInfo.InvariantCulture);
                pieces[^1] = (to + offset).ToString("F6", CultureInfo.InvariantCulture);
                lines.Add(string.Join(',', pieces));
            }

            // Atomic rewrite with marker persisted together through content comparison.
            var existing = File.Exists(destination) ? File.ReadAllLines(destination).ToList() : [];
            foreach (var line in lines)
                if (!existing.Contains(line, StringComparer.Ordinal))
                    existing.Add(line);
            AtomicFile.Write(destination, string.Join(Environment.NewLine, existing) + Environment.NewLine);
            AtomicFile.Write(path + ".merged", "merged");
        }
    }
}
