using System.Globalization;

namespace MachiningMonitor.Service.Recording;
// Builds segment, source and synchronization arguments. No shell is used.
public static class CaptureArguments
{
    /// <summary>Builds a source URI with escaped credentials while keeping secrets out of public configuration snapshots.</summary>
    public static string Endpoint(string url, string username, string? password)
    {
        if (string.IsNullOrEmpty(username))
            return url;
        var uri = new UriBuilder(url)
        {
            UserName = Uri.EscapeDataString(username),
            Password = Uri.EscapeDataString(password ?? "")
        };
        return uri.Uri.AbsoluteUri;
    }

    /// <summary>Converts configured camera offsets into non-negative audio/video delays and the selected capture clock mode.</summary>
    public static (int AudioDelayMs, int[] VideoDelayMs, int[] OffsetsMs, string ClockMode) Sync(MachineRecordingConfiguration config)
    {
        var offsets = config.Cameras.Where(x => x.Enabled).Select(x => config.Mode == "VIDEO_AUDIO" ? x.AudioSyncMs : 0).ToArray();
        var audio = config.Mode == "VIDEO_AUDIO" && offsets.Length > 0 ? Math.Max(0, offsets.Max()) : 0;
        return (audio, offsets.Select(x => audio - x).ToArray(), offsets, config.Mode == "VIDEO_AUDIO" ? "ArrivalClock" : "Independent");
    }

    /// <summary>Builds the FFmpeg argument list for the selected cameras, external audio, synchronization and segment outputs.</summary>
    public static List<string> Build(MachineRecordingConfiguration config, string folder, int part = 0)
    {
        // Pass arguments as separate values rather than shell text; continuation parts must retain their existing output identities.
        config.Validate();
        var args = new List<string>
        {
            "-hide_banner",
            "-nostats",
            "-loglevel",
            "verbose",
            "-debug_ts",
            "-n"
        };
        var cameras = config.Mode == "AUDIO" ? [] : config.Cameras.Where(x => x.Enabled).ToArray();
        var combined = config.Mode == "VIDEO_AUDIO";
        foreach (var camera in cameras)
            Input(args, Endpoint(camera.Url, camera.Username, camera.Password), combined);
        if (config.Mode != "VIDEO")
        {
            if (config.AudioSourceType == "RTSP")
                Input(args, Endpoint(config.AudioRtspUrl, config.AudioRtspUsername, config.AudioRtspPassword), combined);
            else
            {
                if (combined)
                    args.AddRange(["-use_wallclock_as_timestamps", "1", "-isync", "0"]);
                args.AddRange(["-fflags", "nobuffer", "-thread_queue_size", "1024", "-f", "dshow", "-audio_buffer_size", config.AudioBufferMilliseconds.ToString(CultureInfo.InvariantCulture), "-i", "audio=" + config.AudioDevice]);
            }
        }

        var sync = Sync(config);
        var clock = combined ? "asetpts=N/SR/TB+STARTPTS,aresample=48000:first_pts=0" : "asetpts=PTS-STARTPTS";
        var gainDb = config.AudioSourceType == "Local" ? 0 : config.AudioRtspProfiles.FirstOrDefault(x => x.AudioRtspUrl == config.AudioRtspUrl && x.AudioRtspUsername == config.AudioRtspUsername)?.GainDb ?? config.AudioRtspGainDb;
        var gain = N(config.AudioVolumePercent / 100 * Math.Pow(10, gainDb / 20));
        var seconds = config.SegmentMinutes * 60;
        for (var i = 0; i < cameras.Length; i++)
        {
            var originalIndex = config.Cameras.IndexOf(cameras[i]);
            var prefix = originalIndex == 0 ? "video" : $"camera_{originalIndex + 1:00}";
            var videoFilter = combined ? "setpts=PTS" : "setpts=PTS-STARTPTS";
            var audioFilter = clock + ",volume=" + gain;
            if (combined && sync.VideoDelayMs[i] > 0)
            {
                videoFilter += ",tpad=start_duration=" + N(sync.VideoDelayMs[i] / 1000.0) + ":start_mode=add:color=black";
                audioFilter += $",adelay={sync.VideoDelayMs[i]}:all=1";
            }

            if (combined)
                videoFilter += ",fps=fps='if(between(source_fps,1,120),source_fps,25)':start_time=0:round=near";
            args.AddRange(["-map", $"{i}:v:0", "-map", $"{i}:a:0?", "-c:v", "libx264", "-preset", config.VideoPreset, "-crf", config.VideoCrf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p", "-flags", "+cgop", "-sc_threshold", "0", "-force_key_frames", $"expr:gte(t,n_forced*{N(seconds)})", "-fps_mode", "passthrough", "-c:a", "aac", "-b:a", "64k", "-filter:a", audioFilter, "-f", "segment", "-reference_stream", "v:0", "-segment_time", N(seconds), "-min_seg_duration", N(seconds * .9), "-segment_time_delta", "0.05", "-reset_timestamps", "1", "-segment_list_type", "csv", "-segment_list", Path.Combine(folder, prefix + "_segments.csv"), "-vf", videoFilter, Path.Combine(folder, prefix + "_%06d.mp4")]);
        }

        if (config.Mode != "VIDEO")
        {
            var filter = clock + ",volume=" + gain + (sync.AudioDelayMs > 0 ? $",adelay={sync.AudioDelayMs}:all=1" : "");
            args.AddRange(["-map", $"{cameras.Length}:a:0", "-c:a", "pcm_s16le", "-filter:a", filter, "-f", "segment", "-segment_time", N(seconds), "-segment_time_delta", "0", "-reset_timestamps", "1", "-segment_list_type", "csv", "-segment_list", Path.Combine(folder, "audio_segments.csv"), Path.Combine(folder, "audio_%06d.wav")]);
        }

        if (part > 0)
        {
            for (var i = 0; i < args.Count; i++)
            {
                if (args[i] == "-segment_list")
                {
                    var path = args[i + 1];
                    args[i + 1] = Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + $"_part{part:00}.csv");
                }

                if (args[i].Contains("_%06d.", StringComparison.Ordinal))
                {
                    var file = Path.GetFileName(args[i]);
                    var pieces = file.Split("_%06d.", StringSplitOptions.None);
                    var numbers = Directory.GetFiles(folder, pieces[0] + "_*." + pieces[1]).Select(p => int.TryParse(Path.GetFileNameWithoutExtension(p).Split('_').Last(), out var number) ? number : -1);
                    var next = numbers.DefaultIfEmpty(-1).Max() + 1;
                    args.InsertRange(i, ["-segment_start_number", next.ToString(CultureInfo.InvariantCulture)]);
                    i += 2;
                }
            }
        }

        return args;
    }

    /// <summary>Appends bounded RTSP input settings and the selected timestamp policy before one input URI.</summary>
    private static void Input(List<string> args, string url, bool commonClock)
    {
        if (commonClock)
            args.AddRange(["-use_wallclock_as_timestamps", "1", "-isync", "0"]);
        args.AddRange(["-fflags", "nobuffer", "-thread_queue_size", "1024", "-rtsp_transport", "tcp", "-timeout", "10000000", "-analyzeduration", "500000", "-probesize", "1048576", "-i", url]);
    }

    /// <summary>Formats a numeric FFmpeg argument with an invariant decimal separator regardless of Windows regional settings.</summary>
    private static string N(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);
}
