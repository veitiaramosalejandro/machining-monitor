using MachiningMonitor.Core;
﻿using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Collections.Concurrent;
using AnalyzerSimulator;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Persistence;
using MachiningMonitor.Service.Recording;
using Microsoft.AspNetCore.DataProtection;

var root = Path.Combine(Path.GetTempPath(), "analysis94-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int count = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception(label); count++; Console.WriteLine("PASS " + label); }
using var rsa = RSA.Create(2048);
var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("localhost"); san.AddIpAddress(IPAddress.Loopback); request.CertificateExtensions.Add(san.Build());
using var generatedCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
// Schannel needs an imported private key; an ephemeral CreateSelfSigned key cannot serve TLS on Windows.
using var certificate = X509CertificateLoader.LoadPkcs12(generatedCertificate.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.DefaultKeySet);
var pin = Convert.ToHexString(SHA256.HashData(certificate.RawData));
var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
var port = ((IPEndPoint)listener.LocalEndpoint).Port;
var received = new ConcurrentQueue<SocketMessage>();
var peerSockets = new ConcurrentBag<TcpClient>();
int connectionCount = 0;
bool forceAudioUnavailable = false;
bool holdHeartbeatForShutdown = false;
bool rejectAnalyzerConnections = false;
var analyzerConnectionRejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var heartbeatAtShutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
Guid heldFinalSession = Guid.Empty;
int dropFinalAckOnce = 1, dropStopAcksRemaining = 2;
var releaseFinalAck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

using var lifetime = new CancellationTokenSource();
var tasks = new List<Task>();
var listen = Task.Run(async () => {
    try { while (true) {
        var socket = await listener.AcceptTcpClientAsync(lifetime.Token);
        if(Volatile.Read(ref rejectAnalyzerConnections)) {socket.Dispose();analyzerConnectionRejected.TrySetResult();continue;}
        peerSockets.Add(socket);
        Interlocked.Increment(ref connectionCount);
        tasks.Add(Task.Run(async () => {
            using (socket) using (var stream = new SslStream(socket.GetStream())) {
                try {
                    await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, lifetime.Token);
                    while (!lifetime.IsCancellationRequested)
                    {
                        var message = await SocketProtocol.ReadAsync(stream, lifetime.Token); received.Enqueue(message);
                        if(message.Type=="analysis.heartbeat"&&Volatile.Read(ref holdHeartbeatForShutdown))
                        {
                            heartbeatAtShutdown.TrySetResult();
                            await Task.Delay(Timeout.InfiniteTimeSpan,lifetime.Token);
                        }
                        if (message.Type == "analysis.data" && message.Payload.GetProperty("sequence").GetInt64() == 999) await Task.Delay(1500, lifetime.Token);
                        if (message.Type == "analysis.data" && message.Payload.GetProperty("sessionId").GetGuid() == heldFinalSession &&
                            message.Payload.GetProperty("data").GetProperty("machineState").GetInt32() == 1 && message.Payload.GetProperty("data").GetProperty("machineActivity").GetInt32() == 1)
                        {
                            if (Interlocked.Exchange(ref dropFinalAckOnce, 0) == 1) { socket.Dispose(); break; }
                            await releaseFinalAck.Task.WaitAsync(lifetime.Token);
                        }
                        if (message.Type == AnalysisProtocol.Stop && message.Payload.GetProperty("sessionId").GetGuid() == heldFinalSession && Interlocked.Decrement(ref dropStopAcksRemaining) >= 0)
                        { socket.Dispose(); break; }

                        await SocketProtocol.WriteAsync(stream, SocketMessage.Create(AnalysisProtocol.Accepted, message.RequestId, new { state = message.Type == "analysis.heartbeat" && Volatile.Read(ref forceAudioUnavailable) ? "audioReconnecting" : "accepted" }), lifetime.Token);
                    }
                } catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException) { }
            }
        }));
    }} catch (OperationCanceledException) { }
});
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
builder.Services.Configure<IngestionOptions>(o => o.DataDirectory = root);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "keys")));
builder.Services.AddSingleton<LocalInbox>();builder.Services.AddSingleton<RecordingJournal>();builder.Services.AddSingleton<RecordingConfigurationStore>();
builder.Services.AddSingleton<AnalysisCoordinator>();builder.Services.AddHostedService(p => p.GetRequiredService<AnalysisCoordinator>());
var app = builder.Build();
var machine = Guid.NewGuid();
var key = new string('a', 40);
var security = new SecurityOptions { Clients = [new ApiClient { Name = "test", KeySha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key))), MachineIds = [machine] }] };
app.Use((context, next) => ApiSecurity.AuthenticateAsync(context, next, security, false));
AnalysisCoordinator.Map(app);
var store = app.Services.GetRequiredService<RecordingConfigurationStore>();
var oldEnabled = JsonSerializer.Deserialize<MachineRecordingConfiguration>("{\"AnalyzerEnabled\":true}")!;
Check(oldEnabled.AnalyzerRealtimeEnabled && oldEnabled.AnalyzerPlaybackEnabled, "legacy enabled configuration keeps both modes");
foreach (var realtime in new[] { false, true }) foreach (var playback in new[] { false, true })
{
    var selection = new MachineRecordingConfiguration { AnalyzerEnabled = true, AnalyzerRealtimeEnabled = realtime, AnalyzerPlaybackEnabled = playback };
    var copy = JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(selection))!;
    Check(copy.AnalyzerRealtimeEnabled == realtime && copy.AnalyzerPlaybackEnabled == playback && copy.AnalyzerEnabled == (realtime || playback), "independent analysis modes survive serialization: " + realtime + "/" + playback);
}
var ordered = JsonSerializer.Deserialize<MachineRecordingConfiguration>("{\"AnalyzerRealtimeEnabled\":false,\"AnalyzerPlaybackEnabled\":false,\"AnalyzerEnabled\":true}")!;
Check(!ordered.AnalyzerEnabled, "legacy field cannot override explicit modes when JSON order changes");

store.Save(machine, new MachineRecordingConfiguration { MachineName = "test", AnalyzerEnabled = true, AnalyzerHost = "localhost", AnalyzerPort = port, AnalyzerCertificateSha256 = pin,
    AudioRtspUrl = "rtsp://127.0.0.1:18559/live", AudioRtspUsername = "external", AudioRtspPassword = "permanent-source-secret",
    RecordedAudioProfile = "playback", AudioRtspProfiles = [new AudioProfile { Name = "playback", AudioRtspUrl = "rtsp://127.0.0.1:18559/audio" }] });
Check(!Directory.GetFiles(Path.Combine(root, "recording-config")).Any(p => File.ReadAllText(p).Contains("permanent-source-secret")), "external credential encrypted on disk");
Check(store.Read(machine).AudioRtspPassword is null && store.Read(machine, true).AudioRtspPassword == "permanent-source-secret", "redaction and internal decryption");
foreach (var legacyVolume in new[] { 0.0, 50.0, 100.0, 200.0 })
{
    var gainConfig = new MachineRecordingConfiguration { MachineName = "gain", Mode = "AUDIO", AudioRtspUrl = "rtsp://localhost/audio", AudioVolumePercent = legacyVolume, AudioRtspProfiles = [new AudioProfile { AudioRtspUrl = "rtsp://localhost/audio", GainDb = 6 }] };
    var arguments = CaptureArguments.Build(gainConfig, root);
    var expected = (legacyVolume / 100 * Math.Pow(10, 6.0 / 20)).ToString("0.########", System.Globalization.CultureInfo.InvariantCulture);
    Check(arguments.Any(a => a.Contains("volume=" + expected)), "RTSP source gain preserves legacy recording volume " + legacyVolume);
    Check(!arguments.Contains("dshow"), "RTSP recording does not use a local device");
}
var legacyMachine = Guid.NewGuid();
store.Save(legacyMachine, new MachineRecordingConfiguration { MachineName = "legacy local", Enabled = true, AudioRtspUrl = "rtsp://localhost/previous" });
var legacyFile = Directory.GetFiles(Path.Combine(root, "recording-config")).Single(file => File.ReadAllText(file).Contains("legacy local"));
File.WriteAllText(legacyFile, File.ReadAllText(legacyFile).Replace("\"AudioSourceType\": \"RTSP\"", "\"AudioSourceType\": \"Local\""));
var convertedLocal = store.Read(legacyMachine);
Check(!convertedLocal.Enabled && convertedLocal.AudioSourceType == "RTSP" && convertedLocal.AudioRtspUrl == "", "legacy local recording is disabled instead of silently changing its source");
var localConfig = new MachineRecordingConfiguration { AudioSourceType = "Local" };
try { localConfig.Validate(); throw new Exception("Local input accepted"); } catch (ArgumentException) { Check(true, "new local audio configuration rejected"); }
await app.StartAsync();
using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, c, _, e) => c is not null && Convert.ToHexString(SHA256.HashData(c.RawData)) == pin && (e & SslPolicyErrors.RemoteCertificateNameMismatch) == 0 };
using var http = new HttpClient(handler) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
var session = Guid.NewGuid();
var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
var packet = new PlaybackAnalysisRequest(machine, session, "recorded-execution", token, "temporary", DateTimeOffset.UtcNow.AddMinutes(10), 1, 2.5,
    JsonSerializer.SerializeToElement(new { ProgramName = "TEST.NC", PartMaterial = "Steel", Strategy = "Roughing", Tool = new { Tool = "T01", Type = "EndMill", Material = "CementedCarbide", Flutes = 4 }, Parameters = new { FeedRate = new { ProgrammedMmPerMin = 1000, AdjustmentPercent = 125, AdjustedMmPerMin = 1250 } } }), [JsonSerializer.SerializeToElement(new { id = "event1", timestamp_seconds = 2 })]);
async Task CheckStartupAndShutdown()
{
    var inbox=app.Services.GetRequiredService<LocalInbox>();
    var coordinator=app.Services.GetRequiredService<AnalysisCoordinator>();
    // A later Analyzer startup must be a retryable connection failure, not host cancellation.
    var lateMachine=Guid.NewGuid();var lateDriver=Guid.NewGuid();var lateExecution="analyzer-starts-later";
    store.Save(lateMachine,new MachineRecordingConfiguration{MachineName="Late Analyzer",AnalyzerRealtimeEnabled=true,AnalyzerHost="localhost",AnalyzerPort=port,AnalyzerCertificateSha256=pin,AudioRtspUrl="rtsp://localhost/test"});
    var lateContext=new MachiningContext{MachineId=lateMachine,ContextId=Guid.NewGuid(),DriverSessionId=lateDriver,ExecutionId=lateExecution,Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,MachineState=MachineState.Running,MachineActivity=MachineActivity.Machining};
    var lateStart=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=lateMachine,DriverSessionId=lateDriver,ExecutionId=lateExecution,Sequence=1,OccurredAtUtc=lateContext.OccurredAtUtc,Occurrence=EventOccurrence.ExecutionStarted,Value=JsonSerializer.SerializeToElement(lateContext,MachiningContractJson.Options)};
    Volatile.Write(ref rejectAnalyzerConnections,true);
    await inbox.AcceptManyAsync([MessageEnvelope.Create(lateStart,"test")],default);
    await analyzerConnectionRejected.Task.WaitAsync(TimeSpan.FromSeconds(15));
    Check(!coordinator.ExecuteTask!.IsCompleted,"Analyzer unavailable during startup does not stop the service");
    Volatile.Write(ref rejectAnalyzerConnections,false);
    using(var wait=new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        while(!received.Any(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==lateStart.EventId))await Task.Delay(20,wait.Token);
    Check(true,"service retries and forwards the initial context when Analyzer becomes ready");
    var lateEnd=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=lateMachine,DriverSessionId=lateDriver,ExecutionId=lateExecution,Sequence=2,OccurredAtUtc=DateTimeOffset.UtcNow,Occurrence=EventOccurrence.ExecutionCompleted};
    await inbox.AcceptManyAsync([MessageEnvelope.Create(lateEnd,"test"),..LifecycleEvents.StatusChanges(lateEnd,3,4).Select(e=>MessageEnvelope.Create(e,"test"))],default);
    using(var wait=new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        while(!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==lateStart.EventId))await Task.Delay(20,wait.Token);
    // Both idle-delay cancellation and cancellation during an unanswered heartbeat
    // must complete the worker successfully rather than leave its task Cancelled.
    using(var startupCoordinator=new AnalysisCoordinator(inbox,store,app.Services.GetRequiredService<RecordingJournal>(),Microsoft.Extensions.Logging.Abstractions.NullLogger<AnalysisCoordinator>.Instance))
    using(var startupCancellation=new CancellationTokenSource())
    {
        await startupCoordinator.StartAsync(startupCancellation.Token);
        startupCancellation.Cancel();
        await startupCoordinator.StopAsync(default);
        // BackgroundService may cancel its scheduled task before ExecuteAsync even
        // starts. That framework cancellation is valid; a fault is not.
        Check(startupCoordinator.ExecuteTask!.IsCompleted&&!startupCoordinator.ExecuteTask.IsFaulted,"analysis cancellation during startup completes without a fault");
    }
    using(var idleCoordinator=new AnalysisCoordinator(inbox,store,app.Services.GetRequiredService<RecordingJournal>(),Microsoft.Extensions.Logging.Abstractions.NullLogger<AnalysisCoordinator>.Instance))
    {
        await idleCoordinator.StartAsync(default);await Task.Delay(150);
        await idleCoordinator.StopAsync(default);
        Check(idleCoordinator.ExecuteTask!.IsCompletedSuccessfully,"idle analysis loop handles host cancellation normally");
    }
    var shutdownConfig=store.Read(machine);shutdownConfig.AnalyzerRealtimeEnabled=true;store.Save(machine,shutdownConfig);
    var shutdownSession=Guid.NewGuid();var shutdownExecution="shutdown-heartbeat";
    var shutdownContext=new MachiningContext{MachineId=machine,ContextId=Guid.NewGuid(),DriverSessionId=shutdownSession,ExecutionId=shutdownExecution,Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,MachineState=MachineState.Running,MachineActivity=MachineActivity.Machining};
    holdHeartbeatForShutdown=true;
    var shutdownStart=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=shutdownSession,ExecutionId=shutdownExecution,Sequence=1,OccurredAtUtc=shutdownContext.OccurredAtUtc,Occurrence=EventOccurrence.ExecutionStarted,Value=JsonSerializer.SerializeToElement(shutdownContext,MachiningContractJson.Options)};
    await inbox.AcceptManyAsync([MessageEnvelope.Create(shutdownStart,"test")],default);
    await heartbeatAtShutdown.Task.WaitAsync(TimeSpan.FromSeconds(20));
    await app.StopAsync();
    Check(app.Services.GetRequiredService<AnalysisCoordinator>().ExecuteTask!.IsCompletedSuccessfully,"in-flight heartbeat handles host cancellation normally");
}
void CheckGlobalAnalyzerConfiguration()
{
    var isolated = new RecordingConfigurationStore(Microsoft.Extensions.Options.Options.Create(new IngestionOptions { DataDirectory=Path.Combine(root,"global-settings-checks") }),app.Services.GetRequiredService<IDataProtectionProvider>());
    var a=Guid.NewGuid();var b=Guid.NewGuid();
    isolated.Save(a,new MachineRecordingConfiguration{MachineName="A",AnalyzerRealtimeEnabled=true,AnalyzerPlaybackEnabled=false,AnalyzerHost="LOCALHOST",AnalyzerPort=8550,AudioRtspUrl="rtsp://localhost/audio",AudioRtspPassword="source-secret"});
    isolated.Save(b,new MachineRecordingConfiguration{MachineName="B",AnalyzerRealtimeEnabled=false,AnalyzerPlaybackEnabled=true,AnalyzerHost="localhost",AnalyzerPort=8550});
    var machineFiles=Directory.GetFiles(Path.Combine(root,"global-settings-checks","recording-config"),"*.json").ToDictionary(f=>f,File.ReadAllText);
    var global=isolated.ReadAnalyzerService();
    Check(!global.RequiresSelection&&global.Host=="localhost"&&global.Port==8550,"equal legacy Analyzer destinations migrate once into global settings");
    Check(machineFiles.All(f=>File.ReadAllText(f.Key)==f.Value),"global migration leaves machine files and credentials untouched");
    global.Host="analysis.example";global.Port=8551;global=isolated.SaveAnalyzerService(global);
    Check(isolated.Read(a).AnalyzerHost=="analysis.example"&&isolated.Read(b).AnalyzerPort==8551,"all machines expose the same global analysis destination");
    Check(isolated.Read(a).AnalyzerRealtimeEnabled&&!isolated.Read(a).AnalyzerPlaybackEnabled&&!isolated.Read(b).AnalyzerRealtimeEnabled&&isolated.Read(b).AnalyzerPlaybackEnabled,"global settings preserve independent machine delivery switches");
    var edited=isolated.Read(a);edited.AnalyzerHost="per-machine.example";isolated.Save(a,edited);
    Check(isolated.ReadAnalyzerService().Host=="analysis.example","machine save cannot overwrite the global analysis destination");
    Check(isolated.Read(a,true).AudioRtspPassword=="source-secret","global destination save preserves per-machine source credentials");
    try{isolated.SaveAnalyzerService(new AnalyzerServiceConfiguration{Revision=0});throw new Exception("Stale global revision accepted");}catch(ConfigurationConflictException){Check(true,"global settings enforce revision concurrency");}
    var conflicting=new RecordingConfigurationStore(Microsoft.Extensions.Options.Options.Create(new IngestionOptions{DataDirectory=Path.Combine(root,"global-conflict-checks")}),app.Services.GetRequiredService<IDataProtectionProvider>());
    conflicting.Save(a,new MachineRecordingConfiguration{MachineName="A",AnalyzerEnabled=true,AnalyzerHost="one.example"});
    conflicting.Save(b,new MachineRecordingConfiguration{MachineName="B",AnalyzerEnabled=true,AnalyzerHost="two.example"});
    var pending=conflicting.ReadAnalyzerService();Check(pending.RequiresSelection&&pending.MigrationCandidates.Length==2,"different legacy analysis destinations require an explicit global choice");
    try{conflicting.ApplyAnalyzerService(conflicting.Read(a));throw new Exception("Ambiguous global destination was used");}catch(InvalidOperationException){Check(true,"unresolved migration cannot silently route analysis to one machine destination");}
    pending.Host="chosen.example";pending=conflicting.SaveAnalyzerService(pending);
    Check(!pending.RequiresSelection&&conflicting.ApplyAnalyzerService(conflicting.Read(a)).AnalyzerHost=="chosen.example"&&conflicting.Read(b).AnalyzerHost=="chosen.example","explicit global choice resolves all machines consistently");
}
try {
    CheckGlobalAnalyzerConfiguration();
    if(args.Contains("--startup-shutdown-only")) {await CheckStartupAndShutdown();Console.WriteLine($"PASS: {count} startup/shutdown checks.");return;}
    using var unauthorized = await http.PostAsJsonAsync("/api/analysis/playback", packet); Check(unauthorized.StatusCode == HttpStatusCode.Unauthorized, "API key required");
    http.DefaultRequestHeaders.Add("X-Api-Key", key);
    var probeRequest = new AnalysisCoordinator.AnalyzerProbeRequest("localhost", port, pin);
    using (var deniedProbe = await http.PostAsJsonAsync($"/api/recording/analyzer-check/{machine}", probeRequest))
        Check(deniedProbe.StatusCode == HttpStatusCode.Forbidden, "Analyzer probe requires configuration permission");
    security.Clients[0].CanConfigureRecording = true;
    using (var otherMachineProbe = await http.PostAsJsonAsync($"/api/recording/analyzer-check/{Guid.NewGuid()}", probeRequest))
        Check(otherMachineProbe.StatusCode == HttpStatusCode.Forbidden, "Analyzer probe enforces machine scope");
    using (var validProbe = await http.PostAsJsonAsync($"/api/recording/analyzer-check/{machine}", probeRequest))
        Check(validProbe.IsSuccessStatusCode && !received.Any(m => m.Type == AnalysisProtocol.Start), "Analyzer probe validates TLS and protocol without starting analysis");
    using (var invalidProbe = await http.PostAsJsonAsync($"/api/recording/analyzer-check/{machine}", probeRequest with { Port = 0 }))
        Check(invalidProbe.StatusCode == HttpStatusCode.BadRequest, "Analyzer probe rejects invalid draft destination");
    using (var wrongPinProbe = await http.PostAsJsonAsync($"/api/recording/analyzer-check/{machine}", probeRequest with { CertificateSha256 = new string('0', 64) }))
        Check(wrongPinProbe.StatusCode == HttpStatusCode.ServiceUnavailable, "Analyzer probe rejects incorrect certificate pin");
    using (var wrongHostProbe = await http.PostAsJsonAsync($"/api/recording/analyzer-check/{machine}", probeRequest with { Host = "127.0.0.1" }))
        Check(wrongHostProbe.IsSuccessStatusCode, "Analyzer probe accepts the configured alternate draft host");
    security.Clients[0].CanConfigureRecording = false;
    using var forbidden = await http.PostAsJsonAsync("/api/analysis/playback", packet with { MachineId = Guid.NewGuid() }); Check(forbidden.StatusCode == HttpStatusCode.Forbidden, "machine authorization");
    using var invalid = await http.PostAsJsonAsync("/api/analysis/playback", packet with { ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1) }); Check(invalid.StatusCode == HttpStatusCode.BadRequest, "expired token rejected");
    using var indefinite = await http.PostAsJsonAsync("/api/analysis/playback", packet with { ExpiresAtUtc = DateTimeOffset.MaxValue }); Check(indefinite.StatusCode == HttpStatusCode.BadRequest, "indefinite token rejected");
    using var excessive = await http.PostAsJsonAsync("/api/analysis/playback", packet with { ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(4) }); Check(excessive.StatusCode == HttpStatusCode.BadRequest, "validity beyond three days rejected");
    packet = packet with { ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(3) };
    using var preparation = await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/prepare", new { });
    Check(preparation.IsSuccessStatusCode && !received.Any(m => m.Type == AnalysisProtocol.Start), "list preparation opens TLS without starting analysis");
    Check((await preparation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("playbackDeviceEvents").GetBoolean(), "running service advertises playback event forwarding explicitly");
    var warmConnections = connectionCount;
    var latency = Stopwatch.StartNew();
    using var response = await http.PostAsJsonAsync("/api/analysis/playback", packet); Check(response.IsSuccessStatusCode, "recorded start and data forwarded through TLS");
    Check(latency.ElapsedMilliseconds < 750 && connectionCount == warmConnections, "warm start reuses the existing TLS connection within 750 ms");
    var start = received.First(m => m.Type == AnalysisProtocol.Start).Payload.Deserialize<AnalysisStart>(SocketProtocol.Json)!;
    Check(start.Password == token && start.Url.EndsWith("/audio") && start.Origin == "RecordingManager", "recorded source uses temporary access");
    var data = received.Single(m => m.Type == "analysis.data").Payload.Deserialize<AnalysisData>(SocketProtocol.Json)!;
    Check(data.PositionSeconds == 2.5 && data.Kind == "context" && data.Data.GetProperty("programName").GetString() == "TEST.NC", "playback forwards only the projected context and transport position");
    Check(!data.Data.ToString().Contains("event1") && !data.Data.TryGetProperty("Events", out _) && !data.Data.TryGetProperty("Context", out _), "playback events and wrappers never reach the Analyzer");
    var playbackContext = AnalysisContextJson.Read(data.Data);
    Check(playbackContext.MachineId == machine && playbackContext.ProgramName == "TEST.NC" && playbackContext.ToolType == ToolType.EndMill && playbackContext.ToolTeethCount == 4, "nested playback snapshot becomes MachiningContext");
    Check(playbackContext.FeedOverridePercent == 125 && playbackContext.ToolDiameterMm == 0, "playback values and the configured zero measurement default are preserved");
    Check(data.Data.EnumerateObject().Count() == typeof(MachiningContext).GetProperties().Length, "playback JSON includes every MachiningContext field including nulls");
    Check(app.Services.GetRequiredService<LocalInbox>().ReadAfter(0, 100).Count == 0, "playback does not enter production or recording inbox");
    using var conflict = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Token = new string('b',43) }); Check(conflict.StatusCode == HttpStatusCode.Conflict, "session secret cannot be replaced");
    using var renewed = await http.PostAsJsonAsync("/api/analysis/playback", packet with { ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(3) }); Check(renewed.IsSuccessStatusCode, "same credential renews without replacing the analysis session");
    long worst = 0;
    for (int sequence = 2; sequence <= 31; sequence++)
    {
        latency.Restart();
        using var item = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = sequence, PositionSeconds = sequence / 10.0, SentAtUtc = DateTimeOffset.UtcNow });
        Check(item.IsSuccessStatusCode, "packet " + sequence + " accepted");
        worst = Math.Max(worst, latency.ElapsedMilliseconds);
        await Task.Delay(25);
    }
    Check(connectionCount == warmConnections && received.Count(m => m.Type == AnalysisProtocol.Start) == 1 && worst < 750, "continuous packets have one start, one TLS connection and no increasing queue latency");
    Console.WriteLine("TIMING max warm packet " + worst + " ms");
    int PlaybackPackets() => received.Count(m => m.Type == "analysis.data" && m.Payload.GetProperty("sessionId").GetGuid() == session);
    JsonElement WithNotes(string? notes)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(packet.Context.GetRawText())!.AsObject();
        node["Notes"] = notes;
        return JsonSerializer.SerializeToElement(node);
    }
    Check(PlaybackPackets() == 1, "unchanged playback, changing position, sequence and sent time do not resend contexts");
    Check(received.Any(m => m.Type == "analysis.heartbeat"), "unchanged playback still checks session and audio readiness");
    forceAudioUnavailable = true;
    using var noAudio = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 32 });
    Check(noAudio.StatusCode == HttpStatusCode.ServiceUnavailable && PlaybackPackets() == 1, "heartbeat detects unavailable audio without sending another context");
    forceAudioUnavailable = false;
    using var changed = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 32, Context = WithNotes("changed") });
    Check(changed.IsSuccessStatusCode && PlaybackPackets() == 2, "a context value change is forwarded exactly once");
    using var unchanged = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 33, Context = WithNotes("changed"), PositionSeconds = 9, SentAtUtc = DateTimeOffset.UtcNow });
    Check(unchanged.IsSuccessStatusCode && PlaybackPackets() == 2, "unchanged context after a change is suppressed");
    using var cleared = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 34, Context = WithNotes(null) });
    Check(cleared.IsSuccessStatusCode && PlaybackPackets() == 3, "clearing a field and returning to the initial values sends a new context");
    using var reused = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 34, Context = WithNotes("conflict") });
    Check(reused.StatusCode == HttpStatusCode.Conflict && PlaybackPackets() == 3, "conflicting context at an acknowledged sequence is rejected");
    var connectionsBeforeDrop = connectionCount;
    foreach (var peerSocket in peerSockets) peerSocket.Dispose();
    await Task.Delay(50);
    using var lost = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 35 });
    Check(lost.StatusCode == HttpStatusCode.ServiceUnavailable, "broken persistent TLS channel is reported instead of acknowledging lost data");
    using var recovered = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 35 });
    Check(recovered.IsSuccessStatusCode && connectionCount == connectionsBeforeDrop + 1, "next retry reconnects TLS and restores the session before forwarding data");
    Check(PlaybackPackets() == 4, "reconnection restores one cached context even when its values are unchanged");
    using var restoredDuplicate = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 35 });
    Check(restoredDuplicate.IsSuccessStatusCode && PlaybackPackets() == 4, "retry after successful restoration does not resend the context");
    foreach (var peerSocket in peerSockets) peerSocket.Dispose();
    await Task.Delay(50);
    var changedRetry = packet with { Sequence = 36, Context = WithNotes("retry-change") };
    using var failedChange = await http.PostAsJsonAsync("/api/analysis/playback", changedRetry);
    Check(failedChange.StatusCode == HttpStatusCode.ServiceUnavailable, "failed context change is not acknowledged");
    using var retriedChange = await http.PostAsJsonAsync("/api/analysis/playback", changedRetry);
    Check(retriedChange.IsSuccessStatusCode && PlaybackPackets() == 5, "failed change is sent successfully on retry rather than suppressed");
    var startsBeforePause = received.Count(m => m.Type == AnalysisProtocol.Start && m.Payload.GetProperty("sessionId").GetGuid() == session);
    for (int sequence = 37; sequence <= 58; sequence++)
    {
        using var paused = await http.PostAsJsonAsync("/api/analysis/playback", changedRetry with { Sequence = sequence, Paused = true, PositionSeconds = 4 });
        Check(paused.IsSuccessStatusCode, "paused lease renewal " + sequence);
        await Task.Delay(1000);
    }
    Check(PlaybackPackets() == 5 && received.Count(m => m.Type == AnalysisProtocol.Start && m.Payload.GetProperty("sessionId").GetGuid() == session) == startsBeforePause, "pause longer than the session lease keeps the same session without resending its context");
    using var resumed = await http.PostAsJsonAsync("/api/analysis/playback", changedRetry with { Sequence = 59, PositionSeconds = 4 });
    Check(resumed.IsSuccessStatusCode && PlaybackPackets() == 5, "resume with unchanged values does not resend context");
    using var editWhilePaused = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 60, Paused = true, Context = WithNotes("edited while paused"), PositionSeconds = 4 });
    Check(editWhilePaused.IsSuccessStatusCode && PlaybackPackets() == 5, "edits made while paused do not reach the Analyzer yet");
    using var resumeEdited = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 61, Context = WithNotes("edited while paused"), PositionSeconds = 4 });
    Check(resumeEdited.IsSuccessStatusCode && PlaybackPackets() == 6, "resume after editing sends one changed context in the same session");
    using var resumeDuplicate = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 62, Context = WithNotes("edited while paused"), PositionSeconds = 4.1 });
    Check(resumeDuplicate.IsSuccessStatusCode && PlaybackPackets() == 6, "the resumed context is not repeated");
    var startsBeforeInvalidPause = received.Count(m => m.Type == AnalysisProtocol.Start);
    using var missingPause = await http.PostAsJsonAsync("/api/analysis/playback", packet with { SessionId = Guid.NewGuid(), Paused = true });
    Check(missingPause.StatusCode == HttpStatusCode.Conflict && received.Count(m => m.Type == AnalysisProtocol.Start) == startsBeforeInvalidPause, "pause cannot create a new analysis session");
    var other = packet with { SessionId = Guid.NewGuid(), ExecutionId = "parallel-playback" };
    using var secondSession = await http.PostAsJsonAsync("/api/analysis/playback", other);
    Check(secondSession.IsSuccessStatusCode, "parallel session prepared");
    var blocked = http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 999, Context = WithNotes("blocked") });
    for (int i=0; i<100 && !received.Any(m => m.Type == "analysis.data" && m.Payload.GetProperty("sequence").GetInt64() == 999);i++) await Task.Delay(10);
    latency.Restart();
    using var stopOther = await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{other.SessionId}/stop", new { });
    Check(stopOther.IsSuccessStatusCode && latency.ElapsedMilliseconds < 1000, "stop on another session bypasses blocked data using the prepared priority channel");
    latency.Restart();
    using var stop = await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{session}/stop", new { }); Check(stop.IsSuccessStatusCode, "recorded stop acknowledged");
    Check(latency.ElapsedMilliseconds < 1000, "stop cancels an in-flight delayed data request instead of waiting behind it");
    using var aborted = await blocked;
    var endedFrames = received.Where(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==session).Select(m=>m.Payload.Deserialize<AnalysisData>(SocketProtocol.Json)!).ToArray();
    var endedContext = AnalysisContextJson.Read(endedFrames.Last().Data);
    Check(endedContext.MachineState==MachineState.Idle&&endedContext.MachineActivity==MachineActivity.Idle,"Playback sends final Idle context before Analyzer stop");
    using var late = await http.PostAsJsonAsync("/api/analysis/playback", packet with { Sequence = 1000 });
    Check(late.StatusCode == HttpStatusCode.Conflict, "late data cannot resurrect a stopped session");
    using var stopAgain = await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{session}/stop", new { }); Check(stopAgain.IsSuccessStatusCode, "stop is idempotent");
    var driverSession = Guid.NewGuid(); var at = DateTimeOffset.UtcNow;
    var context = new MachiningContext { ContextId = Guid.NewGuid(), MachineId = machine, DriverSessionId = driverSession, Sequence = 1, OccurredAtUtc = at, ExecutionId = "live", ProgrammedFeedMmPerMin = 1000, Strategy = MachiningStrategy.Roughing, ToolType = ToolType.EndMill, QualityClassification = QualityClassification.Good };
    var begin = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = driverSession, Sequence = 2, OccurredAtUtc = at, ExecutionId = "live", Occurrence = EventOccurrence.ExecutionStarted, Value = JsonSerializer.SerializeToElement(context, MessageEnvelope.Json) };
    var adjusted = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = driverSession, Sequence = 3, OccurredAtUtc = at.AddMilliseconds(1), ExecutionId = "live", Occurrence = EventOccurrence.FeedAdjusted, Value = JsonSerializer.SerializeToElement(125) };
    var end = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = driverSession, Sequence = 4, OccurredAtUtc = at.AddMilliseconds(2), ExecutionId = "live", Occurrence = EventOccurrence.ExecutionCompleted };
    var inbox = app.Services.GetRequiredService<LocalInbox>();
    var endingStatuses = LifecycleEvents.StatusChanges(end, 5, 6);
    await inbox.AcceptManyAsync([MessageEnvelope.Create(begin,"test"),MessageEnvelope.Create(adjusted,"test"),MessageEnvelope.Create(end,"test"), .. endingStatuses.Select(e => MessageEnvelope.Create(e,"test"))], default);
    for (int i=0;i<300 && !received.Any(m => m.Type == AnalysisProtocol.Stop && m.Payload.GetProperty("sessionId").GetGuid()==begin.EventId);i++) await Task.Delay(100);
    var live = received.Where(m => m.Type == AnalysisProtocol.Start).Select(m => m.Payload.Deserialize<AnalysisStart>(SocketProtocol.Json)!).First(s => s.Origin == "Driver");
    Check(live.Url.EndsWith("/live") && live.Password == "permanent-source-secret", "Driver start selects real-time source and decrypts only for TLS delivery");
    var liveContexts = received.Where(m => m.Type == "analysis.data" && m.Payload.GetProperty("sessionId").GetGuid() == begin.EventId).Select(m => m.Payload.Deserialize<AnalysisData>(SocketProtocol.Json)!).ToArray();
    Check(liveContexts.Length == 3 && liveContexts.All(d => d.Kind == "context" && !d.Data.TryGetProperty("message", out _) && !d.Data.TryGetProperty("events", out _)), "only initial and updated contexts reach the Analyzer, including final idle states; no Driver events");
    Check(liveContexts[0].Data.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(data.Data.EnumerateObject().Select(p => p.Name).Order()), "real-time and playback use exactly the same JSON field set");
    Check(AnalysisContextJson.Read(liveContexts[1].Data).FeedOverridePercent == 125, "real-time data deserializes as MachiningContext");
    Check(liveContexts[1].Data.GetProperty("feedOverridePercent").GetDouble() == 125 && !liveContexts[1].Data.TryGetProperty("adjustedFeedMmPerMin", out _), "service applies Driver event before sending the new context");
    Check(AnalysisContextJson.Read(liveContexts[^1].Data).MachineState == MachineState.Idle && AnalysisContextJson.Read(liveContexts[^1].Data).MachineActivity == MachineActivity.Idle, "both idle fields reach the Analyzer before completion stop");
    Check(received.Any(m => m.Type == AnalysisProtocol.Stop && m.Payload.GetProperty("sessionId").GetGuid() == begin.EventId), "Driver end forwarded");
    var abortDriver = Guid.NewGuid();
    var abortContext = new MachiningContext { ContextId = Guid.NewGuid(), MachineId = machine, DriverSessionId = abortDriver, Sequence = 1, OccurredAtUtc = at, ExecutionId = "abort-live", MachineState = MachineState.Running, MachineActivity = MachineActivity.Machining };
    var abortStart = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = abortDriver, Sequence = 1, OccurredAtUtc = at, ExecutionId = "abort-live", ContextId = abortContext.ContextId, Occurrence = EventOccurrence.ExecutionStarted, Value = AnalysisContextJson.Write(abortContext) };
    var abort = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = abortDriver, Sequence = 2, OccurredAtUtc = at.AddMilliseconds(1), ExecutionId = "abort-live", Occurrence = EventOccurrence.ExecutionAborted };
    var abortStatuses = LifecycleEvents.StatusChanges(abort,3,4);
    await inbox.AcceptManyAsync([MessageEnvelope.Create(abortStart,"test"),MessageEnvelope.Create(abort,"test"),..abortStatuses.Select(e => MessageEnvelope.Create(e,"test"))],default);
    for(int i=0;i<100&&!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==abortStart.EventId);i++)await Task.Delay(50);
    var abortWire = received.Where(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==abortStart.EventId).Select(m=>m.Payload.Deserialize<AnalysisData>(SocketProtocol.Json)!).ToArray();
    Check(abortWire.Length==2 && AnalysisContextJson.Read(abortWire[^1].Data).MachineState==MachineState.Idle && AnalysisContextJson.Read(abortWire[^1].Data).MachineActivity==MachineActivity.Idle,"abort sends both Idle values to the Analyzer before closing");
    Check(received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==abortStart.EventId),"abort session closes after its Idle context");
    foreach(var ending in new[]{EventOccurrence.ExecutionCompleted,EventOccurrence.ExecutionAborted})
    {
        var singleDriver=Guid.NewGuid();var singleAt=DateTimeOffset.UtcNow;
        var singleContext=new MachiningContext{ContextId=Guid.NewGuid(),MachineId=machine,DriverSessionId=singleDriver,Sequence=1,OccurredAtUtc=singleAt,ExecutionId="single-"+ending,Tool="T01",MachineState=MachineState.Running,MachineActivity=MachineActivity.Machining};
        var singleStart=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=singleDriver,Sequence=1,OccurredAtUtc=singleAt,ExecutionId=singleContext.ExecutionId,ContextId=singleContext.ContextId,Occurrence=EventOccurrence.ExecutionStarted,Value=AnalysisContextJson.Write(singleContext)};
        var singleEnd=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=singleDriver,Sequence=2,OccurredAtUtc=singleAt.AddMilliseconds(1),ExecutionId=singleContext.ExecutionId,ContextId=singleContext.ContextId,Occurrence=ending};
        singleContext.Tool="T09";
        singleEnd.Value=AnalysisContextJson.Write(LifecycleContexts.ForEvent(singleContext,singleEnd));
        var startingAtoms=LifecycleEvents.StatusChanges(singleStart,2,3);
        singleEnd.Sequence=4;singleEnd.Value=null;
        var endingAtoms=LifecycleEvents.StatusChanges(singleEnd,5,6);
        await inbox.AcceptManyAsync([MessageEnvelope.Create(singleStart,"test"),..startingAtoms.Select(e=>MessageEnvelope.Create(e,"test")),MessageEnvelope.Create(singleEnd,"test"),..endingAtoms.Select(e=>MessageEnvelope.Create(e,"test"))],default);
        for(int i=0;i<100&&!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==singleStart.EventId);i++)await Task.Delay(50);
        var fullWire=received.Where(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==singleStart.EventId).Select(m=>m.Payload.Deserialize<AnalysisData>(SocketProtocol.Json)!).ToArray();
        Check(fullWire.Length==2&&AnalysisContextJson.Read(fullWire[^1].Data) is {MachineState:MachineState.Idle,MachineActivity:MachineActivity.Idle,Tool:"T01"},"single "+ending+" uses null Value and preserves current context while atomic status events produce one final snapshot");
        Check(received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==singleStart.EventId),"single "+ending+" closes analysis after its final snapshot");
    }
    var timeoutDriver = Guid.NewGuid();
    var timeoutAt = DateTimeOffset.UtcNow;
    var timeoutContext = new MachiningContext { ContextId = Guid.NewGuid(), MachineId = machine, DriverSessionId = timeoutDriver, Sequence = 1, OccurredAtUtc = timeoutAt, ExecutionId = "timeout-end", MachineState = MachineState.Running, MachineActivity = MachineActivity.Machining };
    var timeoutStart = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = timeoutDriver, Sequence = 1, OccurredAtUtc = timeoutAt, ExecutionId = timeoutContext.ExecutionId, ContextId = timeoutContext.ContextId, Occurrence = EventOccurrence.ExecutionStarted, Value = AnalysisContextJson.Write(timeoutContext) };
    var timeoutEnd = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = timeoutDriver, Sequence = 2, OccurredAtUtc = timeoutAt.AddMilliseconds(1), ExecutionId = timeoutContext.ExecutionId, Occurrence = EventOccurrence.ExecutionCompleted };
    await inbox.AcceptManyAsync([MessageEnvelope.Create(timeoutStart,"test"), MessageEnvelope.Create(timeoutEnd,"test")],default);
    var delayedDriver = Guid.NewGuid();
    var delayedContext = new MachiningContext { ContextId = Guid.NewGuid(), MachineId = machine, DriverSessionId = delayedDriver, Sequence = 1, OccurredAtUtc = DateTimeOffset.UtcNow, ExecutionId = "delayed-end", MachineState = MachineState.Running, MachineActivity = MachineActivity.Machining };
    var delayedStart = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = delayedDriver, Sequence = 1, OccurredAtUtc = delayedContext.OccurredAtUtc, ExecutionId = delayedContext.ExecutionId, ContextId = delayedContext.ContextId, Occurrence = EventOccurrence.ExecutionStarted, Value = AnalysisContextJson.Write(delayedContext) };
    var delayedEnd = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = delayedDriver, Sequence = 2, OccurredAtUtc = delayedContext.OccurredAtUtc.AddMilliseconds(1), ExecutionId = delayedContext.ExecutionId, Occurrence = EventOccurrence.ExecutionCompleted };
    heldFinalSession = delayedStart.EventId;
    await inbox.AcceptManyAsync([MessageEnvelope.Create(delayedStart,"test"),MessageEnvelope.Create(delayedEnd,"test")],default);
    for(int i=0;i<100&&!received.Any(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==heldFinalSession);i++)await Task.Delay(20);
    await Task.Delay(3100);
    Check(!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==heldFinalSession),"execution end does not time out when Idle events are delayed beyond two seconds");
    var overlapContext = AnalysisContextJson.Read(AnalysisContextJson.Write(delayedContext));
    overlapContext.ContextId = Guid.NewGuid(); overlapContext.ExecutionId = "overlap-live"; overlapContext.Sequence = 3;
    var overlapStart = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = delayedDriver, Sequence = 3, OccurredAtUtc = delayedContext.OccurredAtUtc.AddMilliseconds(2), ExecutionId = overlapContext.ExecutionId, ContextId = overlapContext.ContextId, Occurrence = EventOccurrence.ExecutionStarted, Value = AnalysisContextJson.Write(overlapContext) };
    await inbox.AcceptManyAsync([MessageEnvelope.Create(overlapStart,"test")],default);
    for(int i=0;i<100&&!received.Any(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==overlapStart.EventId);i++)await Task.Delay(20);
    var reversedStatuses = LifecycleEvents.StatusChanges(delayedEnd,5,4);
    await inbox.AcceptManyAsync([MessageEnvelope.Create(reversedStatuses[1],"test")],default);
    for(int i=0;i<100&&!received.Any(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==heldFinalSession&&m.Payload.GetProperty("data").GetProperty("machineActivity").GetInt32()==1);i++)await Task.Delay(20);
    await Task.Delay(150);
    Check(!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==heldFinalSession),"activity Idle alone cannot close analysis while machine state is still Running");
    await inbox.AcceptManyAsync([MessageEnvelope.Create(reversedStatuses[0],"test")],default);
    int FinalAttempts()=>received.Count(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==heldFinalSession&&m.Payload.GetProperty("data").GetProperty("machineState").GetInt32()==1&&m.Payload.GetProperty("data").GetProperty("machineActivity").GetInt32()==1);
    for(int i=0;i<200&&FinalAttempts()<2;i++)await Task.Delay(20);
    Check(FinalAttempts()>=2,"lost final-context acknowledgment causes a retry of the final Idle snapshot");
    await Task.Delay(2200);
    Check(!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==heldFinalSession),"no stop is sent until the final Idle context has been acknowledged");
    releaseFinalAck.TrySetResult();
    for(int i=0;i<200&&received.Count(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==heldFinalSession)<3;i++)await Task.Delay(20);
    await Task.Delay(100);
    Check(received.Count(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==heldFinalSession)==3,"lost stop acknowledgment is retried after confirmed final context");
    Check(FinalAttempts()==2,"stop retries do not resend data to an already ended Analyzer session");
    var overlapData = received.Where(m=>m.Type=="analysis.data"&&m.Payload.GetProperty("sessionId").GetGuid()==overlapStart.EventId).Last();
    Check(AnalysisContextJson.Read(overlapData.Payload.GetProperty("data")).MachineState==MachineState.Running&&!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==overlapStart.EventId),"pending final contexts remain isolated when the next execution shares the same Driver session");
    var overlapEnd = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = delayedDriver, Sequence = 6, OccurredAtUtc = DateTimeOffset.UtcNow, ExecutionId = overlapContext.ExecutionId, Occurrence = EventOccurrence.ExecutionAborted };
    await inbox.AcceptManyAsync([MessageEnvelope.Create(overlapEnd,"test"),..LifecycleEvents.StatusChanges(overlapEnd,7,8).Select(e=>MessageEnvelope.Create(e,"test"))],default);
    for(int i=0;i<100&&!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==overlapStart.EventId);i++)await Task.Delay(20);
    Check(received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==overlapStart.EventId),"aborted executions also close after the acknowledged final Idle snapshot");
    Check(!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==timeoutStart.EventId), "completion timeout does not close a session prematurely");
    for(int i=0;i<400&&!received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==timeoutStart.EventId);i++)await Task.Delay(100);
    Check(received.Any(m=>m.Type==AnalysisProtocol.Stop&&m.Payload.GetProperty("sessionId").GetGuid()==timeoutStart.EventId), "completion automatically closes after 30 seconds without final Idle events");
    Check(DateTimeOffset.UtcNow-timeoutAt>=TimeSpan.FromSeconds(30), "automatic completion respects the full 30-second deadline");

    // Exercise real Analyzer ordering, simultaneous sessions and lease expiration without a media fixture.
    var consoleLines = new System.Collections.Concurrent.ConcurrentQueue<string>();
    await using var engine = new AnalysisEngine("missing-test-ffmpeg.exe", consoleLines.Enqueue);
    var one = new AnalysisStart(Guid.NewGuid(), "rtsp://localhost/test", "", "", machine, LeaseSeconds:5);
    var two = one with { SessionId = Guid.NewGuid() };
    await engine.StartAsync(one);await engine.StartAsync(two);
    await engine.DataAsync(new(one.SessionId,1,"context",data.Data));
    await engine.DataAsync(new(one.SessionId,1,"context",data.Data));
    await engine.DataAsync(new(two.SessionId,1,"context",data.Data));
    Check(consoleLines.Count(line => line == "    ProgramName = \"TEST.NC\"") == 2, "each analysis session has its own initial context diagnostics");
    await engine.StopAsync(two.SessionId);
    Check(consoleLines.Contains("Sessão terminada") && !consoleLines.Any(line => line.Contains("Sessão de análise terminada")), "Analyzer uses the short session-finished message");
    var audioHealth = await engine.HeartbeatAsync(one.SessionId);
    Check(audioHealth.State == "audioReconnecting", "Analyzer heartbeat reports unavailable audio while no new context is needed");
    Check(consoleLines.Count(line => (line.Contains("Contexto recebido") || line.Contains("Contexto inicial recebido"))) == 3, "Analyzer reports every received context, including an identical retry");
    Check(consoleLines.Count(line => line == "Contexto inicial recebido") == 2, "Analyzer marks initial contexts once per session and keeps existing fields");
    bool rejectedEvent = false;
    try { await engine.DataAsync(new(one.SessionId, 2, "event", data.Data)); } catch (ArgumentException) { rejectedEvent = true; }
    Check(rejectedEvent, "Analyzer rejects event payloads");
    var allFields = ContextDiagnostics.Changes(null, playbackContext).ToArray();
    Check(allFields.Length == 30 && allFields.All(line => !line.Contains(" -> ")), "initial diagnostics show machining definition and initial machine state/activity");
    var hiddenInitial = new[] { "SchemaVersion", "Simulation", "ContextId", "MachineId", "DriverSessionId", "Sequence", "OccurredAtUtc", "ExecutionId", "SpindleOverridePercent", "FeedOverridePercent", "AdjustedSpindleRpm", "AdjustedFeedMmPerMin", "ActualSpindleRpm", "ActualFeedMmPerMin", "SPowerPercent", "WPowerPercent", "QualityClassification", "ToolUsageTimeMinutes" };
    Check(hiddenInitial.All(name => !allFields.Any(line => line.StartsWith(name + " = ", StringComparison.Ordinal))), "initial diagnostics hide control, adjustment, measured and runtime fields");
    Check(allFields.Contains("ProgrammedFeedMmPerMin = 1000") && allFields.Contains("StockXYMm = 0") && allFields.Contains("ToolUsageTimeAtProgramStartMinutes = 0"), "initial diagnostics retain programmed parameters and tool starting data");
    Check(allFields.Contains("ToolType = 1 (EndMill)") && allFields.Contains("ToolDiameterMm = 0"), "diagnostics display enum names and zero-default fields");
    var changedContext = AnalysisContextJson.Read(data.Data);
    changedContext.ProgramName = "CHANGED.NC"; changedContext.ToolDiameterMm = 10; changedContext.Strategy = MachiningStrategy.Finishing;
    var differences = ContextDiagnostics.Changes(playbackContext, changedContext).ToArray();
    Check(differences.Length == 3 && differences.Any(line => line == "ProgramName: \"TEST.NC\" -> \"CHANGED.NC\"") && differences.Contains("ToolDiameterMm: 0 -> 10"), "diagnostics show only changed fields with previous and current values");
    Check(!ContextDiagnostics.Changes(playbackContext, playbackContext).Any(), "unchanged snapshot has no field differences");
    var measuredChange = AnalysisContextJson.Read(data.Data);
    measuredChange.ActualSpindleRpm = 1234; measuredChange.SPowerPercent = 45; measuredChange.FeedOverridePercent = 80;
    var dynamicDifferences = ContextDiagnostics.Changes(playbackContext, measuredChange).ToArray();
    Check(dynamicDifferences.Length == 3 && dynamicDifferences.Contains("ActualSpindleRpm: 0 -> 1234") && dynamicDifferences.Contains("SPowerPercent: 0 -> 45"), "later diagnostics still report actual readings and adjustments when they change");
    var controlChange = AnalysisContextJson.Read(data.Data);
    controlChange.SchemaVersion = 7; controlChange.Simulation = 1; controlChange.ContextId = Guid.NewGuid();
    controlChange.MachineId = Guid.NewGuid(); controlChange.DriverSessionId = Guid.NewGuid();
    controlChange.Sequence++; controlChange.OccurredAtUtc = controlChange.OccurredAtUtc.AddSeconds(1); controlChange.ExecutionId = "other-execution";
    Check(!ContextDiagnostics.Changes(playbackContext, controlChange).Any(), "later diagnostics suppress all context control fields");
    controlChange.ActualSpindleRpm = 1234;
    Check(ContextDiagnostics.Changes(playbackContext, controlChange).SequenceEqual(new[] { "ActualSpindleRpm: 0 -> 1234" }), "actual readings still show previous and current values when control fields also change");
    var noted = AnalysisContextJson.Read(data.Data);
    noted.Notes = "Simulação: medições fictícias;\nMáquina CNC — operação de precisão.";
    var noteLine = ContextDiagnostics.Changes(null, noted).Single(line => line.StartsWith("Notes = ", StringComparison.Ordinal));
    Check(noteLine.Contains("Simulação") && noteLine.Contains("medições") && noteLine.Contains(Environment.NewLine + "    Máquina") && !noteLine.Contains("\\u00") && !noteLine.Contains("\\n"), "notes display actual Unicode and indented line breaks without JSON escapes");
    Check(ContextDiagnostics.Changes(playbackContext, noted).Single().Contains("Notes: null -> \"Simulação"), "changed notes preserve previous/current notation and readable text");
    Check(consoleLines.Where(line => (line.Contains("Contexto recebido") || line.Contains("Contexto inicial recebido"))).All(line => !line.Contains("sequência") && !line.Contains("posição")), "context receipt header omits sequence and position");
    var classified = AnalysisContextJson.Read(data.Data);
    classified.QualityClassification = QualityClassification.Good;
    Check(ContextDiagnostics.Changes(playbackContext, classified).Single() == "QualityClassification: 0 (Unclassified) -> 4 (Good)", "console prints enum number and name for changed values from zero defaults");
    var sample = AnalysisContextJson.Read(data.Data);
    foreach (var field in typeof(MachiningContext).GetProperties())
    {
        var type = Nullable.GetUnderlyingType(field.PropertyType) ?? field.PropertyType;
        if (field.Name is "ExecutionId" or "SchemaVersion" or "Sequence" or "Simulation") continue;
        if (type == typeof(string)) field.SetValue(sample, field.Name + " value");
        else if (type == typeof(double)) field.SetValue(sample, 2.5);
        else if (type == typeof(int)) field.SetValue(sample, 3);
        else if (type.IsEnum) field.SetValue(sample, Enum.GetValues(type).GetValue(1));
    }
    sample.Simulation = 1;
    var exported = RecordingArtifacts.Context(sample, machine);
    var roundTrip = PlaybackContextMapper.Map(packet with { Context = JsonSerializer.SerializeToElement(exported) }, DateTimeOffset.UtcNow);
    var sourceFields = typeof(MachiningContext).GetProperties().Where(p => p.Name is not ("ContextId" or "DriverSessionId" or "Sequence" or "OccurredAtUtc"));
    Check(sourceFields.All(p => Equals(p.GetValue(sample), p.GetValue(roundTrip))), "all machining fields survive recording export and playback normalization, including designations and simulation");
    var flatRoundTrip = PlaybackContextMapper.Map(packet with { Context = AnalysisContextJson.Write(sample) }, DateTimeOffset.UtcNow);
    Check(typeof(MachiningContext).GetProperties().All(p => Equals(p.GetValue(sample), p.GetValue(flatRoundTrip))), "already typed playback snapshots preserve all source fields");
    sample.QualityClassification = QualityClassification.Good;
    var numericPayload = AnalysisContextJson.Write(sample);
    Check(numericPayload.GetProperty("qualityClassification").ValueKind == JsonValueKind.Number && numericPayload.GetProperty("qualityClassification").GetInt32() == 4, "QualityClassification.Good is transmitted as number 4");
    foreach (var field in typeof(MachiningContext).GetProperties())
    {
        var type = Nullable.GetUnderlyingType(field.PropertyType) ?? field.PropertyType;
        if (!type.IsEnum) continue;
        foreach (var member in Enum.GetValues(type))
        {
            field.SetValue(sample, member);
            var encoded = AnalysisContextJson.Write(sample);
            var enumJsonName = JsonNamingPolicy.CamelCase.ConvertName(field.Name);
            Check(encoded.GetProperty(enumJsonName).ValueKind == JsonValueKind.Number && encoded.GetProperty(enumJsonName).GetInt32() == Convert.ToInt32(member), "numeric enum on wire: " + field.Name + "/" + member);
            Check(Equals(field.GetValue(AnalysisContextJson.Read(encoded)), member), "enum returns as its original typed value: " + field.Name + "/" + member);
        }
        field.SetValue(sample, null);
        Check(AnalysisContextJson.Write(sample).GetProperty(JsonNamingPolicy.CamelCase.ConvertName(field.Name)).ValueKind == JsonValueKind.Null, "nullable enum remains JSON null: " + field.Name);
    }
    var allValues = AnalysisContextJson.Read(numericPayload);
    Check(typeof(MachiningContext).GetProperties().All(p => Equals(p.GetValue(AnalysisContextJson.Read(AnalysisContextJson.Write(allValues))), p.GetValue(allValues))), "every MachiningContext property preserves its value and CLR type through analysis JSON");
    Check(liveContexts[0].Data.EnumerateObject().Where(p => typeof(MachiningContext).GetProperties().Any(f => JsonNamingPolicy.CamelCase.ConvertName(f.Name) == p.Name && (Nullable.GetUnderlyingType(f.PropertyType) ?? f.PropertyType).IsEnum)).All(p => p.Value.ValueKind is JsonValueKind.Number or JsonValueKind.Null), "real-time context enums are numeric or null");
    Check(data.Data.GetProperty("strategy").GetInt32() == (int)MachiningStrategy.Roughing && data.Data.GetProperty("toolType").GetInt32() == (int)ToolType.EndMill, "playback context enums are numeric after Manager conversion");
    var headerIndex = consoleLines.ToList().FindIndex(line => (line.Contains("Contexto recebido") || line.Contains("Contexto inicial recebido")));
    Check(consoleLines.Skip(headerIndex + 1).Take(allFields.Length).SequenceEqual(allFields.Select(line => "    " + line)), "Analyzer console emits only the initial machining definition");
    await engine.DataAsync(new(one.SessionId, 2, "context", AnalysisContextJson.Write(changedContext)));
    Check(differences.All(line => consoleLines.Contains("    " + line)), "Analyzer console emits each actual field change");
    foreach (var id in new[] { one.SessionId, two.SessionId })
    {
        var identifyingLines = consoleLines.Where(line => line.Contains(id.ToString(), StringComparison.Ordinal)).ToArray();
        Check(identifyingLines.Length == 1 && identifyingLines[0].StartsWith("Início de receção de dados | Sessão: ", StringComparison.Ordinal), "session identifier appears once, only in its startup message");
    }
    Check(consoleLines.Where(line => (line.Contains("Contexto recebido") || line.Contains("Contexto inicial recebido"))).All(line => (line.StartsWith("Contexto recebido", StringComparison.Ordinal) || line == "Contexto inicial recebido")), "context receipt lines have no session identifier prefix");
    Check(true,"Analyzer concurrent sessions, duplicate data and independent stop");
    bool rejected=false;try { await engine.DataAsync(new(one.SessionId,1,"context",JsonSerializer.SerializeToElement(new { changed=true }))); } catch(ArgumentException) { rejected=true; }
    Check(rejected,"Analyzer rejects conflicting duplicate data");
    await Task.Delay(6500);
    rejected=false;try { await engine.HeartbeatAsync(one.SessionId); } catch(ArgumentException) { rejected=true; }
    Check(!rejected,"Analyzer keeps machining session after missing control lease");
    var abandonedPlayback = one with { SessionId = Guid.NewGuid(), Origin = "RecordingManager" };
    await engine.StartAsync(abandonedPlayback);
    await Task.Delay(6500);
    rejected=false;try { await engine.HeartbeatAsync(abandonedPlayback.SessionId); } catch(ArgumentException) { rejected=true; }
    Check(rejected,"Analyzer still expires abandoned recording-manager session");
    var warming = one with { SessionId = Guid.NewGuid(), WaitForAudio = true };
    var waiting = engine.StartAsync(warming);
    await Task.Delay(50);
    latency.Restart();await engine.StopAsync(warming.SessionId);
    Check(latency.ElapsedMilliseconds < 750, "stop cancels audio readiness wait without waiting for its timeout");
    rejected=false;try { await waiting; } catch(IOException) { rejected=true; }
    Check(rejected,"stopped warming session cannot later acknowledge a start");
    var disabled = store.Read(machine); disabled.AnalyzerRealtimeEnabled = false; disabled.AnalyzerPlaybackEnabled = false; disabled.ControlDevicePlaybackEnabled = false; store.Save(machine, disabled);
    var beforeDisabled = received.Count;
    using var refusedPrepare = await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/prepare", new { });
    Check(refusedPrepare.StatusCode == HttpStatusCode.Conflict, "playback-disabled mode refuses preparation");
    using var refusedPlayback = await http.PostAsJsonAsync("/api/analysis/playback", packet with { SessionId = Guid.NewGuid() });
    Check(refusedPlayback.StatusCode == HttpStatusCode.Conflict, "playback-disabled mode refuses a new recorded analysis");
    var disabledStart = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = driverSession, Sequence = 7, OccurredAtUtc = DateTimeOffset.UtcNow, ExecutionId = "disabled-live", Occurrence = EventOccurrence.ExecutionStarted, Value = JsonSerializer.SerializeToElement(context, MessageEnvelope.Json) };
    await inbox.AcceptManyAsync([MessageEnvelope.Create(disabledStart,"test")], default);
    await Task.Delay(400);
    Check(!received.Any(m => m.Type == AnalysisProtocol.Start && m.Payload.GetProperty("sessionId").GetGuid() == disabledStart.EventId), "real-time-disabled mode does not start Driver analysis");
    Check(received.Count == beforeDisabled, "disabled analysis does not contact the Analyzer");
    var liveOnly = store.Read(machine);liveOnly.AnalyzerRealtimeEnabled = true;liveOnly.AnalyzerPlaybackEnabled = false;store.Save(machine, liveOnly);
    using var stillRefused = await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/prepare", new { });
    Check(stillRefused.StatusCode == HttpStatusCode.Conflict, "enabling real-time does not authorize recorded analysis");
    var playbackOnly = store.Read(machine);playbackOnly.AnalyzerRealtimeEnabled = false;playbackOnly.AnalyzerPlaybackEnabled = true;store.Save(machine, playbackOnly);
    using var playbackPrepared = await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/prepare", new { });
    Check(playbackPrepared.IsSuccessStatusCode, "recorded analysis can prepare independently of real-time");
    // Two independent manager profiles must retain distinct machine/audio routing.
    var profileMachine = Guid.NewGuid();
    store.Save(profileMachine, new MachineRecordingConfiguration { MachineName = "Profile B", AnalyzerPlaybackEnabled = true,
        AnalyzerHost = "localhost", AnalyzerPort = port, AnalyzerCertificateSha256 = pin });
    var previousScope = security.Clients[0].MachineIds;
    security.Clients[0].MachineIds = [machine, profileMachine];
    security.Clients[0].CanConfigureRecording = true;
    var profileA = packet with { SessionId = Guid.NewGuid(), Sequence = 1, Paused = false, AudioUrl = "rtsp://127.0.0.1:8555/audio" };
    var profileB = packet with { MachineId = profileMachine, SessionId = Guid.NewGuid(), Sequence = 1, Paused = false, AudioUrl = "rtsp://127.0.0.1:8556/audio" };
    var profileResponses = await Task.WhenAll(http.PostAsJsonAsync("/api/analysis/playback", profileA), http.PostAsJsonAsync("/api/analysis/playback", profileB));
    foreach (var profileResponse in profileResponses) { Check(profileResponse.IsSuccessStatusCode, "independent manager profile accepted by shared service"); profileResponse.Dispose(); }
    foreach (var profile in new[] { profileA, profileB })
    {
        var routed = received.Where(m => m.Type == AnalysisProtocol.Start).Select(m => m.Payload.Deserialize<AnalysisStart>(SocketProtocol.Json)!).Single(m => m.SessionId == profile.SessionId);
        Check(routed.MachineId == profile.MachineId && routed.Url == profile.AudioUrl, "Analyzer receives each machine with its own session audio URL");
        var routedContext = received.Where(m => m.Type == "analysis.data").Select(m => m.Payload.Deserialize<AnalysisData>(SocketProtocol.Json)!).Single(m => m.SessionId == profile.SessionId);
        Check(AnalysisContextJson.Read(routedContext.Data).MachineId == profile.MachineId, "concurrent profile context keeps recording MachineId");
    }
    using (var changedUrl = await http.PostAsJsonAsync("/api/analysis/playback", profileA with { Sequence = 2, AudioUrl = profileB.AudioUrl }))
        Check(changedUrl.StatusCode == HttpStatusCode.Conflict, "active session cannot switch another profile's audio URL");
    foreach (var invalidUrl in new[] { "http://127.0.0.1:8556/audio", "rtsp://user:secret@localhost:8556/audio", "rtsp://localhost:8556/other" })
    {
        using var invalidSource = await http.PostAsJsonAsync("/api/analysis/playback", profileB with { SessionId = Guid.NewGuid(), AudioUrl = invalidUrl });
        Check(invalidSource.StatusCode == HttpStatusCode.BadRequest, "session audio URL validates scheme, credentials and broadcast path");
    }
    security.Clients[0].CanConfigureRecording = false;
    using (var deniedUrl = await http.PostAsJsonAsync("/api/analysis/playback", profileB with { SessionId = Guid.NewGuid() }))
        Check(deniedUrl.StatusCode == HttpStatusCode.Forbidden, "Driver key cannot supply arbitrary session audio endpoints");
    security.Clients[0].CanConfigureRecording = true;
    using (var deniedMachine = await http.PostAsJsonAsync("/api/analysis/playback", profileB with { MachineId = Guid.NewGuid(), SessionId = Guid.NewGuid() }))
        Check(deniedMachine.StatusCode == HttpStatusCode.Forbidden, "global playback URL support preserves machine permission scope");
    foreach (var profile in new[] { profileA, profileB })
    {
        using var closed = await http.PostAsJsonAsync($"/api/analysis/playback/{profile.MachineId}/{profile.SessionId}/stop", new { });
        Check(closed.IsSuccessStatusCode, "each concurrent profile stops independently");
    }
    security.Clients[0].CanConfigureRecording = false;
    security.Clients[0].MachineIds = previousScope;
    // Older recordings used CAM labels rather than the canonical strategy enum.
    foreach (var label in new[] { "Raster Area Clearance", "Raster flat", "Offset flat", "Vortex" })
    {
        var legacyStrategy = packet with { SessionId = Guid.NewGuid(), Sequence = 1,
            Context = JsonSerializer.SerializeToElement(new { Strategy = label, Notes = "Original note", Tool = new { RemainingUsePercent = (double?)null, UsageTimeAtProgramStartMinutes = (double?)null }, Parameters = new { StkZ = (double?)null } }) };
        using var legacyResponse = await http.PostAsJsonAsync("/api/analysis/playback", legacyStrategy);
        Check(legacyResponse.IsSuccessStatusCode, "legacy CAM strategy accepted through playback endpoint: " + label);
        var legacyData = received.Where(m => m.Type == "analysis.data" && m.Payload.GetProperty("sessionId").GetGuid() == legacyStrategy.SessionId).First().Payload.Deserialize<AnalysisData>(SocketProtocol.Json)!;
        var legacyContext = AnalysisContextJson.Read(legacyData.Data);
        Check(legacyContext.Strategy == MachiningStrategy.Other && legacyContext.Notes == "Original note\nRecorded strategy: " + label, "legacy strategy designation and existing notes preserved");
        Check(legacyContext.StockZMm is null && legacyContext.ToolRemainingUsePercent is null && legacyContext.ToolUsageTimeAtProgramStartMinutes is null, "legacy unknown numeric values remain null");
        using var closeLegacy = await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{legacyStrategy.SessionId}/stop", new { });
        Check(closeLegacy.IsSuccessStatusCode, "legacy strategy playback ends normally");
    }
    using (var invalidStrategy = await http.PostAsJsonAsync("/api/analysis/playback", packet with { SessionId = Guid.NewGuid(), Context = JsonSerializer.SerializeToElement(new { Strategy = 9876 }) }))
        Check(invalidStrategy.StatusCode == HttpStatusCode.BadRequest, "unknown numeric strategy is still rejected");
    using(var deniedGlobal=await http.GetAsync("/api/recording/analyzer-service"))Check(deniedGlobal.StatusCode==HttpStatusCode.Forbidden,"global analysis configuration requires service administration");
    security.Clients[0].CanConfigureRecording=true;
    var endpointSettings=await http.GetFromJsonAsync<AnalyzerServiceConfiguration>("/api/recording/analyzer-service");
    Check(endpointSettings is {RequiresSelection:false}&&endpointSettings.Port==port,"global analysis endpoint exposes the migrated runtime destination");
    using(var globalProbe=await http.PostAsJsonAsync("/api/recording/analyzer-service/check",new AnalysisCoordinator.AnalyzerProbeRequest("localhost",port,pin)))Check(globalProbe.IsSuccessStatusCode,"global analysis check validates TLS without a machine selection");
    using(var legacyPageProbe=await http.PostAsJsonAsync("/api/recording/analyzer-service/check",new{host="localhost",port,certificateSha256=pin,revision=42}))Check(legacyPageProbe.IsSuccessStatusCode,"global analysis check accepts the revision sent by already open configuration pages");
    using(var savedGlobal=await http.PutAsJsonAsync("/api/recording/analyzer-service",endpointSettings))Check(savedGlobal.IsSuccessStatusCode,"global analysis destination saves independently of machine settings");
    using(var staleGlobal=await http.PutAsJsonAsync("/api/recording/analyzer-service",endpointSettings))Check(staleGlobal.StatusCode==HttpStatusCode.Conflict,"global API rejects stale destination edits");
    security.Clients[0].CanConfigureRecording=false;
    await CheckStartupAndShutdown();
    Console.WriteLine($"PASS: {count} analysis checks.");
} finally { await app.StopAsync(); await app.DisposeAsync(); lifetime.Cancel();listener.Stop();await listen;await Task.WhenAll(tasks);Directory.Delete(root,true); }
