using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Recording;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;

namespace MachiningMonitor.Checks;

/// <summary>
/// Checks recording configuration, safe paths, media timing and optional real capture using temporary
/// service/storage fixtures.
/// </summary>
internal static class RecordingChecks
{
    private static int count;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Counts a successful recording assertion or aborts the scenario with its specific failure description.</summary>
    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException("RECORDING CHECK FAILED: " + description);
        count++;
    }

    /// <summary>Asserts that a supplied invalid recording configuration is rejected rather than silently accepted.</summary>
    private static void Invalid(Action action, string description)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            Check(true, description);
            return;
        }

        Check(false, description);
    }

    /// <summary>Runs isolated recording configuration, paths, timing, media and optional real RTSP capture checks.</summary>
    public static async Task Run(string root, string serviceDll)
    {
        // All persistent state is placed beneath the test root; real user configuration and recordings must not be used as fixtures.
        var directory = Path.Combine(root, "recording-checks");
        Directory.CreateDirectory(directory);
        // Simulate a relocated publication; old machine-wide tool paths must not override its packaged executables.
        var deployment = Path.Combine(directory, "deployment");
        var toolsDirectory = Path.Combine(deployment, "Tools", "FFmpeg");
        Directory.CreateDirectory(toolsDirectory);
        File.WriteAllText(Path.Combine(toolsDirectory, "ffmpeg.exe"), "path fixture");
        File.WriteAllText(Path.Combine(toolsDirectory, "ffprobe.exe"), "path fixture");
        var packagedOptions = new RecordingOptions
        {
            FFmpegPath = @"C:\Tools\FFmpeg\bin\ffmpeg.exe"
        };
        RecordingTools.Configure(packagedOptions, deployment);
        Check(packagedOptions.FFmpegPath == Path.Combine(toolsDirectory, "ffmpeg.exe"), "packaged tools ignore the old external path");
        Directory.Move(deployment, deployment + "-moved");
        RecordingTools.Configure(packagedOptions, deployment + "-moved");
        Check(packagedOptions.FFmpegPath == Path.Combine(deployment + "-moved", "Tools", "FFmpeg", "ffmpeg.exe"), "tools follow a relocated publication");
        File.Delete(Path.Combine(deployment + "-moved", "Tools", "FFmpeg", "ffprobe.exe"));
        try
        {
            RecordingTools.Configure(packagedOptions, deployment + "-moved");
            Check(false, "missing packaged probe must fail startup");
        }
        catch (FileNotFoundException)
        {
            Check(true, "missing packaged probe is diagnosed before capture");
        }

        var externalOptions = new RecordingOptions
        {
            UseBundledFFmpeg = false,
            FFmpegPath = Path.Combine(directory, "external", "ffmpeg.exe")
        };
        RecordingTools.Configure(externalOptions, deployment);
        Check(externalOptions.FFmpegPath == Path.Combine(directory, "external", "ffmpeg.exe"), "external tools require explicit opt-out");
        var failedCamera = new RecordingSources.Availability("camera", "Camera", false, "offline");
        var goodCamera = new RecordingSources.Availability("camera", "Camera", true, "");
        var goodAudio = new RecordingSources.Availability("audio", "Audio", true, "");
        var failedAudio = new RecordingSources.Availability("audio", "Audio", false, "offline");
        var narrow = new MachineRecordingConfiguration
        {
            MachineName = "Test",
            Mode = "VIDEO_AUDIO",
            StopOnlyWhenAllDevicesUnavailable = false,
            AllowAudioOnlyFallback = true
        };
        Check(RecordingContinuation.CanContinueAfterFailure(narrow, [failedCamera, goodAudio]), "explicit fallback continues after camera failure with surviving audio");
        Check(!RecordingContinuation.CanContinueAfterFailure(narrow, [goodCamera, failedAudio]), "explicit audio fallback does not authorize video without audio");
        Check(!RecordingContinuation.CanContinueAfterFailure(narrow, [goodCamera, goodAudio]), "healthy sources do not cause restart loops");
        narrow.AllowAudioOnlyFallback = false;
        Check(!RecordingContinuation.CanContinueAfterFailure(narrow, [failedCamera, goodAudio]), "strict policy without fallback stops on camera loss");
        narrow.StopOnlyWhenAllDevicesUnavailable = true;
        Check(RecordingContinuation.CanContinueAfterFailure(narrow, [goodCamera, failedAudio]), "general survivor policy also permits video without audio");
        var pathRoot = Path.Combine(directory, "path-checks");
        var time = new DateTimeOffset(2026, 11, 3, 15, 41, 40, TimeSpan.Zero);
        var named = RecordingPaths.Create(pathRoot, Guid.Parse("2a26f5a4-58c8-2869-cd17-b8342c565a50"), "DMG MORI - DMU 50P", time);
        Check(named == Path.Combine(pathRoot, "DMG MORI - DMU 50P", "20261103_154140"), "recording folder preserves exact machine name and timestamp format");
        File.WriteAllText(Path.Combine(named, "preserved.txt"), "existing recording");
        try
        {
            RecordingPaths.Create(pathRoot, Guid.Parse("2a26f5a4-58c8-2869-cd17-b8342c565a50"), "DMG MORI - DMU 50P", time);
            Check(false, "duplicate second must not overwrite recording");
        }
        catch (IOException)
        {
            Check(File.ReadAllText(Path.Combine(named, "preserved.txt")) == "existing recording", "duplicate timestamp preserves existing recording");
        }

        Check(Path.GetFileName(RecordingPaths.Create(pathRoot, Guid.Parse("2a26f5a4-58c8-2869-cd17-b8342c565a50"), "DMG MORI - DMU 50P", time.AddSeconds(1))) == "20261103_154141", "following recording uses following second without suffix");
        Check(Path.GetFileName(Path.GetDirectoryName(RecordingPaths.Create(pathRoot, Guid.Parse("b56aa0da-7ff0-6a0a-441a-6ccfd2ffb922"), "Máquina (A) - 01", time))) == "Máquina (A) - 01", "accented names and valid punctuation are preserved");
        var invalidName = RecordingPaths.Create(pathRoot, Guid.Parse("aa114a96-c85c-ffa2-a429-56ed99c658c4"), "../CNC:One\\Two", time);
        Check(Path.GetDirectoryName(Path.GetDirectoryName(invalidName)) == pathRoot, "invalid machine characters cannot escape recordings root");
        var oldHome = Environment.GetEnvironmentVariable("MACHININGMONITOR_HOME");
        try
        {
            var home = Path.Combine(directory, "persistent-settings");
            Directory.CreateDirectory(home); // Test host uses an inherited temporary-directory ACL.
            var legacy = Path.Combine(directory, "legacy-data");
            Directory.CreateDirectory(Path.Combine(legacy, "keys"));
            File.WriteAllText(Path.Combine(legacy, "keys", "test-key.xml"), "migration-key-fixture");
            File.WriteAllText(Path.Combine(legacy, "inbox.db"), "migration-db-fixture");
            Environment.SetEnvironmentVariable("MACHININGMONITOR_HOME", home);
            var settings = new ConfigurationManager();
            settings.AddInMemoryCollection(new Dictionary<string, string?> { ["Ingestion:DataDirectory"] = legacy, ["Security:Clients:0:Name"] = "fixture-admin", ["Security:Clients:0:CanConfigureRecording"] = "true", ["Recording:FFmpegPath"] = "fixture-ffmpeg" });
            PersistentSettings.Configure(settings);
            Check(File.Exists(Path.Combine(home, "appsettings.Local.json")), "machine settings persisted outside solution");
            Check(File.ReadAllText(Path.Combine(home, "data", "keys", "test-key.xml")) == "migration-key-fixture", "protection keys migrated intact");
            Check(File.ReadAllText(Path.Combine(home, "data", "inbox.db")) == "migration-db-fixture", "durable database migrated intact");
            Check(settings["Ingestion:DataDirectory"] == Path.Combine(home, "data"), "persistent data directory selected");
            var updated = new ConfigurationManager();
            updated.AddInMemoryCollection(new Dictionary<string, string?> { ["Recording:FFmpegPath"] = "replacement-default", ["Security:Clients:1:Name"] = "obsolete-client" });
            PersistentSettings.Configure(updated);
            Check(updated["Recording:FFmpegPath"] == "fixture-ffmpeg", "solution replacement preserves settings");
            Check(updated["Security:Clients:1:Name"] is null, "old local settings cannot restore removed clients");
            var encryptedLegacy = Path.Combine(directory, "encrypted-legacy");
            var original = new RecordingConfigurationStore(Options.Create(new IngestionOptions { DataDirectory = encryptedLegacy }), DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(encryptedLegacy, "keys"))));
            original.Save(Guid.Parse("ccda5275-714e-599c-f3ba-87c02dd5f479"), new() { MachineName = "Test machine", Mode = "AUDIO", AudioRtspUrl = "rtsp://host/audio", AudioRtspUsername = "fixture", AudioRtspPassword = "migration-secret-fixture" });
            var encryptedHome = Path.Combine(directory, "encrypted-home");
            Directory.CreateDirectory(encryptedHome);
            Environment.SetEnvironmentVariable("MACHININGMONITOR_HOME", encryptedHome);
            var encryptedSettings = new ConfigurationManager();
            encryptedSettings.AddInMemoryCollection(new Dictionary<string, string?> { ["Ingestion:DataDirectory"] = encryptedLegacy });
            PersistentSettings.Configure(encryptedSettings);
            var migratedData = Path.Combine(encryptedHome, "data");
            var migratedStore = new RecordingConfigurationStore(Options.Create(new IngestionOptions { DataDirectory = migratedData }), DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(migratedData, "keys"))));
            Check(migratedStore.Read(Guid.Parse("ccda5275-714e-599c-f3ba-87c02dd5f479"), true).AudioRtspPassword == "migration-secret-fixture", "encrypted source password remains readable after migration");
        }
        finally
        {
            Environment.SetEnvironmentVariable("MACHININGMONITOR_HOME", oldHome);
        }

        var options = Options.Create(new IngestionOptions { DataDirectory = directory });
        var store = new RecordingConfigurationStore(options, DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(directory, "keys"))));
        var c = new MachineRecordingConfiguration
        {
            MachineName = "Test machine",
            Mode = "AUDIO",
            Enabled = true,
            AudioRtspUrl = "rtsp://127.0.0.1:8554/audio",
            AudioRtspUsername = "tester",
            AudioRtspPassword = "private-test-password",
            SegmentMinutes = .025
        };
        Check(store.Save(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), c).HasAudioRtspPassword, "secret presence returned without plaintext");
        var publicConfig = store.Read(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"));
        Check(publicConfig.AudioRtspPassword is null, "secret redacted");
        Check(store.Read(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), true).AudioRtspPassword == "private-test-password", "secret roundtrip");
        Check(!Directory.GetFiles(Path.Combine(directory, "recording-config")).Any(p => File.ReadAllText(p).Contains("private-test-password", StringComparison.Ordinal)), "secret encrypted at rest");
        var probeDraft = store.ForSourceCheck(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), publicConfig);
        Check(probeDraft.AudioRtspPassword == "private-test-password" && publicConfig.AudioRtspPassword is null, "source check resolves saved secret without changing draft");
        Check(store.Read(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416")).Revision == publicConfig.Revision, "source check does not save configuration");
        publicConfig.AudioRtspPassword = "";
        Check(store.ForSourceCheck(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), publicConfig).AudioRtspPassword == "", "source check respects cleared password");
        publicConfig.AudioRtspPassword = null;
        var noCamera = store.Save(Guid.Parse("f86ec235-dfb6-2868-fed1-db99c0670e91"), new() { MachineName = "Test machine", Enabled = true, Mode = "VIDEO" });
        Check(noCamera.Enabled && noCamera.Cameras.Count == 0, "configuration can be saved with no camera selected");
        Check(store.Save(Guid.Parse("6f8bab4f-0b89-e055-90c4-d4d69bf363ac"), new() { MachineName = "Test machine", Enabled = true, Mode = "AUDIO" }).AudioRtspUrl == "", "configuration can be saved without audio selected");
        Check(store.Save(Guid.Parse("c0d20804-a61f-f155-0d90-1f4ebc9fc9e7"), new() { MachineName = "Test machine", Enabled = true }).Cameras.Count == 0, "configuration can be saved with no sources selected");
        Check(RecordingFailureDiagnosis.Missing(new())!.Contains("câmaras") && RecordingFailureDiagnosis.Missing(new())!.Contains("áudio"), "missing required sources identified before capture");
        Check(RecordingFailureDiagnosis.Missing(new() { MachineName = "Test machine", Mode = "AUDIO", AudioRtspUrl = "rtsp://host/audio" })is null, "audio-only mode does not require cameras");
        var sanitizedLog = RecordingLog.Redact("Input rtsp://private-user:private-pass@host/stream\nAuthorization: Basic secret-token\nnormal diagnostic");
        Check(!sanitizedLog.Contains("private-pass") && !sanitizedLog.Contains("private-user") && !sanitizedLog.Contains("secret-token") && sanitizedLog.Contains("normal diagnostic"), "log viewer removes RTSP credentials and authorization headers");
        var absentTool = await RecordingFailureDiagnosis.Explain("nonexistent-ffmpeg-v35", new() { MachineName = "Test machine", Mode = "VIDEO", Cameras = [new() { Name = "Camera test", Url = "rtsp://host/camera" }] }, "Failure.");
        Check(absentTool.Contains("Camera test") && absentTool.Contains("componente de gravação") && !absentTool.Contains("FFmpeg"), "missing ffmpeg identified without attributing network outage");
        Check(new MachineRecordingConfiguration().StopOnlyWhenAllDevicesUnavailable, "continue with available devices is enabled by default");
        Check(JsonSerializer.Deserialize<MachineRecordingConfiguration>("{}")!.StopOnlyWhenAllDevicesUnavailable, "old configuration inherits enabled device policy");
        var disabledPolicy = store.Save(Guid.Parse("dc2fbecc-a9e1-f02d-d097-a764df9dd07f"), new() { MachineName = "Test machine", StopOnlyWhenAllDevicesUnavailable = false });
        Check(!store.Read(Guid.Parse("dc2fbecc-a9e1-f02d-d097-a764df9dd07f")).StopOnlyWhenAllDevicesUnavailable, "strict policy persists per machine");
        var reduced = new MachineRecordingConfiguration
        {
            MachineName = "Test machine",
            Cameras = [new()
            {
                Name = "Original primary",
                Url = "rtsp://host/one"
            }, new()
            {
                Name = "Original secondary",
                Url = "rtsp://host/two"
            }

            ],
            AudioRtspUrl = "rtsp://host/audio"
        };
        Check(RecordingContinuation.Reduce(reduced, [new("camera", "Original primary", false, ""), new("camera", "Original secondary", true, ""), new("audio", "Microphone", false, "")]) && reduced.Mode == "VIDEO", "audio and camera failure can leave secondary video only");
        var continuationArgs = CaptureArguments.Build(reduced, directory, 1);
        Check(continuationArgs.Any(arg => arg.EndsWith("camera_02_%06d.mp4")) && continuationArgs.Contains("-segment_start_number"), "continuation preserves device file identity and never overwrites existing blocks");
        var mergeFolder = Path.Combine(directory, "continuation-timing");
        Directory.CreateDirectory(mergeFolder);
        File.WriteAllText(Path.Combine(mergeFolder, "video_segments.csv"), "video_000000.mp4,0,1\n");
        File.WriteAllText(Path.Combine(mergeFolder, "video_segments_part01.csv"), "video_000001.mp4,0,2\n");
        RecordingArtifacts.Json(mergeFolder, "recording_parts.json", new[] { new { Part = 1, TimelineOffsetSeconds = 4.0 } });
        RecordingContinuation.RecoverLists(mergeFolder);
        RecordingContinuation.RecoverLists(mergeFolder);
        var merged = File.ReadAllLines(Path.Combine(mergeFolder, "video_segments.csv"));
        Check(merged.Length == 2 && merged[1].EndsWith("4.000000,6.000000"), "continuation recovery keeps gap timing and is idempotent");
        var emptySources = await RecordingSources.Check("missing-ffmpeg", new(), 50, CancellationToken.None);
        Check(emptySources is { Length: 0 }, "unselected sources are not probed");
        publicConfig.SegmentMinutes = 1;
        store.Save(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), publicConfig);
        Check(store.Read(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), true).AudioRtspPassword == "private-test-password", "blank edit preserves secret");
        try
        {
            store.Save(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), publicConfig);
            Check(false, "optimistic revision conflict");
        }
        catch (ConfigurationConflictException)
        {
            Check(true, "optimistic revision conflict");
        }

        var changed = store.Read(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"));
        changed.AudioRtspUrl = "rtsp://127.0.0.1:8554/other";
        store.Save(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), changed);
        Check(store.Read(Guid.Parse("00f57e71-ca1d-fe4f-27e1-8fbc2261b416"), true).AudioRtspPassword is null, "changing endpoint does not leak old secret");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", SegmentMinutes = double.NaN }.Validate(), "NaN rejected");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", SegmentMinutes = 0 }.Validate(), "zero block rejected");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", Cameras = [new() { Url = "file:///secret" }] }.Validate(), "non-RTSP rejected");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", AudioRtspUrl = "rtsp://user:password@host/audio" }.Validate(), "embedded credentials rejected");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", AudioDevice = null! }.Validate(), "null device rejected");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", Cameras = [new() { Url = "rtsp://host/a", AudioSyncMs = 5001 }] }.Validate(), "invalid offset rejected");
        var combined = new MachineRecordingConfiguration
        {
            MachineName = "Test machine",
            Enabled = true,
            AudioRtspUrl = "rtsp://host/audio",
            Cameras = [new()
            {
                Url = "rtsp://host/c1",
                AudioSyncMs = 300
            }, new()
            {
                Url = "rtsp://host/c2",
                AudioSyncMs = -600
            }

            ],
            AudioRtspGainDb = 20,
            SegmentMinutes = .025
        };
        var sync = CaptureArguments.Sync(combined);
        Check(sync.AudioDelayMs == 300 && sync.VideoDelayMs.SequenceEqual([0, 900]), "v319 signed offset policy");
        var args = CaptureArguments.Build(combined, directory);
        Check(args.Contains("pcm_s16le") && args.Contains("libx264") && args.Contains("-min_seg_duration"), "v319 capture codecs and segment protection");
        Check(args.Contains("camera_02_%06d.mp4") || args.Any(x => x.EndsWith("camera_02_%06d.mp4", StringComparison.Ordinal)), "multicamera block names");
        Check(args.Any(x => x.Contains("volume=10", StringComparison.Ordinal)), "source gain is applied to media");
        var localArgs = CaptureArguments.Build(new() { MachineName = "Test machine", Mode = "AUDIO", AudioSourceType = "Local", AudioDevice = "fixture", AudioVolumePercent = 50, LocalAudioGainDb = 20 }, directory);
        Check(localArgs.Any(x => x.Contains("volume=0.5", StringComparison.Ordinal)), "local audio applies percentage only and ignores legacy gain");
        combined.AudioVolumePercent = 50;
        Check(CaptureArguments.Build(combined, directory).Any(x => x.Contains("volume=5", StringComparison.Ordinal)), "RTSP combines source gain and recording percentage");
        Check(args.Contains("2:a:0") && args.Contains("1:a:0?"), "external audio input and optional camera audio");
        Check(!CaptureArguments.Build(new() { Enabled = true, Mode = "VIDEO", Cameras = [new() { Url = "rtsp://host/camera" }] }, directory).Contains("pcm_s16le"), "video-only does not open external audio");
        Check(CaptureArguments.Endpoint("rtsp://host/audio", "a@b", "p:/@ !").Contains("%40", StringComparison.Ordinal), "credentials safely encoded");
        store.Save(Guid.Parse("83ec71d3-4f4a-2d07-ae02-d05ca194bc3b"), new() { MachineName = "Test machine", Mode = "AUDIO", AudioRtspUrl = "rtsp://host/audio", AudioRtspUsername = "operator", AudioRtspPassword = "legacy-secret" });
        var migrated = store.Read(Guid.Parse("83ec71d3-4f4a-2d07-ae02-d05ca194bc3b"));
        migrated.AudioRtspProfiles = [new()
        {
            Name = "Sensor",
            AudioRtspUrl = migrated.AudioRtspUrl,
            AudioRtspUsername = migrated.AudioRtspUsername
        }

        ];
        store.Save(Guid.Parse("83ec71d3-4f4a-2d07-ae02-d05ca194bc3b"), migrated);
        Check(store.Read(Guid.Parse("83ec71d3-4f4a-2d07-ae02-d05ca194bc3b"), true).AudioRtspProfiles[0].AudioRtspPassword == "legacy-secret", "existing active secret is preserved when migrating to the profile picker");
        migrated = store.Read(Guid.Parse("83ec71d3-4f4a-2d07-ae02-d05ca194bc3b"));
        migrated.AudioRtspPassword = "";
        migrated.AudioRtspProfiles[0].AudioRtspPassword = "";
        store.Save(Guid.Parse("83ec71d3-4f4a-2d07-ae02-d05ca194bc3b"), migrated);
        Check(!store.Read(Guid.Parse("83ec71d3-4f4a-2d07-ae02-d05ca194bc3b")).HasAudioRtspPassword, "explicit empty active password is accepted and clears the old secret");
        Check(!store.Read(Guid.Parse("83ec71d3-4f4a-2d07-ae02-d05ca194bc3b")).AudioRtspProfiles[0].HasPassword, "explicit empty profile password is accepted");
        var imported319 = new MachineRecordingConfiguration
        {
            MachineName = "Test machine",
            Enabled = false,
            Mode = "VIDEO_AUDIO",
            RecordingsDirectory = @"C:\Recorded\v319",
            Cameras = [new()
            {
                Name = "Camera A",
                Url = "rtsp://host/camera-a"
            }, new()
            {
                Name = "Camera B",
                Url = "rtsp://host/camera-b"
            }

            ],
            AudioRtspUrl = "rtsp://host/audio-a",
            SegmentMinutes = 60,
            AudioRtspProfiles = [new()
            {
                Name = "Audio A",
                AudioRtspUrl = "rtsp://host/audio-a"
            }, new()
            {
                Name = "Audio B",
                AudioRtspUrl = "rtsp://host/audio-b"
            }

            ],
            Preferences = new System.Text.Json.Nodes.JsonObject
            {
                ["RequirePasswordForDeletion"] = true,
                ["ExtractedRecordingsPath"] = @"C:\PasswordTests"
            }
        };
        store.Save(Guid.Parse("ea866110-d94e-386d-56ee-fd98a9e8b308"), imported319);
        var restored319 = store.Read(Guid.Parse("ea866110-d94e-386d-56ee-fd98a9e8b308"));
        Check(restored319.Cameras.Count == 2 && restored319.AudioRtspProfiles.Count == 2, "v319 import with deletion policy saves all cameras and audio profiles");
        Check(restored319.Preferences["RequirePasswordForDeletion"]!.GetValue<bool>() && restored319.SegmentMinutes == 60, "v319 deletion policy and recording settings persist");
        Check(restored319.Preferences["ExtractedRecordingsPath"]!.GetValue<string>() == @"C:\PasswordTests", "preference string containing Password is not mistaken for a credential");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", Preferences = System.Text.Json.Nodes.JsonNode.Parse("{\"Password\":\"secret\"}")!.AsObject() }.Validate(), "password properties in preferences remain forbidden");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", Preferences = System.Text.Json.Nodes.JsonNode.Parse("{\"nested\":[{\"PasswordProtected\":\"encrypted-secret\"}]}")!.AsObject() }.Validate(), "nested protected passwords remain forbidden");
        Invalid(() => new MachineRecordingConfiguration { MachineName = "Test machine", Preferences = System.Text.Json.Nodes.JsonNode.Parse("{\"RequirePasswordForDeletion\":\"secret\"}")!.AsObject() }.Validate(), "deletion policy exception only permits booleans");
        var ffmpeg = Environment.GetEnvironmentVariable("MACHININGMONITOR_TEST_FFMPEG");
        var mediaServer = Environment.GetEnvironmentVariable("MACHININGMONITOR_TEST_MEDIAMTX");
        if (string.IsNullOrWhiteSpace(ffmpeg) || string.IsNullOrWhiteSpace(mediaServer))
        {
            Console.WriteLine($"PASS: {count} recording checks. Real RTSP capture: SKIPPED (set MACHININGMONITOR_TEST_FFMPEG and MACHININGMONITOR_TEST_MEDIAMTX).");
            return;
        }

        await RealCapture(directory, serviceDll, ffmpeg, mediaServer);
        Console.WriteLine($"PASS: {count} recording checks, including real RTSP/FFmpeg capture with SQL offline.");
        Console.WriteLine("Recording artifacts: " + directory);
    }

    /// <summary>Obtains an available loopback TCP port for a temporary test service.</summary>
    private static int Port()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>Starts an isolated test child process with redirected diagnostic output and optional environment customization.</summary>
    private static Process Child(string executable, IEnumerable<string> args, string log, Action<ProcessStartInfo>? configure = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        configure?.Invoke(info);
        var p = Process.Start(info)!;
        var gate = new object ();
        // Summary: Serializes redirected child-process diagnostic lines into the scenario's temporary log.
        void Line(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is not null)
                lock (gate)
                    File.AppendAllText(log, e.Data + Environment.NewLine);
        }

        p.OutputDataReceived += Line;
        p.ErrorDataReceived += Line;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    /// <summary>Terminates a test child process and waits for exit so later scenarios do not inherit its ports or streams.</summary>
    private static async Task Stop(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill(true);
                await p.WaitForExitAsync();
            }
        }
        finally
        {
            p.Dispose();
        }
    }

    /// <summary>Polls an asynchronous test condition within a bounded deadline and reports the expected behavior on timeout.</summary>
    private static async Task Until(Func<Task<bool>> condition, string description, int seconds = 65)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            if (await condition())
                return;
            await Task.Delay(200);
        }

        throw new TimeoutException(description);
    }

    /// <summary>Starts a temporary service with isolated credentials, storage, ports and capture tool settings.</summary>
    private static Process Service(string dll, string root, int port, string ffmpeg, string admin, string driver)
    {
        return Child("dotnet", [dll], Path.Combine(root, "service.log"), info =>
        {
            info.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            info.Environment["DOTNET_ENVIRONMENT"] = "Development";
            info.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
            info.Environment["Ingestion__DataDirectory"] = Path.Combine(root, "service-data");
            Directory.CreateDirectory(Path.Combine(root, "settings"));
            info.Environment["MACHININGMONITOR_HOME"] = Path.Combine(root, "settings");
            info.Environment["ConnectionStrings__MachiningMonitor"] = "Server=127.0.0.1,1;Database=offline;User Id=test;Password=unused;Encrypt=False;Connect Timeout=1";
            info.Environment["Recording__FFmpegPath"] = ffmpeg;
            info.Environment["Recording__StartupTimeoutSeconds"] = "12";
            foreach (var(i, key)in new[]
            {
                (0, admin),
                (1, driver)
            }

            )
            {
                var prefix = $"Security__Clients__{i}__";
                info.Environment[prefix + "Name"] = i == 0 ? "recording-admin" : "driver";
                info.Environment[prefix + "KeySha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
                info.Environment[prefix + "MachineIds__0"] = "78c7a098-fefd-c793-9861-23dd53362c46";
                info.Environment[prefix + "QualitySources__0"] = "LiveOperator";
                info.Environment[prefix + "CanConfigureRecording"] = i == 0 ? "true" : "false";
            }

            info.Environment["Security__Clients__0__MachineIds__1"] = "e8b0d4b1-3cf9-7e3a-c659-e2e967b74af0";
        });
    }

    /// <summary>Exercises actual FFmpeg capture and source failures against synthetic RTSP publishers with SQL unavailable.</summary>
    private static async Task RealCapture(string root, string dll, string ffmpeg, string mediamtx)
    {
        // Restore or stop each publisher deliberately so failures test continuation policy rather than uncontrolled fixture interference.
        var rtspPort = Port();
        var httpPort = Port();
        var serverConfig = Path.Combine(root, "mediamtx.yml");
        File.WriteAllText(serverConfig, $"logLevel: warn\nrtspAddress: 127.0.0.1:{rtspPort}\nrtspTransports: [tcp]\nmoq: no\nrtmp: no\nhls: no\nwebrtc: no\nsrt: no\npaths:\n  all_others:\n");
        var children = new List<Process>();
        var adminKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var driverKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var service = Service(dll, root, httpPort, ffmpeg, adminKey, driverKey);
        children.Add(service);
        try
        {
            children.Add(Child(mediamtx, [serverConfig], Path.Combine(root, "mediamtx.log")));
            await Until(async () =>
            {
                try
                {
                    using var tcp = new TcpClient();
                    await tcp.ConnectAsync(IPAddress.Loopback, rtspPort);
                    return true;
                }
                catch (SocketException)
                {
                    return false;
                }
            }, "RTSP server startup");
            var baseUrl = $"rtsp://127.0.0.1:{rtspPort}/";
            children.Add(Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "testsrc=size=160x120:rate=10", "-re", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-g", "10", "-pix_fmt", "yuv420p", "-c:a", "aac", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "camera"], Path.Combine(root, "camera-publisher.log")));
            children.Add(Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "testsrc2=size=160x120:rate=10", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-g", "10", "-an", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "camera2"], Path.Combine(root, "camera2-publisher.log")));
            children.Add(Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000", "-c:a", "pcm_mulaw", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "audio"], Path.Combine(root, "audio-publisher.log")));
            using var admin = new HttpClient
            {
                BaseAddress = new Uri($"http://127.0.0.1:{httpPort}")
            };
            using var driver = new HttpClient
            {
                BaseAddress = admin.BaseAddress
            };
            admin.DefaultRequestHeaders.Add("X-Api-Key", adminKey);
            driver.DefaultRequestHeaders.Add("X-Api-Key", driverKey);
            await Until(async () =>
            {
                try
                {
                    return (await admin.GetAsync("/health/live")).IsSuccessStatusCode;
                }
                catch (HttpRequestException)
                {
                    return false;
                }
            }, "service startup");
            Check((await admin.GetAsync("/recording")).IsSuccessStatusCode, "web page served");
            Check((await driver.GetAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46")).StatusCode == HttpStatusCode.Forbidden, "driver cannot read configuration");
            Check((await admin.GetAsync("/api/recording/configuration/edca5c4b-a479-2486-8d92-2d6b5ae79817")).StatusCode == HttpStatusCode.Forbidden, "admin machine scope enforced");
            var config = new MachineRecordingConfiguration
            {
                MachineName = "Test machine",
                Enabled = true,
                RecordingsDirectory = Path.Combine(root, "recordings"),
                SegmentMinutes = .025,
                AudioRtspUrl = baseUrl + "audio",
                Cameras = [new()
                {
                    Name = "A",
                    Url = baseUrl + "camera",
                    AudioSyncMs = 300
                }, new()
                {
                    Name = "B",
                    Url = baseUrl + "camera2",
                    AudioSyncMs = -300
                }

                ]
            };
            var saved = await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config);
            Check(saved.IsSuccessStatusCode, "save machine capture configuration");
            Check((await driver.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).StatusCode == HttpStatusCode.Forbidden, "driver cannot write configuration");
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).StatusCode == HttpStatusCode.Conflict, "HTTP configuration revision conflict");
            var session = Guid.NewGuid();
            long sequence = 0;
            var executionId = "real-capture-1";
            // Summary: Builds or submits a test CNC execution event while retaining the scenario's machine and sequence linkage.
            async Task<HttpResponseMessage> Event(string occurrence, string execution, DateTimeOffset? at = null)
            {
                return await driver.PostAsJsonAsync("/api/v6/events", new { schemaVersion = 6, eventId = Guid.NewGuid(), machineId = "78c7a098-fefd-c793-9861-23dd53362c46", driverSessionId = session, sequence = ++sequence, occurredAtUtc = at ?? DateTimeOffset.UtcNow, executionId = execution, category = "Execution", occurrence });
            }

            // Summary: Reads the actual lifecycle snapshot for one execution from the temporary service.
            async Task<ExecutionRecording?> Execution(string id)
            {
                var all = await admin.GetFromJsonAsync<List<ExecutionRecording>>("/api/recording/executions", Json);
                return all!.FirstOrDefault(x => x.ExecutionId == id);
            }

            var context = new MachiningContext
            {
                ContextId = Guid.NewGuid(),
                MachineId = Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46"),
                DriverSessionId = session,
                Sequence = ++sequence,
                OccurredAtUtc = DateTimeOffset.UtcNow,
                ExecutionId = executionId,
                ProgramName = "TEST.NC",
                MachineName = "Máquina teste",
                Tool = "T01",
                ProgrammedSpindleRpm = 1200,
                SpindleOverridePercent = 100
            };
            Check((await driver.PostAsJsonAsync("/api/v6/contexts", context)).IsSuccessStatusCode, "context accepted");
            await Task.Delay(1500); // Allow publishers to announce their paths before requesting real capture.
            Check((await driver.PostAsJsonAsync("/api/recording/check-sources/78c7a098-fefd-c793-9861-23dd53362c46", config)).StatusCode == HttpStatusCode.Forbidden, "driver cannot probe sources");
            Check((await admin.PostAsJsonAsync("/api/recording/check-sources/edca5c4b-a479-2486-8d92-2d6b5ae79817", config)).StatusCode == HttpStatusCode.Forbidden, "source probe machine scope enforced");
            var probeReply = await admin.PostAsJsonAsync("/api/recording/check-sources/78c7a098-fefd-c793-9861-23dd53362c46", config);
            Check(probeReply.IsSuccessStatusCode, "source probe endpoint succeeds");
            using (var probe = JsonDocument.Parse(await probeReply.Content.ReadAsStringAsync()))
            {
                var sources = probe.RootElement.GetProperty("sources").EnumerateArray().ToArray();
                Check(sources.Length == 3 && sources.All(x => x.GetProperty("available").GetBoolean()), "real RTSP check finds two cameras and audio");
            }

            config.Cameras[0].Url = baseUrl + "not-published";
            using (var cancelProbe = new CancellationTokenSource(500))
            {
                Check(await RecordingSources.Check(ffmpeg, config, 50, cancelProbe.Token)is null, "probe cancellation returns normally without cancellation exception");
            }

            Check((await RecordingSources.Check(ffmpeg, new(), 50, CancellationToken.None))is { Length: 0 }, "cancelled probe releases gate for next check");
            var probeClock = Stopwatch.StartNew();
            var unavailable = await admin.PostAsJsonAsync("/api/recording/check-sources/78c7a098-fefd-c793-9861-23dd53362c46", config);
            using (var probe = JsonDocument.Parse(await unavailable.Content.ReadAsStringAsync()))
            {
                var sources = probe.RootElement.GetProperty("sources").EnumerateArray().ToArray();
                Check(!sources[0].GetProperty("available").GetBoolean() && sources.Skip(1).All(x => x.GetProperty("available").GetBoolean()), "source probe distinguishes unavailable camera");
            }

            Check(probeClock.Elapsed.TotalSeconds >= 4 && probeClock.Elapsed.TotalSeconds < 15, "unavailable device receives bounded response window instead of immediate failure");
            var delayed = RecordingContinuation.Clone(config);
            delayed.AudioRtspUrl = baseUrl + "late-audio";
            delayed.AudioRtspProfiles = [new()
            {
                Name = "Delayed audio",
                AudioRtspUrl = delayed.AudioRtspUrl
            }

            ];
            var delayedProbe = admin.PostAsJsonAsync("/api/recording/check-sources/78c7a098-fefd-c793-9861-23dd53362c46", delayed);
            await Task.Delay(2000);
            children.Add(Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000", "-c:a", "pcm_mulaw", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "late-audio"], Path.Combine(root, "delayed-audio-publisher.log")));
            using (var reply = await delayedProbe)
            using (var probe = JsonDocument.Parse(await reply.Content.ReadAsStringAsync()))
            {
                var sources = probe.RootElement.GetProperty("sources").EnumerateArray().ToArray();
                Check(!sources[0].GetProperty("available").GetBoolean() && sources[1].GetProperty("available").GetBoolean() && sources[2].GetProperty("available").GetBoolean(), "offline camera cannot mark healthy camera and delayed audio unavailable");
            }

            var secondOffline = RecordingContinuation.Clone(config);
            secondOffline.Cameras[0].Url = baseUrl + "camera";
            secondOffline.Cameras[1].Url = baseUrl + "not-published";
            using (var reply = await admin.PostAsJsonAsync("/api/recording/check-sources/78c7a098-fefd-c793-9861-23dd53362c46", secondOffline))
            using (var probe = JsonDocument.Parse(await reply.Content.ReadAsStringAsync()))
            {
                var sources = probe.RootElement.GetProperty("sources").EnumerateArray().ToArray();
                Check(sources[0].GetProperty("available").GetBoolean() && !sources[1].GetProperty("available").GetBoolean() && sources[2].GetProperty("available").GetBoolean(), "second camera failure preserves first camera and external audio results");
            }

            var unchanged = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            Check(unchanged.Revision == 1 && unchanged.Cameras[0].Url == baseUrl + "camera", "probes do not save draft changes");
            Check(!Directory.Exists(config.RecordingsDirectory), "source probes do not create recordings");
            config.Cameras[0].Url = baseUrl + "camera";
            var eventId = Guid.NewGuid();
            var startAt = DateTimeOffset.UtcNow;
            var start = new
            {
                schemaVersion = 6,
                eventId,
                machineId = "78c7a098-fefd-c793-9861-23dd53362c46",
                driverSessionId = session,
                sequence = ++sequence,
                occurredAtUtc = startAt,
                executionId,
                category = "Execution",
                occurrence = "ExecutionStarted",
                contextId = context.ContextId
            };
            Check((await driver.PostAsJsonAsync("/api/v6/events", start)).StatusCode == HttpStatusCode.Accepted, "start durably accepted with SQL unavailable");
            Check((await driver.PostAsJsonAsync("/api/v6/events", start)).IsSuccessStatusCode, "identical start retry accepted");
            await Until(async () => (await Execution(executionId))?.State == "recording", "real capture did not become ready");
            Check((await admin.PostAsJsonAsync("/api/recording/check-sources/78c7a098-fefd-c793-9861-23dd53362c46", config)).StatusCode == HttpStatusCode.Conflict, "source checks blocked during capture");
            Check((await Execution(executionId))?.CaptureStartedAtUtc is not null, "capture start distinct from Driver timestamp");
            var adjustment = await driver.PostAsJsonAsync("/api/v6/events", new { schemaVersion = 6, eventId = Guid.NewGuid(), machineId = "78c7a098-fefd-c793-9861-23dd53362c46", driverSessionId = session, sequence = ++sequence, occurredAtUtc = DateTimeOffset.UtcNow, executionId, category = "Adjustment", occurrence = "SpindleAdjusted", spindleOverridePercent = 80, adjustedSpindleRpm = 960 });
            Check(adjustment.IsSuccessStatusCode, "spindle adjustment accepted during recording");
            var classificationAt = DateTimeOffset.UtcNow;
            Check((await driver.PostAsJsonAsync("/api/v6/events", new { schemaVersion = 6, eventId = Guid.NewGuid(), machineId = "78c7a098-fefd-c793-9861-23dd53362c46", driverSessionId = session, sequence = ++sequence, occurredAtUtc = classificationAt, executionId, category = "Quality", occurrence = "QualityClassificationChanged", classification = "Good", classificationSource = "LiveOperator", classifiedAtUtc = classificationAt })).IsSuccessStatusCode, "quality annotation accepted during recording");
            var parallelConfig = new MachineRecordingConfiguration
            {
                MachineName = "Test machine",
                Enabled = true,
                Mode = "AUDIO",
                AudioRtspUrl = baseUrl + "audio",
                SegmentMinutes = .025,
                RecordingsDirectory = Path.Combine(root, "recordings")
            };
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/e8b0d4b1-3cf9-7e3a-c659-e2e967b74af0", parallelConfig)).IsSuccessStatusCode, "second machine configured");
            var parallelSession = Guid.NewGuid();
            Check((await admin.PostAsJsonAsync("/api/v6/events", new { schemaVersion = 6, eventId = Guid.NewGuid(), machineId = "e8b0d4b1-3cf9-7e3a-c659-e2e967b74af0", driverSessionId = parallelSession, sequence = 1, occurredAtUtc = DateTimeOffset.UtcNow, executionId = "parallel", category = "Execution", occurrence = "ExecutionStarted" })).IsSuccessStatusCode, "second machine start");
            await Until(async () => (await Execution("parallel"))?.State == "recording", "parallel recording start");
            var driverView = await driver.GetFromJsonAsync<List<ExecutionRecording>>("/api/recording/executions", Json);
            Check(driverView!.All(e => e.MachineId == Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46")), "execution list respects driver machine scope");
            await Task.Delay(1200);
            Check((await admin.PostAsJsonAsync("/api/v6/events", new { schemaVersion = 6, eventId = Guid.NewGuid(), machineId = "e8b0d4b1-3cf9-7e3a-c659-e2e967b74af0", driverSessionId = parallelSession, sequence = 2, occurredAtUtc = DateTimeOffset.UtcNow, executionId = "parallel", category = "Execution", occurrence = "ExecutionCompleted" })).IsSuccessStatusCode, "second machine end");
            await Until(async () => (await Execution("parallel"))?.State == "completed", "parallel recording end");
            Check((await Execution(executionId))?.State == "recording", "one machine ending does not stop another");
            await Event("ExecutionStarted", executionId);
            Check((await Event("ExecutionStarted", "overlap")).IsSuccessStatusCode, "overlap event accepted independently of recording");
            await Until(async () => (await Execution("overlap"))?.State == "conflict", "overlap not classified");
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Mode = "AUDIO";
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configuration changes during capture accepted for next execution");
            await Task.Delay(4500);
            Check((await Event("ExecutionCompleted", executionId)).IsSuccessStatusCode, "end accepted");
            await Until(async () => (await Execution(executionId))?.State == "completed", "real capture did not finish");
            var finished = (await Execution(executionId))!;
            Check(finished.DurationSeconds > 2 && finished.DriverEndedAtUtc is not null, "actual media duration and Driver end persisted");
            Check(Directory.GetFiles(finished.Folder!, "video_*.mp4").Length >= 2 && Directory.GetFiles(finished.Folder!, "audio_*.wav").Length >= 2, "real segmented video and audio");
            Check(Directory.GetFiles(finished.Folder!, "camera_02_*.mp4").Length >= 2, "second camera without audio is captured in independent blocks");
            foreach (var file in new[]
            {
                "metadata.json",
                "contexts.json",
                "events.json",
                "driver_messages.json",
                "segment_diagnostics.json"
            }

            )
                Check(File.Exists(Path.Combine(finished.Folder!, file)), "artifact " + file);
            using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(finished.Folder!, "metadata.json")));
            Check(metadata.RootElement.GetProperty("Mode").GetString() == "VIDEO_AUDIO", "active capture retained its configuration snapshot");
            Check(metadata.RootElement.GetProperty("ProgramName").GetString() == "TEST.NC", "program identity retained");
            using var eventData = JsonDocument.Parse(File.ReadAllText(Path.Combine(finished.Folder!, "events.json")));
            var exportedEvents = eventData.RootElement.GetProperty("annotations").EnumerateArray().ToArray();
            Check(exportedEvents.Count(e => e.GetProperty("observations").GetString() == "ExecutionStarted" && e.GetProperty("timestamp_seconds").GetDouble() == 0) == 1, "real recording includes exactly one execution-start event at playback zero");
            Check(exportedEvents.Any(e => e.GetProperty("parameter_changes").GetProperty("SpindleSpeed").GetArrayLength() == 2), "adjustment exported with v319 parameter mask");
            Check(exportedEvents.Any(e => e.GetProperty("quality").GetInt32() == 4), "quality exported to v319 timeline");
            var folders = Directory.GetDirectories(Path.GetDirectoryName(finished.Folder!)!).Length;
            await Event("ExecutionStarted", executionId);
            await Event("ExecutionCompleted", executionId);
            await Task.Delay(500);
            Check(Directory.GetDirectories(Path.GetDirectoryName(finished.Folder!)!).Length == folders, "distinct duplicate execution start does not create another recording");
            await Event("ExecutionCompleted", "end-first");
            await Event("ExecutionStarted", "end-first");
            await Until(async () => (await Execution("end-first"))?.State == "ended_without_start", "end-before-start handling");
            await Event("ExecutionStarted", "stale", DateTimeOffset.UtcNow.AddMinutes(-5));
            await Until(async () => (await Execution("stale"))?.State == "missed", "stale start should not record current media");
            await Event("ExecutionStarted", "audio-only");
            await Until(async () => (await Execution("audio-only"))?.State == "recording", "audio-only start");
            await Task.Delay(1600);
            await Event("ExecutionAborted", "audio-only");
            await Until(async () => (await Execution("audio-only"))?.State == "aborted", "audio-only abort");
            var aborted = (await Execution("audio-only"))!;
            Check(Directory.GetFiles(aborted.Folder!, "video_*.mp4").Length == 0 && Directory.GetFiles(aborted.Folder!, "audio_*.wav").Length > 0, "audio-only mode and abort preserve files");
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Mode = "VIDEO";
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure camera-only capture");
            await Event("ExecutionStarted", "video-only");
            await Until(async () => (await Execution("video-only"))?.State == "recording", "camera-only start");
            await Task.Delay(1600);
            await Event("ExecutionCompleted", "video-only");
            await Until(async () => (await Execution("video-only"))?.State == "completed", "camera-only end");
            var videoOnly = (await Execution("video-only"))!;
            Check(Directory.GetFiles(videoOnly.Folder!, "audio_*.wav").Length == 0 && Directory.GetFiles(videoOnly.Folder!, "camera_02_*.mp4").Length > 0, "camera-only excludes external audio");
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Mode = "VIDEO";
            config.Cameras[0].Enabled = false;
            config.Cameras[1].Enabled = true;
            var firstConfiguredName = config.Cameras[0].Name;
            var secondConfiguredName = config.Cameras[1].Name;
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure only second camera");
            await Event("ExecutionStarted", "second-only");
            await Until(async () => (await Execution("second-only"))?.State == "recording", "second-only capture starts");
            await Task.Delay(1800);
            await Event("ExecutionCompleted", "second-only");
            await Until(async () => (await Execution("second-only"))?.State == "completed", "second-only capture completes");
            var secondOnly = (await Execution("second-only"))!;
            Check(Directory.GetFiles(secondOnly.Folder!, "video_*.mp4").Length > 0, "sole selected second camera writes primary video segments");
            using (var secondMetadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(secondOnly.Folder!, "metadata.json"))))
                Check(secondMetadata.RootElement.GetProperty("VideoFiles").GetArrayLength() > 0 && secondMetadata.RootElement.GetProperty("Cameras")[0].GetProperty("Name").GetString() == secondConfiguredName, "metadata points to actual selected second camera and video files");
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            Check(config.Cameras[0].Name == firstConfiguredName && !config.Cameras[0].Enabled && config.Cameras[1].Name == secondConfiguredName && config.Cameras[1].Enabled, "primary output mapping does not change saved camera order or selection");
            config.Mode = "VIDEO_AUDIO";
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure second camera with external audio");
            await Event("ExecutionStarted", "second-with-audio");
            await Until(async () => (await Execution("second-with-audio"))?.State == "recording", "second camera with audio starts");
            await Task.Delay(1800);
            await Event("ExecutionCompleted", "second-with-audio");
            await Until(async () => (await Execution("second-with-audio"))?.State == "completed", "second camera with audio completes");
            var secondAudio = (await Execution("second-with-audio"))!;
            Check(Directory.GetFiles(secondAudio.Folder!, "video_*.mp4").Length > 0 && Directory.GetFiles(secondAudio.Folder!, "audio_*.wav").Length > 0, "second camera video is retained alongside external audio");
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Mode = "VIDEO_AUDIO";
            config.AllowAudioOnlyFallback = false;
            config.StopOnlyWhenAllDevicesUnavailable = false;
            config.Cameras = [new()
            {
                Name = "Unavailable camera diagnosis",
                Url = baseUrl + "not-published"
            }

            ];
            config.AudioRtspUrl = baseUrl + "missing-audio";
            config.AudioRtspProfiles = [new()
            {
                Name = "Unavailable microphone diagnosis",
                AudioRtspUrl = config.AudioRtspUrl
            }

            ];
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure unavailable sources for diagnosis");
            await Event("ExecutionStarted", "unavailable-diagnosis");
            await Until(async () => (await Execution("unavailable-diagnosis"))?.State == "failed", "unavailable recording diagnosed");
            Check((await driver.GetAsync("/api/recording/log/78c7a098-fefd-c793-9861-23dd53362c46/unavailable-diagnosis")).StatusCode == HttpStatusCode.Forbidden, "driver cannot read diagnostic logs");
            Check((await admin.GetAsync("/api/recording/log/edca5c4b-a479-2486-8d92-2d6b5ae79817/unavailable-diagnosis")).StatusCode == HttpStatusCode.Forbidden, "log machine scope enforced");
            Check((await admin.GetAsync("/api/recording/log/78c7a098-fefd-c793-9861-23dd53362c46/unavailable-diagnosis")).IsSuccessStatusCode, "admin can open recording log");
            Check((await admin.GetAsync("/api/recording/log/78c7a098-fefd-c793-9861-23dd53362c46/missing-recording")).StatusCode == HttpStatusCode.NotFound, "missing recording log handled");
            var diagnosis = (await Execution("unavailable-diagnosis"))!.Detail!;
            Check(diagnosis.Contains("Unavailable camera diagnosis") && diagnosis.Contains("Unavailable microphone diagnosis"), "recording failure identifies camera and audio by name");
            Check(diagnosis.Contains("Verificação após a falha") && !diagnosis.Contains(baseUrl), "diagnosis explains timing without leaking endpoints");
            // Exercise the narrower audio fallback independently from the general survivor policy.
            var fallbackVideo = Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "testsrc2=size=160x120:rate=10", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-g", "10", "-an", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "fallback-camera"], Path.Combine(root, "fallback-camera.log"));
            children.Add(fallbackVideo);
            var fallbackAudio = Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "sine=frequency=700:sample_rate=48000", "-c:a", "pcm_mulaw", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "fallback-audio"], Path.Combine(root, "fallback-audio.log"));
            children.Add(fallbackAudio);
            await Task.Delay(1500);
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Mode = "VIDEO_AUDIO";
            config.StopOnlyWhenAllDevicesUnavailable = false;
            config.AllowAudioOnlyFallback = true;
            config.AudioRtspUrl = baseUrl + "fallback-audio";
            config.AudioRtspProfiles = [];
            config.Cameras = [new()
            {
                Name = "Fallback camera",
                Url = baseUrl + "fallback-camera"
            }

            ];
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure narrow camera-loss fallback");
            await Event("ExecutionStarted", "narrow-camera-loss");
            await Until(async () => (await Execution("narrow-camera-loss"))?.State == "recording", "narrow fallback starts with video and audio");
            await Task.Delay(1800);
            fallbackVideo.Kill(true);
            await fallbackVideo.WaitForExitAsync();
            await Until(async () =>
            {
                var e = await Execution("narrow-camera-loss");
                return e?.State == "recording" && (e.Detail?.Contains("Fallback camera") ?? false);
            }, "narrow fallback continues with audio after camera dropout");
            await Task.Delay(1800);
            await Event("ExecutionCompleted", "narrow-camera-loss");
            await Until(async () => (await Execution("narrow-camera-loss"))?.State == "completed", "narrow fallback completes");
            var narrowRecording = (await Execution("narrow-camera-loss"))!;
            Check(RecordingArtifacts.HasRecordedVideo(narrowRecording.Folder!) && Directory.GetFiles(narrowRecording.Folder!, "audio_*.wav").Length > 0, "narrow fallback preserves original video and audio continuation");
            fallbackVideo = Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "testsrc2=size=160x120:rate=10", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-g", "10", "-an", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "fallback-camera"], Path.Combine(root, "fallback-camera-restored.log"));
            children.Add(fallbackVideo);
            await Task.Delay(1500);
            await Event("ExecutionStarted", "narrow-audio-loss");
            await Until(async () => (await Execution("narrow-audio-loss"))?.State == "recording", "narrow policy restarts with both sources");
            await Task.Delay(1700);
            fallbackAudio.Kill(true);
            await fallbackAudio.WaitForExitAsync();
            await Until(async () => (await Execution("narrow-audio-loss"))?.State == "interrupted", "narrow fallback still stops when required audio fails");
            Check((await Execution("narrow-audio-loss"))!.State == "interrupted", "audio-only fallback never silently switches to video-only");
            fallbackVideo.Kill(true);
            await fallbackVideo.WaitForExitAsync();
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.AudioRtspUrl = baseUrl + "audio";
            config.AudioRtspProfiles = [];
            config.Mode = "VIDEO_AUDIO";
            config.AllowAudioOnlyFallback = true;
            config.StopOnlyWhenAllDevicesUnavailable = false;
            config.Cameras = [new()
            {
                Name = "Unavailable camera 1",
                Url = baseUrl + "not-published"
            }, new()
            {
                Name = "Unavailable camera 2",
                Url = baseUrl + "also-not-published"
            }

            ];
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure explicit audio fallback");
            await Event("ExecutionStarted", "fallback");
            await Until(async () => (await Execution("fallback"))?.State == "recording", "fallback start");
            await Task.Delay(1600);
            await Event("ExecutionCompleted", "fallback");
            await Until(async () => (await Execution("fallback"))?.State == "completed", "fallback end");
            var fallback = (await Execution("fallback"))!;
            Check(fallback.Detail!.StartsWith("Gravação concluída.") && !fallback.Detail.Contains("A gravação continua"), "partial recording ends with final completion message and data warning");
            Check(Directory.GetFiles(fallback.Folder!, "audio_*.wav").Length > 0 && Directory.GetFiles(fallback.Folder!, "video_*.mp4").Length == 0 && fallback.Detail!.Contains("apenas áudio", StringComparison.Ordinal), "authorized fallback is explicit and preserves audio");
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Mode = "VIDEO_AUDIO";
            config.AllowAudioOnlyFallback = true;
            config.Cameras = [new()
            {
                Name = "Available",
                Url = baseUrl + "camera"
            }, new()
            {
                Name = "Unavailable",
                Url = baseUrl + "not-published"
            }

            ];
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure partial camera availability");
            await Event("ExecutionStarted", "partial-cameras");
            await Until(async () => (await Execution("partial-cameras"))?.State == "recording", "partial camera start");
            await Task.Delay(1600);
            await Event("ExecutionCompleted", "partial-cameras");
            await Until(async () => (await Execution("partial-cameras"))?.State == "completed", "partial camera completion");
            var partial = (await Execution("partial-cameras"))!;
            using (var partialMetadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(partial.Folder!, "metadata.json"))))
                Check(partialMetadata.RootElement.GetProperty("Mode").GetString() == "VIDEO_AUDIO" && partialMetadata.RootElement.GetProperty("Cameras").GetArrayLength() == 1, "one camera failing does not force audio-only recording");
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            Check(config.Cameras.Count(x => x.Enabled) == 2, "failed camera is excluded only from this recording snapshot");
            config.Mode = "AUDIO";
            config.AllowAudioOnlyFallback = false;
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "restore audio-only capture");
            using (var simulated = new DriverSimulator.SimulationSession(admin.BaseAddress!.ToString(), Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46"), driverKey, "SIM-TEST-CONTEXTO.NC"))
            {
                await simulated.StartAsync();
                await Until(async () => (await Execution(simulated.ExecutionId))?.State == "recording", "complete simulated context recording start");
                await Task.Delay(1600);
                await simulated.StopAsync();
                await Until(async () => (await Execution(simulated.ExecutionId))?.State == "completed", "complete simulated context recording end");
                var simulatedRecording = (await Execution(simulated.ExecutionId))!;
                using var simulatedContexts = JsonDocument.Parse(File.ReadAllText(Path.Combine(simulatedRecording.Folder!, "contexts.json")));
                var savedContext = simulatedContexts.RootElement.GetProperty("contexts")[0].GetProperty("context");
                Check(savedContext.GetProperty("ProgramName").GetString() == "SIM-TEST-CONTEXTO.NC" && savedContext.GetProperty("Work").GetString() == "SIM-TEST-CONTEXTO.NC", "real recording context contains simulated program name");
                Check(savedContext.GetProperty("Tool").GetProperty("DiameterMm").GetDouble() > 0 && !string.IsNullOrWhiteSpace(savedContext.GetProperty("PartMaterial").GetString()), "real recording context contains simulated tool and workpiece data");
                using var simulatedMetadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(simulatedRecording.Folder!, "metadata.json")));
                Check(simulatedMetadata.RootElement.GetProperty("ProgramName").GetString() == "SIM-TEST-CONTEXTO.NC", "program name is also preserved in recording metadata");
            }

            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            var tailArguments = children[2].StartInfo.ArgumentList.ToArray();
            tailArguments[^1] = baseUrl + "tail-video";
            var tailPublisher = Child(ffmpeg, tailArguments, Path.Combine(root, "tail-video-publisher.log"));
            children.Add(tailPublisher);
            await Task.Delay(1500);
            config.Mode = "VIDEO_AUDIO";
            config.StopOnlyWhenAllDevicesUnavailable = true;
            config.AllowAudioOnlyFallback = false;
            config.Cameras = [new()
            {
                Name = "Tail video camera",
                Url = baseUrl + "tail-video"
            }

            ];
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure video then audio-only tail");
            await Event("ExecutionStarted", "video-to-audio-tail");
            await Until(async () => (await Execution("video-to-audio-tail"))?.State == "recording", "video tail capture starts");
            await Task.Delay(1800);
            tailPublisher.Kill(true);
            await tailPublisher.WaitForExitAsync();
            await Until(async () =>
            {
                var e = await Execution("video-to-audio-tail");
                return e?.State == "recording" && e.Detail?.Contains("Tail video camera") == true;
            }, "audio continues after video tail failure");
            await Task.Delay(1500);
            await Event("ExecutionCompleted", "video-to-audio-tail");
            await Until(async () => (await Execution("video-to-audio-tail"))?.State == "completed", "video to audio tail completes");
            var tailRecording = (await Execution("video-to-audio-tail"))!;
            Check(RecordingArtifacts.HasRecordedVideo(tailRecording.Folder!) && !tailRecording.Detail!.Contains("Modo apenas áudio"), "final message never calls a recording with actual video audio-only");
            // Drop real synthetic publishers while capture is running. Keep the same execution,
            // folder and file identities when a subset survives.
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Mode = "VIDEO_AUDIO";
            config.StopOnlyWhenAllDevicesUnavailable = true;
            config.AllowAudioOnlyFallback = false;
            config.Cameras = [new()
            {
                Name = "Drop camera one",
                Url = baseUrl + "camera"
            }, new()
            {
                Name = "Drop camera two",
                Url = baseUrl + "camera2"
            }

            ];
            config.AudioRtspUrl = baseUrl + "audio";
            config.AudioRtspProfiles = [new()
            {
                Name = "Drop microphone",
                AudioRtspUrl = config.AudioRtspUrl
            }

            ];
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure continue-with-survivors policy");
            using (var dropout = new DriverSimulator.SimulationSession(admin.BaseAddress!.ToString(), Guid.Parse("78c7a098-fefd-c793-9861-23dd53362c46"), driverKey, "DROPOUT.NC"))
            {
                await dropout.StartAsync();
                await Until(async () => (await Execution(dropout.ExecutionId))?.State == "recording", "dropout recording starts");
                await Task.Delay(2200);
                var beforeDrop = (await Execution(dropout.ExecutionId))!;
                var originalFolder = beforeDrop.Folder!;
                await Until(() =>
                {
                    try
                    {
                        using var stream = new FileStream(Path.Combine(originalFolder, "video_segments.csv"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var reader = new StreamReader(stream);
                        return Task.FromResult(reader.ReadLine()is not null);
                    }
                    catch (IOException)
                    {
                        return Task.FromResult(false);
                    }
                }, "first complete block finalized before dropout");
                var preservedFile = Directory.GetFiles(originalFolder, "video_*.mp4").Order().First();
                var preservedHash = SHA256.HashData(File.ReadAllBytes(preservedFile));
                children[2].Kill(true);
                await children[2].WaitForExitAsync();
                await Until(async () =>
                {
                    var entry = await Execution(dropout.ExecutionId);
                    return entry?.State == "recording" && (entry.Detail?.Contains("Drop camera one") ?? false);
                }, "recording continues after primary camera disappears");
                Check((await Execution(dropout.ExecutionId))!.Folder == originalFolder && SHA256.HashData(File.ReadAllBytes(preservedFile)).SequenceEqual(preservedHash), "continuation keeps same folder and completed blocks");
                Check((await dropout.StatusAsync())?.State == "recording" && !dropout.Finished, "simulator stays active while surviving devices record");
                await Task.Delay(1800);
                children[4].Kill(true);
                await children[4].WaitForExitAsync();
                await Until(async () =>
                {
                    var entry = await Execution(dropout.ExecutionId);
                    return entry?.State == "recording" && (entry.Detail?.Contains("Drop microphone") ?? false);
                }, "secondary camera continues after external audio disappears");
                Check(!(await Execution(dropout.ExecutionId))!.Detail!.Contains("Drop camera one"), "latest live failure replaces earlier camera warning");
                Check(Directory.GetFiles(originalFolder, "camera_02_*.mp4").Length > 1 && Directory.GetFiles(originalFolder, "audio_*.wav").Length > 0, "secondary camera identity and earlier audio blocks preserved");
                Check(File.ReadAllText(Path.Combine(originalFolder, "recording_parts.json")).Contains("TimelineOffsetSeconds"), "continuation timing and gaps are recorded explicitly");
                await Task.Delay(1700);
                children[3].Kill(true);
                await children[3].WaitForExitAsync();
                await Until(async () => (await Execution(dropout.ExecutionId))?.State == "interrupted", "recording stops when last device disappears");
                var notifications = await dropout.NotificationsAsync();
                var cameraNotice = notifications.FindIndex(n => n.Detail?.Contains("Drop camera one") == true);
                var audioNotice = notifications.FindIndex(n => n.Detail?.Contains("Drop microphone") == true);
                var finalNotice = notifications.FindLastIndex(n => n.State == "interrupted");
                Check(cameraNotice >= 0 && audioNotice > cameraNotice && finalNotice > audioNotice, "real Driver client receives missed camera audio and final notifications in order");
                Check((await dropout.NotificationsAsync()).Count == 0, "Driver notification cursor prevents repeated history on next poll");
                Check((await driver.GetAsync("/api/recording/notifications/e8b0d4b1-3cf9-7e3a-c659-e2e967b74af0/" + dropout.ExecutionId)).StatusCode == HttpStatusCode.Forbidden, "Driver notification endpoint respects machine scope");
                var page = await driver.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/recording/notifications/78c7a098-fefd-c793-9861-23dd53362c46/" + dropout.ExecutionId + "?after=0&limit=1");
                Check(page.GetProperty("items").GetArrayLength() == 1 && page.GetProperty("hasMore").GetBoolean(), "notifications support bounded cursor pagination");
                Check((await driver.GetAsync("/api/recording/notifications/78c7a098-fefd-c793-9861-23dd53362c46/" + dropout.ExecutionId + "?after=-1")).StatusCode == HttpStatusCode.BadRequest, "negative notification cursor rejected");
                var interruptedStatus = await dropout.StatusAsync();
                Check(dropout.Finished && interruptedStatus!.Detail!.Contains("interrompida"), "simulator closes interrupted recording automatically");
                Check(notifications[finalNotice].Detail!.Contains("Drop camera one") && notifications[finalNotice].Detail!.Contains("Drop microphone") && notifications[finalNotice].Detail!.Contains("Drop camera two"), "Driver final notification contains all failed devices");
                var finalDrop = (await Execution(dropout.ExecutionId))!;
                Check(finalDrop.Detail!.Contains("Drop camera one") && finalDrop.Detail.Contains("Drop microphone") && finalDrop.Detail.Contains("Drop camera two") && !finalDrop.Detail.Contains("A gravação continua"), "final interruption summarizes all failed devices without old continuation messages");
                Check(finalDrop.DurationSeconds > 4 && finalDrop.Detail!.Contains("Drop camera two"), "last failed device and accumulated timeline preserved");
                Check(Directory.GetFiles(originalFolder, "camera_02_segments_part*.csv").Length >= 2, "both continuations retained timing lists");
            }

            // Restore audio and secondary camera, then verify the unchecked option stops on any loss.
            children.Add(Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000", "-c:a", "pcm_mulaw", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "audio"], Path.Combine(root, "audio-restored.log")));
            var restoredCamera = Child(ffmpeg, ["-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "testsrc2=size=160x120:rate=10", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-g", "10", "-an", "-f", "rtsp", "-rtsp_transport", "tcp", baseUrl + "camera2"], Path.Combine(root, "camera2-restored.log"));
            children.Add(restoredCamera);
            await Task.Delay(1500);
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Cameras = [new()
            {
                Name = "Strict camera",
                Url = baseUrl + "camera2"
            }

            ];
            config.StopOnlyWhenAllDevicesUnavailable = false;
            config.AllowAudioOnlyFallback = false;
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "configure strict stop-on-one-loss policy");
            await Event("ExecutionStarted", "strict-dropout");
            await Until(async () => (await Execution("strict-dropout"))?.State == "recording", "strict recording starts");
            await Task.Delay(1700);
            restoredCamera.Kill(true);
            await restoredCamera.WaitForExitAsync();
            await Until(async () => (await Execution("strict-dropout"))?.State == "interrupted", "strict policy interrupts despite surviving audio");
            Check((await Execution("strict-dropout"))!.Detail!.Contains("Strict camera"), "strict interruption names unavailable device");
            config = (await admin.GetFromJsonAsync<MachineRecordingConfiguration>("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", Json))!;
            config.Mode = "AUDIO";
            config.StopOnlyWhenAllDevicesUnavailable = true;
            Check((await admin.PutAsJsonAsync("/api/recording/configuration/78c7a098-fefd-c793-9861-23dd53362c46", config)).IsSuccessStatusCode, "restore audio-only before crash recovery checks");
            await Event("ExecutionStarted", "crash");
            await Until(async () => (await Execution("crash"))?.State == "recording", "capture before service crash");
            await Task.Delay(1200);
            service.Kill(true);
            await service.WaitForExitAsync();
            children.Remove(service);
            service.Dispose();
            service = Service(dll, root, httpPort, ffmpeg, adminKey, driverKey);
            children.Add(service);
            await Until(async () =>
            {
                try
                {
                    return (await Execution("crash"))?.State == "interrupted";
                }
                catch (HttpRequestException)
                {
                    return false;
                }
            }, "crash recovery");
            await Event("ExecutionStarted", "crash");
            await Task.Delay(500);
            Check((await Execution("crash"))?.State == "interrupted", "restart never replays an interrupted start");
            Check((await Execution(executionId))?.State == "completed", "completed state survives restart");
        }
        finally
        {
            foreach (var p in children.AsEnumerable().Reverse())
                await Stop(p);
        }
    }
}
