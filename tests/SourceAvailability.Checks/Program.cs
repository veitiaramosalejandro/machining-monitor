using System.Text.Json;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Recording;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
var checks = 0;
void Check(bool value) { if (!value) throw new Exception("Source availability check failed"); checks++; }
var directory = Path.Combine(AppContext.BaseDirectory, "source-check-" + Guid.NewGuid().ToString("N"));
var store = new RecordingConfigurationStore(Options.Create(new IngestionOptions { DataDirectory = directory }), new EphemeralDataProtectionProvider());
var machine = Guid.NewGuid();
var draft = new MachineRecordingConfiguration {
    MachineName = "Source check", Mode = "VIDEO", AudioRtspUrl = "rtsp://live.example/audio", AudioRtspUsername = "live", AudioRtspPassword = "live-secret",
    RecordedAudioProfile = "Playback",
    AudioRtspProfiles = [new AudioProfile { Name = "Playback", AudioRtspUrl = "rtsp://recorded.example/audio", AudioRtspUsername = "recorded", AudioRtspPassword = "recorded-secret" }],
    Cameras = [new CameraConfiguration { Name = "Camera", Url = "rtsp://camera.example/video", Password = "camera-secret" }]
};
store.Save(machine, draft);
var publicDraft = store.Read(machine);
var before = JsonSerializer.Serialize(publicDraft);
var live = store.ForSourceCheck(machine, publicDraft, "live-audio");
Check(live.Mode == "AUDIO" && live.AudioRtspUrl == draft.AudioRtspUrl && live.AudioRtspPassword == "live-secret");
var recorded = store.ForSourceCheck(machine, publicDraft, "recorded-audio");
Check(recorded.Mode == "AUDIO" && recorded.AudioRtspUrl == "rtsp://recorded.example/audio");
Check(recorded.AudioRtspUsername == "recorded" && recorded.AudioRtspPassword == "recorded-secret");
publicDraft.Mode = "AUDIO";
var cameras = store.ForSourceCheck(machine, publicDraft, "cameras");
Check(cameras.Mode == "VIDEO" && cameras.Cameras[0].Password == "camera-secret");
publicDraft.Mode = "VIDEO";
Check(JsonSerializer.Serialize(publicDraft) == before);
Check(JsonSerializer.Serialize(store.Read(machine)) == before);
publicDraft.RecordedAudioProfile = "";
Check(store.ForSourceCheck(machine, publicDraft, "recorded-audio").AudioRtspUrl == "");
try { store.ForSourceCheck(machine, publicDraft, "invalid"); throw new Exception("Invalid category accepted"); } catch (ArgumentException) { checks++; }
Console.WriteLine($"PASS: {checks} source-category checks, saved passwords and unchanged draft/store.");
// Regression: recorded audio uses the live session token, never the saved profile password.
var coordinator = new AnalysisCoordinator(null!, store, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<AnalysisCoordinator>.Instance);
var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
var sessionType = typeof(AnalysisCoordinator).GetNestedType("Session", System.Reflection.BindingFlags.NonPublic)!;
var sessionId = Guid.NewGuid();
var start = new MachiningMonitor.Contracts.AnalysisStart(sessionId, "rtsp://recorded.example/audio", "temporary-user", "temporary-token", machine, "RecordingManager");
var session = Activator.CreateInstance(sessionType, start, "localhost", 7444, "owner", "")!;
var expires = sessionType.GetProperty("Expires")!;
expires.SetValue(session, DateTimeOffset.UtcNow.AddMinutes(5));
var sessions = (System.Collections.IDictionary)typeof(AnalysisCoordinator).GetField("sessions", flags)!.GetValue(coordinator)!;
sessions.Add(sessionId, session);
publicDraft.RecordedAudioProfile = "Playback";
var probe = store.ForSourceCheck(machine, publicDraft, "recorded-audio");
Check(coordinator.ApplyPlaybackSourceCredentials(machine, probe));
Check(probe.AudioRtspUsername == "temporary-user" && probe.AudioRtspPassword == "temporary-token");
Check(store.Read(machine, true).AudioRtspProfiles[0].AudioRtspPassword == "recorded-secret");
Check(!coordinator.ApplyPlaybackSourceCredentials(Guid.NewGuid(), probe));
probe.AudioRtspUrl = "rtsp://other.example/audio";
Check(!coordinator.ApplyPlaybackSourceCredentials(machine, probe));
probe.AudioRtspUrl = start.Url;
expires.SetValue(session, DateTimeOffset.UtcNow.AddSeconds(-1));
Check(!coordinator.ApplyPlaybackSourceCredentials(machine, probe));
expires.SetValue(session, DateTimeOffset.UtcNow.AddMinutes(5));
sessionType.GetProperty("Lease")!.SetValue(session, DateTimeOffset.UtcNow.AddSeconds(-1));
Check(!coordinator.ApplyPlaybackSourceCredentials(machine, probe));
sessionType.GetProperty("Lease")!.SetValue(session, DateTimeOffset.UtcNow.AddSeconds(20));
((CancellationTokenSource)sessionType.GetProperty("Pending")!.GetValue(session)!).Cancel();
Check(!coordinator.ApplyPlaybackSourceCredentials(machine, probe));
Console.WriteLine("PASS: playback token selected; stored secret unchanged; other machines/URLs, expired, stale and stopped sessions rejected.");

var ordinaryProbe = store.ForSourceCheck(machine, publicDraft, "recorded-audio");
Check(!coordinator.ApplyPlaybackSourceCredentials(machine, ordinaryProbe));
Check(ordinaryProbe.AudioRtspUsername == "recorded" && ordinaryProbe.AudioRtspPassword == "recorded-secret");
Console.WriteLine("PASS: ordinary broadcast without analysis retains configured credentials and can be probed.");
if (args.Length == 2) await MediaProbe.Check(args[0], args[1]);

if (args.Length == 3) await MediaProbe.Check(args[0], args[1], args[2]);
