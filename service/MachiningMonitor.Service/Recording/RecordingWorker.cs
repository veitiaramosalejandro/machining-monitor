using System.Diagnostics;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Persistence;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Service.Recording;
// Consumes the durable inbox independently of SQL delivery. Driver events control the actual capture here.

/// <summary>
/// Consumes the durable Driver inbox to project machining contexts and manage capture startup,
/// continuation, finalization and restart recovery.
/// </summary>
public sealed class RecordingWorker(LocalInbox inbox, RecordingJournal journal, RecordingConfigurationStore configurations, IOptions<RecordingOptions> options, ILogger<RecordingWorker> logger, WebAdministration administration) : BackgroundService
{

    /// <summary>
    /// Owns one active FFmpeg process, readiness monitor, original settings and continuation timeline
    /// for a machine execution.
    /// </summary>
    private sealed class Capture(Process process, CaptureLog164 monitor, ExecutionRecording execution, MachineRecordingConfiguration config)
    {
        public Process Process { get; set; } = process;
        public CaptureLog164 Monitor { get; set; } = monitor;
        public ExecutionRecording Execution { get; } = execution;
        public MachineRecordingConfiguration Config { get; } = config;
        public MachineRecordingConfiguration OriginalConfig { get; } = RecordingContinuation.Clone(config);
        public Dictionary<string, RecordingSources.Availability> FailedSources { get; } = new();
        public int Part { get; set; }
        public double PartOffset { get; set; }
        public List<object> Parts { get; } = [];
        public Stopwatch Elapsed { get; } = Stopwatch.StartNew();
    }

    private readonly Dictionary<Guid, Capture> active = new();

    /// <summary>Recovers recording state, checks active captures periodically and finalizes them during service shutdown.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Serialize lifecycle work so source checks, Driver events and shutdown cannot finalize the same capture concurrently.
        // Resolve incomplete launches first. Never replay an old start into a fresh recording.
        foreach (var execution in journal.All().Where(x => x.State is "starting" or "recording" or "stopping"))
        {
            if (execution.ProcessId is { } pid && execution.ProcessStartedAtUtc is { } started)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (Math.Abs((new DateTimeOffset(process.StartTime.ToUniversalTime()) - started).TotalMilliseconds) < 1 && string.Equals(process.MainModule?.FileName, execution.ProcessExecutable, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    {
                        process.Kill(true);
                        await process.WaitForExitAsync(stoppingToken);
                    }
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    logger.LogWarning("Cannot inspect interrupted capture for {Machine}.", execution.MachineId);
                }
            }

            execution.State = "interrupted";
            execution.Detail = "O serviço reiniciou durante a gravação. Os blocos existentes foram preservados; não foi criada uma continuação silenciosa.";
            if (execution.Folder is not null && Directory.Exists(execution.Folder))
            {
                RecordingContinuation.RecoverLists(execution.Folder);
                execution.DurationSeconds = RecordingArtifacts.Duration(execution.Folder);
                execution.CaptureEndedAtUtc = (execution.CaptureStartedAtUtc ?? execution.DriverStartedAtUtc).AddSeconds(execution.DurationSeconds);
                // A public snapshot intentionally contains no credentials and remains usable after config changes.
                var path = Path.Combine(execution.Folder, "recording_configuration.json");
                if (File.Exists(path))
                    RecordingArtifacts.Write(execution, JsonSerializer.Deserialize<MachineRecordingConfiguration>(File.ReadAllText(path), RecordingConfigurationStore.Json)!, journal);
            }

            else if (execution.Folder is not null)
            {
                // The journal can outlive deleted/moved recordings or an unavailable
                // recording drive. Do not inspect or recreate that path, and retain
                // the last known duration/timestamps instead of replacing them with zero.
                execution.Detail = "O serviço reiniciou durante a gravação. A pasta da gravação já não existe ou não está disponível; não foi tentada a recuperação dos ficheiros.";
                logger.LogWarning("Skipping recovery for {Machine}/{Execution}: recording folder is unavailable.", execution.MachineId, execution.ExecutionId);
            }

            journal.Save(execution);
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    foreach (var entry in inbox.ReadAfter(journal.Cursor, 100))
                    {
                        await ProcessMessageAsync(entry.Message);
                        journal.Cursor = entry.Ordinal;
                    }

                    await CheckCapturesAsync();
                }
                catch (Exception error)when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    // Leave the cursor untouched so accepted messages remain recoverable.
                    logger.LogError("Recording storage unavailable ({ErrorType}); processing will retry.", error.GetType().Name);
                }

                await Task.Delay(250, stoppingToken);
            }
        }
        catch (OperationCanceledException)when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            foreach (var capture in active.Values.ToArray())
                await FinishAsync(capture, "interrupted", "O serviço foi parado durante a execução.");
        }
    }

    // Contexts update metadata; ExecutionStarted starts capture; ExecutionCompleted/ExecutionAborted finalize the matching execution.

    /// <summary>Processes a validated durable CNC message and applies its context or execution lifecycle to recording state.</summary>
    public async Task ProcessMessageAsync(MessageEnvelope message)
    {
        // Message acceptance and media startup are separate stages; persist the execution outcome for Driver status polling.
        if (message.Kind == "context")
        {
            var context = JsonSerializer.Deserialize<MachiningContext>(message.Payload, MessageEnvelope.Json)!;
            journal.SaveContext(context);
            var execution = context.ExecutionId ?? (active.TryGetValue(context.MachineId, out var current) && context.DriverSessionId == current.Execution.DriverSessionId ? current.Execution.ExecutionId : null);
            if (execution is not null)
            {
                journal.SaveMessage(message, execution);
                RefreshArtifacts(context.MachineId, execution);
            }

            return;
        }

        var item = JsonSerializer.Deserialize<MachiningEvent>(message.Payload, MessageEnvelope.Json)!;
        if (item.Occurrence == EventOccurrence.ExecutionStarted)
            journal.SaveContext(ContextProjection.Initial(item));
        else if ((item.Occurrence == EventOccurrence.QualityClassificationChanged ? journal.LatestContext(item.MachineId, item.OccurredAtUtc, item.ExecutionId) : journal.Context(item.MachineId, item.DriverSessionId, item.OccurredAtUtc)) is { } previous &&
            ContextProjection.Advance(previous, item) is { } updated)
            journal.SaveContext(updated);
        var executionId = item.ExecutionId ?? (active.TryGetValue(item.MachineId, out var currentCapture) && item.DriverSessionId == currentCapture.Execution.DriverSessionId ? currentCapture.Execution.ExecutionId : null);
        if (executionId is not null)
            journal.SaveMessage(message, executionId);
        if (item.Occurrence == EventOccurrence.ExecutionStarted)
            await StartAsync(item);
        else if (item.Occurrence is EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
        {
            var existing = journal.Find(item.MachineId, item.ExecutionId!);
            if (existing is null)
            {
                journal.Save(new() { MachineId = item.MachineId, MachineName = configurations.Read(item.MachineId).MachineName, ExecutionId = item.ExecutionId!, DriverSessionId = item.DriverSessionId, DriverStartedAtUtc = item.OccurredAtUtc, DriverEndedAtUtc = item.OccurredAtUtc, State = "ended_without_start", Detail = "Fim recebido antes do início; não será gravada uma execução já terminada." });
            }
            else if (item.OccurredAtUtc >= existing.DriverStartedAtUtc)
            {
                if (active.TryGetValue(item.MachineId, out var capture) && capture.Execution.ExecutionId == item.ExecutionId)
                {
                    capture.Execution.DriverEndedAtUtc = item.OccurredAtUtc;
                    await FinishAsync(capture, item.Occurrence == EventOccurrence.ExecutionAborted ? "aborted" : "completed", null);
                }
                else
                {
                    existing.DriverEndedAtUtc = item.OccurredAtUtc;
                    journal.Save(existing);
                }
            }
        }

        // High-rate measurements stay durable in SQLite; export the timeline when capture finishes.
        if (executionId is not null && !active.ContainsKey(item.MachineId))
            RefreshArtifacts(item.MachineId, executionId);
    }

    /// <summary>Refreshes metadata in an existing execution folder from its saved configuration and journal messages.</summary>
    private void RefreshArtifacts(Guid machine, string execution)
    {
        if (active.TryGetValue(machine, out var capture) && capture.Execution.ExecutionId == execution)
        {
            RecordingArtifacts.Write(capture.Execution, capture.OriginalConfig, journal);
            return;
        }

        var existing = journal.Find(machine, execution);
        if (existing?.Folder is not null)
        {
            var path = Path.Combine(existing.Folder, "recording_configuration.json");
            if (File.Exists(path))
            {
                var config = JsonSerializer.Deserialize<MachineRecordingConfiguration>(File.ReadAllText(path), RecordingConfigurationStore.Json)!;
                RecordingArtifacts.Diagnostics(existing.Folder, config);
                RecordingArtifacts.Write(existing, config, journal);
            }
        }
    }

    // Checks identity, configuration, event age and machine conflicts before starting FFmpeg. HTTP acceptance alone is not confirmation.

    /// <summary>Starts capture only after identity, event age, recording settings and source policy checks pass.</summary>
    private async Task StartAsync(MachiningEvent item)
    {
        // Persist the launch intent before starting FFmpeg; use the configured name for the folder and the GUID for journal identity.
        if (journal.Find(item.MachineId, item.ExecutionId!)is { } known)
        {
            if (known.State == "starting" && !active.ContainsKey(item.MachineId))
            {
                known.State = "failed";
                known.Detail = "O arranque ficou incompleto após uma falha de armazenamento; o evento não será repetido como nova gravação.";
                journal.Save(known);
            }

            return;
        }

        var execution = new ExecutionRecording
        {
            MachineId = item.MachineId,
            MachineName = configurations.Read(item.MachineId).MachineName,
            ExecutionId = item.ExecutionId!,
            DriverSessionId = item.DriverSessionId,
            StartEventId = item.EventId,
            DriverStartedAtUtc = item.OccurredAtUtc
        };
        var age = DateTimeOffset.UtcNow - item.OccurredAtUtc;
        // Capture a private snapshot once: later edits in the browser apply to the next execution, not this one.
        var config = configurations.Read(item.MachineId, true);
        config.AudioBufferMilliseconds = options.Value.AudioBufferMilliseconds;
        execution.ConfigurationRevision = config.Revision;
        if (!config.Enabled)
        {
            execution.State = "disabled";
            execution.Detail = "Gravação automática desativada para esta máquina.";
        }
        else if (age.TotalSeconds > options.Value.MaximumStartAgeSeconds || age.TotalSeconds < -5)
        {
            execution.State = "missed";
            execution.Detail = "Início fora da janela permitida; não é possível recuperar multimédia anterior à receção.";
        }
        else if (active.ContainsKey(item.MachineId))
        {
            execution.State = "conflict";
            execution.Detail = "Já existe uma execução em gravação nesta máquina.";
        }

        // Serialize this durable reservation against removal of the machine from administrator permissions.
        if (!administration.ReserveStart(item.MachineId, () => journal.Save(execution), () => !config.Enabled || configurations.Read(item.MachineId).Enabled))
        {
            execution.State = "disabled";
            execution.Detail = "Máquina removida ou gravação desativada antes do arranque.";
            journal.Save(execution);
            return;
        }

        if (execution.State != "starting")
            return;
        Process? process = null;
        CaptureLog164? monitor = null;
        var initialFailures = new Dictionary<string, RecordingSources.Availability>();
        try
        {
            config.Validate();
            if ((!config.StopOnlyWhenAllDevicesUnavailable || !HasSelectedSource(config)) && RecordingFailureDiagnosis.Missing(config)is { } missing)
            {
                execution.State = "failed";
                execution.Detail = "A gravação falhou ao iniciar. " + missing;
                journal.Save(execution);
                return;
            }

            // The broad survivor policy takes precedence over the narrower camera-to-audio fallback.
            if (config.StopOnlyWhenAllDevicesUnavailable)
            {
                var missingSelection = RecordingFailureDiagnosis.Missing(config);
                var sources = (await RecordingSources.Check(options.Value.FFmpegPath, config, config.AudioBufferMilliseconds, CancellationToken.None, wait: true))!;
                RecordingContinuation.RememberFailures(config, sources, initialFailures);
                if (!RecordingContinuation.Reduce(config, sources))
                {
                    execution.State = "failed";
                    execution.Detail = "A gravação falhou ao iniciar. " + string.Join(" ", sources.Select(source => "Dispositivo indisponível: «" + source.Name + "». " + source.Information));
                    journal.Save(execution);
                    return;
                }

                if (sources.Any(source => !source.Available))
                    execution.Detail = RecordingContinuation.Warning(sources) + (config.Mode == "AUDIO" ? " Modo apenas áudio." : "");
                if (missingSelection is not null)
                    execution.Detail = missingSelection + " A gravação continua com os dispositivos disponíveis e pode não conter todos os dados necessários. " + execution.Detail;
            }
            else if (config.Mode == "VIDEO_AUDIO" && config.AllowAudioOnlyFallback)
            {
                var selected = config.Cameras.Where(x => x.Enabled).ToArray();
                var checks = await Task.WhenAll(selected.Select(x => RecordingSources.Camera(options.Value.FFmpegPath, x, CancellationToken.None)));
                RecordingContinuation.RememberFailures(config, selected.Select((camera, i) => new RecordingSources.Availability("camera", camera.Name, checks[i], "")).ToArray(), initialFailures);
                if (checks.All(ready => !ready))
                {
                    config.Mode = "AUDIO";
                    execution.Detail = "Todas as câmaras estão indisponíveis; aplicado o modo apenas áudio autorizado na configuração. " + string.Join("; ", selected.Select(c => "Câmara «" + c.Name + "»"));
                }
                else if (checks.Any(ready => !ready))
                {
                    for (var i = 0; i < selected.Length; i++)
                        if (!checks[i])
                            selected[i].Enabled = false;
                    execution.Detail = "Uma ou mais câmaras indisponíveis; a gravação usa as câmaras disponíveis e o áudio externo. " + string.Join("; ", selected.Where((c, i) => !checks[i]).Select(c => "Câmara «" + c.Name + "»"));
                }
            }

            // Reserve filenames only after the surviving source layout is known; the original identity remains the GUID.
            RecordingContinuation.PrepareInitialCameraOrder(config);
            var root = Path.GetFullPath(config.RecordingsDirectory, PersistentSettings.Root);
            execution.Folder = RecordingPaths.Create(root, item.MachineId, config.MachineName, DateTimeOffset.Now);
            journal.Save(execution); // Persist the launch intent before any process side effect.
            var publicSnapshot = RecordingConfigurationStore.Redacted(config);
            RecordingArtifacts.Json(execution.Folder, "recording_configuration.json", publicSnapshot);
            RecordingArtifacts.Write(execution, config, journal);
            var info = new ProcessStartInfo(options.Value.FFmpegPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            foreach (var arg in CaptureArguments.Build(config, execution.Folder))
                info.ArgumentList.Add(arg);
            process = new Process
            {
                StartInfo = info
            };
            if (!process.Start())
                throw new InvalidOperationException("FFmpeg did not start.");
            execution.ProcessId = process.Id;
            execution.ProcessStartedAtUtc = process.StartTime.ToUniversalTime();
            execution.ProcessExecutable = process.MainModule?.FileName;
            journal.Save(execution);
            monitor = new CaptureLog164(process.StandardError, Path.Combine(execution.Folder, "ffmpeg.log"), config.Mode == "AUDIO" ? 0 : config.Cameras.Count(x => x.Enabled), 10, 30, config.Mode != "VIDEO");
            var capture = new Capture(process, monitor, execution, config);
            foreach (var failure in initialFailures)
                capture.FailedSources[failure.Key] = failure.Value;
            AddPart(capture);
            active.Add(item.MachineId, capture);
        }
        catch (Exception error)when (error is not OutOfMemoryException)
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                        await process.WaitForExitAsync();
                    }
                }
                catch (InvalidOperationException)
                {
                }
                finally
                {
                    process.Dispose();
                }
            }

            monitor?.Dispose();
            execution.State = "failed";
            execution.Detail = await RecordingFailureDiagnosis.Explain(options.Value.FFmpegPath, config, "A gravação falhou ao iniciar.");
            journal.Save(execution);
            if (execution.Folder is not null)
                RecordingArtifacts.Write(execution, config, journal);
            logger.LogWarning("Recording start failed for {Machine} ({ErrorType}).", item.MachineId, error.GetType().Name);
        }
    }

    /// <summary>Detects exited or stalled capture processes and applies source continuation or terminal failure handling.</summary>
    private async Task CheckCapturesAsync()
    {
        foreach (var capture in active.Values.ToArray())
        {
            var execution = capture.Execution;
            if (capture.Process.HasExited)
            {
                await HandleSourceFailureAsync(capture, "A gravação foi interrompida.");
                continue;
            }

            if (capture.Monitor.Failure is not null)
            {
                await FinishAsync(capture, "failed", "Falha na escrita do diagnóstico da gravação.");
                continue;
            }

            if (execution.State == "starting" && capture.Monitor.Ready && capture.Monitor.MinimumOutputSeconds > 0)
            {
                execution.State = "recording";
                execution.CaptureStartedAtUtc ??= capture.Monitor.StartTime.ToUniversalTime();
                journal.Save(execution);
                RecordingArtifacts.Write(execution, capture.OriginalConfig, journal);
            }

            if (execution.State == "starting" && capture.Elapsed.Elapsed.TotalSeconds > options.Value.StartupTimeoutSeconds)
            {
                await HandleSourceFailureAsync(capture, "A gravação foi interrompida. O prazo de arranque terminou sem dados de todas as fontes.");
                continue;
            }

            if (execution.State == "recording" && capture.Monitor.UnavailableInputs.Length > 0)
                await HandleSourceFailureAsync(capture, "A gravação foi interrompida. Um ou mais dispositivos deixaram de enviar dados.");
        }
    }

    /// <summary>Determines whether the working mode still has at least one selected camera or external audio source.</summary>
    private static bool HasSelectedSource(MachineRecordingConfiguration config) => (config.Mode != "AUDIO" && config.Cameras.Any(c => c.Enabled)) || (config.Mode != "VIDEO" && !string.IsNullOrWhiteSpace(config.AudioRtspUrl));

    /// <summary>Persists the continuation part number and timeline offset before new media segments are emitted.</summary>
    private static void AddPart(Capture capture)
    {
        capture.Parts.Add(new { Part = capture.Part, StartedAtUtc = DateTimeOffset.UtcNow, TimelineOffsetSeconds = capture.PartOffset, capture.Config.Mode, Cameras = capture.Config.Cameras.Where(c => c.Enabled).Select(c => c.Name).ToArray(), ExternalAudio = capture.Config.Mode != "VIDEO", capture.Execution.Detail });
        RecordingArtifacts.Json(capture.Execution.Folder!, "recording_parts.json", capture.Parts);
    }

    /// <summary>Stops one FFmpeg capture and drains its diagnostic reader before changing sources or finalizing metadata.</summary>
    private async Task HaltAsync(Capture capture)
    {
        if (!capture.Process.HasExited)
        {
            try
            {
                await capture.Process.StandardInput.WriteLineAsync("q");
                await capture.Process.StandardInput.FlushAsync();
            }
            catch (IOException)
            {
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.StopTimeoutSeconds));
            try
            {
                await capture.Process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                capture.Process.Kill(true);
                await capture.Process.WaitForExitAsync();
            }
        }

        capture.Monitor.Complete(3000);
        capture.Execution.CaptureStartedAtUtc ??= capture.Monitor.Ready ? capture.Monitor.StartTime.ToUniversalTime() : null;
        RecordingContinuation.MergeLists(capture.Execution.Folder!, capture.Part, capture.PartOffset);
    }

    /// <summary>Applies the configured continuation policy after a capture source fails and restarts only with permitted survivors.</summary>
    private async Task HandleSourceFailureAsync(Capture capture, string reason)
    {
        // Keep the same execution folder and timeline; do not reinterpret an encoder or storage error as permission to loop indefinitely.
        if (!capture.Config.StopOnlyWhenAllDevicesUnavailable && !(capture.Config.Mode == "VIDEO_AUDIO" && capture.Config.AllowAudioOnlyFallback))
        {
            await FinishAsync(capture, capture.Execution.CaptureStartedAtUtc is null ? "failed" : "interrupted", reason);
            return;
        }

        await HaltAsync(capture); // Release local audio before checking it.
        var sources = (await RecordingSources.Check(options.Value.FFmpegPath, capture.Config, capture.Config.AudioBufferMilliseconds, CancellationToken.None, wait: true))!;
        RecordingContinuation.RememberFailures(capture.Config, sources, capture.FailedSources);
        // Only continue when a particular source failed and at least one source survives.
        // Storage/encoder failures with healthy sources must not create a restart loop.
        if (!RecordingContinuation.CanContinueAfterFailure(capture.Config, sources))
        {
            await FinishAsync(capture, capture.Execution.CaptureStartedAtUtc is null ? "failed" : "interrupted", reason, sources);
            return;
        }

        var next = RecordingContinuation.Clone(capture.Config);
        if (!RecordingContinuation.Reduce(next, sources))
        {
            await FinishAsync(capture, "interrupted", reason);
            return;
        }

        capture.Config.Mode = next.Mode;
        for (var i = 0; i < next.Cameras.Count; i++)
            capture.Config.Cameras[i].Enabled = next.Cameras[i].Enabled;
        capture.Part++;
        capture.PartOffset = Math.Max(0, (DateTimeOffset.UtcNow - (capture.Execution.CaptureStartedAtUtc ?? capture.Execution.DriverStartedAtUtc)).TotalSeconds);
        capture.Execution.Detail = RecordingContinuation.Warning(sources);
        capture.Monitor.Dispose();
        capture.Process.Dispose();
        try
        {
            var info = new ProcessStartInfo(options.Value.FFmpegPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            foreach (var arg in CaptureArguments.Build(capture.Config, capture.Execution.Folder!, capture.Part))
                info.ArgumentList.Add(arg);
            capture.Process = Process.Start(info) ?? throw new IOException("Capture restart failed.");
            capture.Monitor = new CaptureLog164(capture.Process.StandardError, Path.Combine(capture.Execution.Folder!, "ffmpeg.log"), capture.Config.Mode == "AUDIO" ? 0 : capture.Config.Cameras.Count(c => c.Enabled), 10, 30, capture.Config.Mode != "VIDEO", append: true);
            capture.Elapsed.Restart();
            capture.Execution.ProcessId = capture.Process.Id;
            capture.Execution.ProcessStartedAtUtc = capture.Process.StartTime.ToUniversalTime();
            capture.Execution.ProcessExecutable = capture.Process.MainModule?.FileName;
            capture.Execution.State = "starting";
            journal.Save(capture.Execution);
            AddPart(capture);
            RecordingArtifacts.Write(capture.Execution, capture.OriginalConfig, journal);
        }
        catch (Exception error)when (error is not OutOfMemoryException)
        {
            try
            {
                if (!capture.Process.HasExited)
                {
                    capture.Process.Kill(true);
                    await capture.Process.WaitForExitAsync();
                }
            }
            catch (InvalidOperationException)
            {
            }

            capture.Execution.State = "interrupted";
            capture.Execution.Detail = "A gravação foi interrompida. Não foi possível continuar com os dispositivos disponíveis. Consulte o log." + RecordingContinuation.FailureSummary(capture.FailedSources.Values);
            capture.Execution.DurationSeconds = RecordingArtifacts.Duration(capture.Execution.Folder!);
            capture.Execution.CaptureEndedAtUtc = DateTimeOffset.UtcNow;
            journal.Save(capture.Execution);
            RecordingArtifacts.Write(capture.Execution, capture.OriginalConfig, journal);
            active.Remove(capture.Execution.MachineId);
            capture.Monitor.Dispose();
            capture.Process.Dispose();
        }
    }

    // Finalizes media and artifacts and publishes the terminal state. The end POST is acknowledged before this asynchronous processing.

    /// <summary>Finalizes a capture once, preserving partial media, timing, source diagnostics and the terminal journal state.</summary>
    private async Task FinishAsync(Capture capture, string state, string? detail, RecordingSources.Availability[]? knownSources = null)
    {
        // Stop FFmpeg before inspecting durations and writing final artifacts; completion does not erase earlier partial-source warnings.
        var execution = capture.Execution;
        execution.State = "stopping";
        journal.Save(execution);
        var forced = false;
        try
        {
            if (!capture.Process.HasExited)
            {
                try
                {
                    await capture.Process.StandardInput.WriteLineAsync("q");
                    await capture.Process.StandardInput.FlushAsync();
                }
                catch (IOException)
                {
                }

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.StopTimeoutSeconds));
                try
                {
                    await capture.Process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    forced = true;
                    capture.Process.Kill(true);
                    await capture.Process.WaitForExitAsync();
                }
            }

            capture.Monitor.Complete(3000);
            execution.CaptureStartedAtUtc ??= capture.Monitor.Ready ? capture.Monitor.StartTime.ToUniversalTime() : null;
            RecordingContinuation.MergeLists(execution.Folder!, capture.Part, capture.PartOffset);
            if (state is "completed" or "aborted" && execution.DriverEndedAtUtc is { } cutoff)
            {
                var mediaStart = execution.CaptureStartedAtUtc ?? execution.DriverStartedAtUtc;
                await RecordingTailTrim.ApplyAsync(options.Value.FFmpegPath, execution.Folder!,
                    (cutoff - mediaStart).TotalSeconds, logger);
            }
            execution.DurationSeconds = RecordingArtifacts.Duration(execution.Folder!);
            // FFmpeg can flush buffered RTSP packets after the Driver's end event. Keep the
            // published playback timeline within the execution's actual end boundary.
            if (state is "completed" or "aborted" && execution.DriverEndedAtUtc is { } ended)
            {
                var mediaStart = execution.CaptureStartedAtUtc ?? execution.DriverStartedAtUtc;
                execution.DurationSeconds = Math.Min(execution.DurationSeconds,
                    Math.Max(0, (ended - mediaStart).TotalSeconds));
            }
            execution.CaptureEndedAtUtc = (execution.CaptureStartedAtUtc ?? execution.DriverStartedAtUtc).AddSeconds(execution.DurationSeconds);
            execution.State = state == "interrupted" ? "interrupted" : forced || capture.Process.ExitCode != 0 || execution.DurationSeconds <= 0 ? execution.CaptureStartedAtUtc is not null ? "interrupted" : "failed" : state;
            execution.Detail = forced ? "A gravação falhou ao terminar. Os blocos existentes foram preservados; o último bloco pode estar incompleto." : execution.State is "failed" or "interrupted" ? detail ?? "A gravação falhou ou não produziu dados válidos." : detail ?? execution.Detail;
            if (execution.State is "completed" or "aborted")
            {
                if (capture.FailedSources.Count > 0)
                    execution.Detail = (execution.State == "aborted" ? "Gravação abortada." : "Gravação concluída.") + RecordingContinuation.FailureSummary(capture.FailedSources.Values) + (capture.Config.Mode == "AUDIO" && !RecordingArtifacts.HasRecordedVideo(execution.Folder!) ? " Modo apenas áudio." : "");
                else
                {
                    var finalWarning = execution.Detail?.Replace("A gravação continua com os dispositivos disponíveis e pode não conter todos os dados necessários.", "A gravação pode não conter todos os dados necessários.", StringComparison.Ordinal);
                    execution.Detail = execution.State == "aborted" ? "Gravação abortada." : string.IsNullOrWhiteSpace(finalWarning) ? "Gravação concluída com sucesso." : "Gravação concluída.";
                    if (!string.IsNullOrWhiteSpace(finalWarning))
                        execution.Detail += " " + finalWarning;
                }
            }

            if (execution.State is "failed" or "interrupted")
            {
                if (execution.State == "interrupted" && !(execution.Detail ?? "").StartsWith("A gravação foi interrompida.", StringComparison.Ordinal))
                    execution.Detail = "A gravação foi interrompida. " + execution.Detail;
                execution.Detail = await RecordingFailureDiagnosis.Explain(options.Value.FFmpegPath, capture.Config, execution.Detail!, sources => RecordingContinuation.RememberFailures(capture.Config, sources, capture.FailedSources), knownSources);
                execution.Detail += RecordingContinuation.FailureSummary(capture.FailedSources.Values);
            }

            journal.Save(execution);
            RecordingArtifacts.Diagnostics(execution.Folder!, capture.OriginalConfig);
            RecordingArtifacts.Write(execution, capture.OriginalConfig, journal);
        }
        finally
        {
            active.Remove(execution.MachineId);
            capture.Monitor.Dispose();
            capture.Process.Dispose();
        }
    }
}
