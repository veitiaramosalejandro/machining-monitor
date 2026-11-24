using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Persistence;

namespace MachiningMonitor.Service.Recording;
public static class RecordingArtifacts
{

    /// <summary>Creates a public context snapshot that retains the permanent machine GUID and readable machine name.</summary>
    public static JsonObject Context(MachiningContext? c, Guid machine, string machineName = "") => JsonSerializer.SerializeToNode(new { Simulation = c?.Simulation ?? 0, ProgramName = c?.ProgramName ?? "", ProgramPath = c?.ProgramPath ?? "", MachineId = machine, MachineName = c?.MachineName ?? machineName, Machine = c?.MachineName ?? (string.IsNullOrEmpty(machineName) ? machine.ToString("D") : machineName), Operator = c?.Operator ?? "", Work = c?.Work ?? "", Part = c?.Part ?? "", PartMaterial = c?.PartMaterial?.ToString() ?? "", PartMaterialDesignation = c?.PartMaterialDesignation, Operation = c?.Operation ?? "", Strategy = c?.Strategy?.ToString() ?? "", Tool = new { Tool = c?.Tool ?? "", Type = c?.ToolType?.ToString() ?? "", TypeDesignation = c?.ToolTypeDesignation, Material = c?.ToolMaterial?.ToString() ?? "", MaterialDesignation = c?.ToolMaterialDesignation, HeightMm = c?.ToolHeightMm, DiameterMm = c?.ToolDiameterMm, CornerRadiusMm = c?.ToolCornerRadiusMm, Flutes = c?.ToolTeethCount, RemainingUsePercent = c?.ToolRemainingUsePercent, UsageTimeAtProgramStartMinutes = c?.ToolUsageTimeAtProgramStartMinutes, UsageTimeMinutes = c?.ToolUsageTimeMinutes }, Parameters = new { StkXY = c?.StockXYMm, StkZ = c?.StockZMm, IncXY = c?.IncrementXYMm, IncZ = c?.IncrementZMm, SpindleSpeed = new { ProgrammedRpm = c?.ProgrammedSpindleRpm, AdjustmentPercent = c?.SpindleOverridePercent, AdjustedRpm = c?.AdjustedSpindleRpm }, FeedRate = new { ProgrammedMmPerMin = c?.ProgrammedFeedMmPerMin, AdjustmentPercent = c?.FeedOverridePercent, AdjustedMmPerMin = c?.AdjustedFeedMmPerMin } }, MachineState = c?.MachineState?.ToString(), MachineActivity = c?.MachineActivity?.ToString(), QualityClassification = c?.QualityClassification?.ToString(), ActualSpindleRpm = c?.ActualSpindleRpm, ActualFeedMmPerMin = c?.ActualFeedMmPerMin, SPowerPercent = c?.SPowerPercent, WPowerPercent = c?.WPowerPercent, Notes = c?.Notes ?? "" })!.AsObject();

    /// <summary>Exports capture metadata, context and event history into the execution&apos;s existing recording folder.</summary>
    public static void Write(ExecutionRecording e, MachineRecordingConfiguration config, RecordingJournal journal)
    {
        // Use the journal as the durable source of events and retain partial-capture diagnostics even when the execution completes.
        if (e.Folder is null)
            return;
        var folder = e.Folder;
        var start = e.CaptureStartedAtUtc ?? e.DriverStartedAtUtc;
        var messages = journal.Messages(e.MachineId, e.ExecutionId);
        var initial = journal.Context(e.MachineId, e.DriverSessionId, e.DriverStartedAtUtc, messages.Where(x => x.MessageId == e.StartEventId).Select(x => JsonSerializer.Deserialize<MachiningEvent>(x.Payload, MessageEnvelope.Json)?.ContextId).FirstOrDefault());
        // The start event is authoritative for the recording's displayed program name.
        var startEvent = messages.Where(x => x.MessageId == e.StartEventId)
            .Select(x => JsonSerializer.Deserialize<MachiningEvent>(x.Payload, MessageEnvelope.Json)).FirstOrDefault();
        if (initial is not null && !string.IsNullOrWhiteSpace(startEvent?.ProgramName))
            initial.ProgramName = startEvent.ProgramName;
        var contexts = new SortedDictionary<double, object>
        {
            [0] = new
            {
                id = "initial",
                timestamp_seconds = 0.0,
                context = Context(initial, e.MachineId, e.MachineName)
            }
        };
        var quality = 0;
        var state = "machining";
        var parameters = Context(initial, e.MachineId, e.MachineName)["Parameters"]!.DeepClone();
        var annotations = new List<object>();
        foreach (var message in messages)
        {
            var relative = (message.OccurredAtUtc - start).TotalSeconds;
            var seconds = Math.Max(0, relative);
            // Ordinary events outside recorded media remain only in the raw messages; the triggering start is anchored below.
            var within = e.State is "starting" or "recording" || seconds <= e.DurationSeconds;
            if (message.Kind != "event")
                continue;
            var item = JsonSerializer.Deserialize<MachiningEvent>(message.Payload, MessageEnvelope.Json)!;
            // The command that triggered capture normally predates its first media sample.
            // Show that original event at playback zero without altering its driver timestamp.
            var initialStart = item.Occurrence == EventOccurrence.ExecutionStarted && item.EventId == e.StartEventId;
            if (item.Occurrence == EventOccurrence.ExecutionStarted && !initialStart)
                continue;
            // Simulated status changes share the original start instant, before the first media sample.
            var initialStatus = item.Simulation == 1 && item.OccurredAtUtc == e.DriverStartedAtUtc &&
                item.Occurrence is EventOccurrence.MachineStateChanged or EventOccurrence.MachineActivityChanged;
            if (initialStart || initialStatus)
                seconds = 0;
            else if (!within || relative < 0)
                continue;
            double? Number(string name) => item.Value is { ValueKind: JsonValueKind.Object } value &&
                value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number &&
                property.TryGetDouble(out var number) ? number : ScalarNumber(name);
            double? ScalarNumber(string name)
            {
                if (item.Value is not { ValueKind: JsonValueKind.Number } scalar || !scalar.TryGetDouble(out var number)) return null;
                return (item.Occurrence, name) switch
                {
                    (EventOccurrence.FeedAdjusted, "feedOverridePercent") => number,
                    (EventOccurrence.SpindleAdjusted, "spindleOverridePercent") => number,
                    (EventOccurrence.QualityClassificationChanged, "classification") => number,
                    _ => null
                };
            }
            string? Text(string name) => item.Value is { } value && value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
            string? ScalarText() => item.Value is { } scalar && scalar.ValueKind == JsonValueKind.String ? scalar.GetString() : null;
            var atomicState = item.Occurrence == EventOccurrence.MachineStateChanged ? (ContextProjection.TryEnum<MachineState>(item.Value, out var parsedState) ? parsedState.ToString() : ScalarText()) : Text("state");
            var atomicClassification = Number("classification");
            if (atomicClassification is null && item.Occurrence == EventOccurrence.QualityClassificationChanged &&
                item.Value is { ValueKind: JsonValueKind.String } classificationValue &&
                Enum.TryParse<QualityClassification>(classificationValue.GetString(), true, out var parsedClassification))
                atomicClassification = (int)parsedClassification;
            var atomicSpindleAdjusted = Number("adjustedSpindleRpm");
            var atomicFeedAdjusted = Number("adjustedFeedMmPerMin");
            var atomicFeedOverride = Number("feedOverridePercent");
            var atomicSpindleOverride = Number("spindleOverridePercent");
            if (atomicClassification is { } classification)
                quality = (int)classification;
            if (atomicState is not null)
                state = atomicState.ToLowerInvariant() switch
                {
                    "running" => "running", "paused" => "paused", "alarm" => "alarm", "idle" => "idle", "stopped" => "stopped", _ => "unknown"
                };
            var stateChanged = item.Occurrence == EventOccurrence.MachineStateChanged || atomicState is not null;
            var spindleChanges = new List<string>();
            var feedChanges = new List<string>();
            var spindleOverride = atomicSpindleOverride;
            var adjustedSpindle = atomicSpindleAdjusted;
            var feedOverride = atomicFeedOverride;
            var adjustedFeed = atomicFeedAdjusted;
            if (spindleOverride is not null)
            {
                parameters["SpindleSpeed"]!["AdjustmentPercent"] = spindleOverride;
                spindleChanges.Add("AdjustmentPercent");
            }

            if (adjustedSpindle is not null)
            {
                parameters["SpindleSpeed"]!["AdjustedRpm"] = adjustedSpindle;
                spindleChanges.Add("AdjustedRpm");
            }

            if (feedOverride is not null)
            {
                parameters["FeedRate"]!["AdjustmentPercent"] = feedOverride;
                feedChanges.Add("AdjustmentPercent");
            }

            if (adjustedFeed is not null)
            {
                parameters["FeedRate"]!["AdjustedMmPerMin"] = adjustedFeed;
                feedChanges.Add("AdjustedMmPerMin");
            }

            annotations.Add(new { id = item.EventId.ToString(), timestamp_seconds = seconds, quality, occurrence = item.Occurrence.ToString(), value = item.Value, observations = item.Notes ?? item.Occurrence.ToString(), observations_format = "manual", created_at_utc = message.ReceivedAtUtc, updated_at_utc = message.ReceivedAtUtc, machine_state = state, machine_state_label = state, event_changes = new { quality = atomicClassification is not null, machine_state = stateChanged }, parameters = parameters.DeepClone(), parameter_changes = new { SpindleSpeed = spindleChanges.ToArray(), FeedRate = feedChanges.ToArray() }, occurrences = Array.Empty<string>(), driver = item });
        }

        Json(folder, "contexts.json", new { schema_version = 1, time_reference = "playback_seconds", contexts = contexts.Values.ToArray() });
        Json(folder, "events.json", new { schema_version = 1, time_reference = "playback_seconds", annotations });
        Json(folder, "driver_messages.json", new { schema_version = 1, machine_id = e.MachineId, execution_id = e.ExecutionId, messages = messages.Select(x => new { x.MessageId, x.Kind, x.OccurredAtUtc, x.ReceivedAtUtc, payload = JsonNode.Parse(x.Payload) }) });
        var sync = CaptureArguments.Sync(config);
        var cameras = config.Mode == "AUDIO" ? [] : config.Cameras.Where(x => x.Enabled).ToArray();
        Json(folder, "metadata.json", new { StartTime = start, EndTime = e.CaptureEndedAtUtc ?? start.AddSeconds(e.DurationSeconds), e.DurationSeconds, Duration = TimeSpan.FromSeconds(e.DurationSeconds).ToString(@"hh\:mm\:ss\.fff"), config.Mode, VideoFile = config.Mode == "AUDIO" ? null : "video_%06d.mp4", AudioFile = config.Mode == "VIDEO" ? null : "audio_%06d.wav", config.SegmentMinutes, VideoSegmentation = config.Mode == "AUDIO" ? null : "H264_ForcedKeyframes_MinDuration", Synchronization = new { sync.AudioDelayMs, sync.VideoDelayMs, sync.OffsetsMs, sync.ClockMode }, RecordingScriptVersion = 319, RecordingServiceVersion = 58, config.AudioVolumePercent, AudioBufferMilliseconds = config.AudioBufferMilliseconds, config.AudioSourceType, VideoFiles = Files(folder, "video_*.mp4"), AudioFiles = Files(folder, "audio_*.wav"), Cameras = cameras.Select((c, i) =>
        {
            var index = config.Cameras.IndexOf(c);
            var prefix = index == 0 ? "video" : $"camera_{index + 1:00}";
            return new
            {
                c.Name,
                VideoFile = prefix + "_%06d.mp4",
                SegmentList = prefix + "_segments.csv",
                Files = Files(folder, prefix + "_*.mp4")
            };
        }), e.MachineId, e.MachineName, e.ExecutionId, e.DriverSessionId, e.DriverStartedAtUtc, e.DriverEndedAtUtc, RecordingState = e.State, e.Detail, e.ConfigurationRevision, ProgramName = initial?.ProgramName, ProgramPath = initial?.ProgramPath });
    }

    /// <summary>Checks whether usable video output exists instead of treating any placeholder MP4 filename as recorded footage.</summary>
    public static bool HasRecordedVideo(string folder) => Directory.GetFiles(folder, "*.mp4").Where(path => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"^(video|camera_\d+)_\d+\.mp4$")).Any(path => MediaDuration161.Read(path, true) > 0);

    /// <summary>Calculates the recording timeline duration from segment timing and media data, including continuation parts.</summary>
    public static double Duration(string folder)
    {
        if (Directory.GetFiles(folder, "*_segments_part*.csv").Length > 0)
        {
            var ends = Directory.GetFiles(folder, "*_segments.csv").SelectMany(File.ReadLines).Select(line => double.TryParse(line.Split(',').Last(), System.Globalization.CultureInfo.InvariantCulture, out var end) ? end : 0).Where(double.IsFinite);
            return ends.DefaultIfEmpty(0).Max();
        }

        // A surviving secondary camera may be the only source left.
        var groups = Directory.GetFiles(folder, "*.mp4").Concat(Directory.GetFiles(folder, "audio_*.wav")).GroupBy(file => System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(file), @"_\d+\.(?:mp4|wav)$", ""));
        return groups.Select(group => group.Select(file => MediaDuration161.Read(file, file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))).Where(duration => duration >= 0 && double.IsFinite(duration)).Sum()).DefaultIfEmpty(0).Max();
    }

    /// <summary>Returns deterministically ordered media filenames matching the requested recording-folder pattern.</summary>
    public static string? [] Files(string folder, string pattern) => Directory.GetFiles(folder, pattern).Order(StringComparer.Ordinal).Select(Path.GetFileName).ToArray();

    /// <summary>Atomically writes a JSON artifact into the execution folder using the shared metadata serialization settings.</summary>
    public static void Json(string folder, string name, object data) => AtomicFile.Write(Path.Combine(folder, name), JsonSerializer.Serialize(data, RecordingConfigurationStore.Json));

    /// <summary>Creates playback and diagnostic support files for the selected source layout without exposing saved passwords.</summary>
    public static void Diagnostics(string folder, MachineRecordingConfiguration config)
    {
        var issues = new List<string>();
        var counts = new Dictionary<string, int>();
        var prefixes = new List<string>();
        if (config.Mode != "VIDEO")
            prefixes.Add("audio");
        if (config.Mode != "AUDIO")
            for (var i = 0; i < config.Cameras.Count; i++)
                if (config.Cameras[i].Enabled)
                    prefixes.Add(i == 0 ? "video" : $"camera_{i + 1:00}");
        foreach (var prefix in prefixes)
        {
            counts[prefix] = Files(folder, prefix + (prefix == "audio" ? "_*.wav" : "_*.mp4")).Length;
            foreach (var file in Files(folder, prefix + (prefix == "audio" ? "_*.wav" : "_*.mp4")))
                if (MediaDuration161.Read(Path.Combine(folder, file!), prefix != "audio") < 0)
                    issues.Add("Unreadable media header; interrupted final block: " + file);
            if (counts[prefix] == 0)
                issues.Add("No segments recorded: " + prefix);
            var path = Path.Combine(folder, prefix + "_segments.csv");
            if (!File.Exists(path))
            {
                issues.Add("Missing segment list: " + prefix);
                continue;
            }

            double? previous = null;
            foreach (var line in File.ReadLines(path))
            {
                // Generated filenames contain no commas. Strip the two timing columns from the right.
                var parts = line.Split(',');
                if (parts.Length < 3 || !double.TryParse(parts[^2], System.Globalization.CultureInfo.InvariantCulture, out var from) || !double.TryParse(parts[^1], System.Globalization.CultureInfo.InvariantCulture, out var to))
                {
                    issues.Add("Invalid segment timing: " + prefix);
                    continue;
                }

                if (previous is not null && Math.Abs(from - previous.Value) > 1)
                    issues.Add("Discontinuous timeline: " + prefix);
                if (to - from > config.SegmentMinutes * 90 + 1)
                    issues.Add("Long segment: " + prefix);
                previous = to;
            }
        }

        Json(folder, "segment_diagnostics.json", new { ScriptVersion = 319, ServiceVersion = 49, SegmentSeconds = config.SegmentMinutes * 60, Counts = counts, Issues = issues });
    }
}
