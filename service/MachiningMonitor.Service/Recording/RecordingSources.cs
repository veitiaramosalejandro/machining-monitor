using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MachiningMonitor.Service.Recording;
public static class RecordingSources
{
    public sealed record AudioDevice(string Name, string InputName);

    /// <summary>Enumerates Windows DirectShow audio inputs by parsing FFmpeg&apos;s device listing and alternate input names.</summary>
    public static async Task<List<AudioDevice>> AudioDevices(string ffmpeg, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        var(_, text, _) = await Run(ffmpeg, ["-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy"], 5, token);
        var result = new List<AudioDevice>();
        foreach (var line in text.Split('\n'))
        {
            var audio = Regex.Match(line, "\"([^\"]+)\" \\(audio\\)");
            if (audio.Success)
                result.Add(new(audio.Groups[1].Value, audio.Groups[1].Value));
            else if (result.Count > 0)
            {
                var alternative = Regex.Match(line, "Alternative name \"([^\"]+)\"");
                if (alternative.Success)
                    result[^1] = result[^1] with
                    {
                        InputName = alternative.Groups[1].Value
                    };
            }
        }

        return result;
    }

    public const int AvailabilityTimeoutSeconds = 5;

    /// <summary>Probes a camera by requiring decoded video frames within the source availability deadline.</summary>
    public static Task<bool> Camera(string ffmpeg, CameraConfiguration camera, CancellationToken token) => Probe(ffmpeg, ["-nostdin", "-hide_banner", "-loglevel", "error", "-rtsp_transport", "tcp", "-timeout", "5000000", "-analyzeduration", "1000000", "-i", CaptureArguments.Endpoint(camera.Url, camera.Username, camera.Password), "-map", "0:v:0", "-frames:v", "1", "-f", "null", "-", "-progress", "pipe:1"], @"(?m)^frame=\s*[1-9]\d*\s*$", token);

    /// <summary>Builds an audio probe for the selected local or RTSP source and requires decoded audio progress.</summary>
    public static Task<bool> Audio(string ffmpeg, MachineRecordingConfiguration config, int bufferMilliseconds, CancellationToken token)
    {
        var args = new List<string>
        {
            "-nostdin",
            "-hide_banner",
            "-loglevel",
            "error"
        };
        if (config.AudioSourceType == "Local")
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException();
            args.AddRange(["-f", "dshow", "-audio_buffer_size", bufferMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", "audio=" + config.AudioDevice]);
        }
        else
            args.AddRange(["-rtsp_transport", "tcp", "-timeout", "5000000", "-analyzeduration", "1000000", "-i", CaptureArguments.Endpoint(config.AudioRtspUrl, config.AudioRtspUsername, config.AudioRtspPassword)]);
        args.AddRange(["-map", "0:a:0", "-t", "0.2", "-f", "null", "-", "-progress", "pipe:1"]);
        return Probe(ffmpeg, args.ToArray(), @"(?m)^out_time_(?:us|ms)=[1-9]\d*\s*$", token);
    }

    /// <summary>Retries a bounded source probe until valid media appears or its independent deadline expires.</summary>
    private static async Task<bool> Probe(string ffmpeg, string[] args, string validSamples, CancellationToken token)
    {
        // A source's failure must not cancel probes for other sources, and an alive process is not sufficient evidence of media.
        // Each source owns its deadline and process. Failure never cancels other sources.
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed.TotalSeconds < AvailabilityTimeoutSeconds)
        {
            if (token.IsCancellationRequested)
                return false;
            var remaining = TimeSpan.FromSeconds(AvailabilityTimeoutSeconds) - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
                break;
            var(_, _, output) = await Run(ffmpeg, args, remaining.TotalSeconds, token);
            // Valid decoded media is evidence even when closing the process times out.
            if (Regex.IsMatch(output, validSamples))
                return true;
            remaining = TimeSpan.FromSeconds(AvailabilityTimeoutSeconds) - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
                break;
            await Pause(remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1), token);
        }

        return false;
    }

    public sealed record Availability(string Kind, string Name, bool Available, string Information);
    private static readonly SemaphoreSlim CheckGate = new(1, 1);

    /// <summary>Checks selected cameras and external audio, returning named per-source availability results.</summary>
    public static async Task<Availability[]?> Check(string ffmpeg, MachineRecordingConfiguration config, int bufferMilliseconds, CancellationToken token, bool wait = false)
    {
        // Reuse the short-lived availability cache only when permitted; a requested fresh check must wait for actual probe results.
        if (token.IsCancellationRequested)
            return null;
        if (wait)
        {
            while (!await CheckGate.WaitAsync(100))
                if (token.IsCancellationRequested)
                    return null;
        }
        else if (!await CheckGate.WaitAsync(0))
            return null;
        try
        {
            var sources = new List<(string Kind, string Name, Func<CancellationToken, Task<bool>> Probe)>();
            if (config.Mode != "AUDIO")
                foreach (var camera in config.Cameras.Where(c => c.Enabled))
                    sources.Add(("camera", camera.Name, ct => Camera(ffmpeg, camera, ct)));
            if (config.Mode != "VIDEO" && (config.AudioSourceType == "Local" ? !string.IsNullOrWhiteSpace(config.AudioDevice) : !string.IsNullOrWhiteSpace(config.AudioRtspUrl)))
            {
                var name = config.AudioSourceType == "Local" ? config.AudioDeviceName : config.AudioRtspProfiles.FirstOrDefault(p => p.AudioRtspUrl == config.AudioRtspUrl && p.AudioRtspUsername == config.AudioRtspUsername)?.Name;
                sources.Add(("audio", string.IsNullOrWhiteSpace(name) ? "Áudio externo" : name, ct => Audio(ffmpeg, config, bufferMilliseconds, ct)));
            }

            var results = new Availability[sources.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, sources.Count), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (index, ct) =>
            {
                if (token.IsCancellationRequested)
                    return;
                var source = sources[index];
                try
                {
                    var available = await source.Probe(token);
                    results[index] = new(source.Kind, source.Name, available, available ? "Disponível." : "Sem resposta ou sem amostras válidas. Verifique a ligação e as credenciais.");
                }
                catch (PlatformNotSupportedException)
                {
                    results[index] = new(source.Kind, source.Name, false, "O áudio local requer Windows.");
                }
                catch (Exception error)when (error is IOException or System.ComponentModel.Win32Exception)
                {
                    results[index] = new(source.Kind, source.Name, false, "O componente de gravação do serviço não está disponível.");
                }
            });
            return token.IsCancellationRequested ? null : results;
        }
        finally
        {
            CheckGate.Release();
        }
    }

    /// <summary>Waits between probe attempts while respecting cancellation without turning a canceled delay into a capture failure.</summary>
    private static async Task Pause(TimeSpan duration, CancellationToken token)
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => cancelled.TrySetResult());
        await Task.WhenAny(Task.Delay(duration), cancelled.Task);
    }

    /// <summary>Terminates a temporary probe process and its children when its deadline or cancellation is reached.</summary>
    private static void StopProbe(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(true);
        }
        catch (Exception error)when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    /// <summary>Runs a bounded FFmpeg probe with separate standard-output and error capture and reliable process cleanup.</summary>
    private static async Task<(int Code, string Error, string Output)> Run(string executable, string[] args, double seconds, CancellationToken token)
    {
        // Drain both streams concurrently so a full pipe cannot deadlock the child process or hide decoded-media evidence.
        if (token.IsCancellationRequested)
            return (-2, "", "");
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("Cannot launch FFmpeg.");
        // Cancellation is an ordinary result: close the process and drain its pipes.
        // No cancelled tasks or explicit OperationCanceledException reach the debugger.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = new Timer(_ => StopProbe(process), null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan);
        using var cancellation = token.Register(() => StopProbe(process));
        await process.WaitForExitAsync();
        return (process.ExitCode, await error, await output);
    }
}
