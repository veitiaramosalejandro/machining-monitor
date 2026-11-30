using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Driver.Client;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Persistence;
using MachiningMonitor.Service.Recording;
using Microsoft.AspNetCore.DataProtection;
using ControlDeviceSimulator;

var root=Path.Combine(Path.GetTempPath(),"control-device-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
Environment.SetEnvironmentVariable("MACHININGMONITOR_HOME",root);
Environment.SetEnvironmentVariable("CONTROLDEVICESIMULATOR_QUEUE_HOME",Path.Combine(root,"quality-queue"));
int checks=0;
if(args.Contains("--driver-profiles-only")){DriverProfileChecks.Run(root);return;}
if(args.Contains("--device-ui-only")){ControlDeviceUiChecks.Run(root);return;}
if(args.Contains("--service-credentials-only")){DeviceServiceCredentialChecks.Run(root);return;}
void Check(bool value,string message){if(!value)throw new Exception(message);checks++;Console.WriteLine("PASS "+message);}
async Task Until(Func<bool> ready,string label){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));try{while(!ready())await Task.Delay(50,timeout.Token);}catch(OperationCanceledException){throw new Exception("Timed out: "+label);}Check(true,label);}
if(args.Contains("--ui-values-only")){await DriverValueUiChecks.Run(root);Console.WriteLine("PASS: actual Driver form value controls.");return;}
if(args.Contains("--compatibility-only")){
    var original=new MachiningContext{MachineId=Guid.NewGuid(),ContextId=Guid.NewGuid(),DriverSessionId=Guid.NewGuid(),Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,ExecutionId="compatibility",ProgrammedFeedMmPerMin=1000,FeedOverridePercent=120};
    var old=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(original,MachiningContractJson.Options))!.AsObject();old["adjustedFeedMmPerMin"]=1200;old["adjustedSpindleRpm"]=3000;
    var restored=AnalysisContextJson.Read(JsonSerializer.SerializeToElement(old));
    Check(restored.FeedOverridePercent==120,"Historical context still reads while adjusted properties are commented out");
    foreach(var options in new[]{MachiningContractJson.Options,SocketProtocol.Json,MessageEnvelope.Json}){
        var compatContext=JsonSerializer.Deserialize<MachiningContext>(old.ToJsonString(),options)!;
        var json=JsonSerializer.SerializeToElement(compatContext,options);
        Check(!json.TryGetProperty("adjustedFeedMmPerMin",out _)&&!json.TryGetProperty("adjustedSpindleRpm",out _),"Suspended fields are read-only compatibility inputs and are never emitted");
    }
    old["unexpectedField"]=1;var denied=false;try{AnalysisContextJson.Read(JsonSerializer.SerializeToElement(old));}catch(ArgumentException){denied=true;}
    Check(denied,"Unrelated unknown context fields are still rejected");old.Remove("unexpectedField");
    var change=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=original.MachineId,DriverSessionId=original.DriverSessionId,Sequence=2,OccurredAtUtc=DateTimeOffset.UtcNow,ExecutionId=original.ExecutionId,Occurrence=EventOccurrence.ContextChanged,Value=JsonSerializer.SerializeToElement(new{adjustedFeedMmPerMin=1200,@operator="Legacy operator"})};
    Check(ContractValidator.Validate(change).Count==0&&ContextProjection.Advance(original,change)?.Operator=="Legacy operator","Old patches ignore suspended fields without discarding their other changes");
    Check(!MachiningMonitor.Core.MachiningContextReducer.AllowedPatchFields.Contains("adjustedFeedMmPerMin")&&!MachiningMonitor.Core.ContractOptions.ToJson()["contextFields"]!.AsArray().Any(p=>MachiningContextCompatibility.IsSuspended(p!["name"]!.ToString())),"Suspended properties disappear from editor choices");
    var legacyStart=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=original.MachineId,DriverSessionId=original.DriverSessionId,ContextId=original.ContextId,Sequence=1,OccurredAtUtc=original.OccurredAtUtc,ExecutionId=original.ExecutionId,Occurrence=EventOccurrence.ExecutionStarted,Value=JsonSerializer.SerializeToElement(old)};
    Check(ContractValidator.Validate(legacyStart).Count==0&&ContextProjection.Initial(legacyStart).FeedOverridePercent==120,"Old initial execution snapshots remain valid");
    Console.WriteLine($"PASS: {checks} suspended-field compatibility checks.");return;
}
int FreePort(){var l=new TcpListener(IPAddress.Loopback,0);l.Start();var p=((IPEndPoint)l.LocalEndpoint).Port;l.Stop();return p;}
using var rsa=RSA.Create(2048);
var request=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
var san=new SubjectAlternativeNameBuilder();san.AddDnsName("localhost");request.CertificateExtensions.Add(san.Build());request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
using var generated=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
using var cert=X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx),null,X509KeyStorageFlags.DefaultKeySet);
var pfx=Path.Combine(root,"tls.pfx");File.WriteAllBytes(pfx,generated.Export(X509ContentType.Pfx));var ca=Path.Combine(root,"ca.cer");File.WriteAllBytes(ca,cert.Export(X509ContentType.Cert));Environment.SetEnvironmentVariable("MACHININGMONITOR_TLS_CA",ca);
var analyzerListener=new TcpListener(IPAddress.Loopback,0);analyzerListener.Start();var analyzerPort=((IPEndPoint)analyzerListener.LocalEndpoint).Port;
var analyzerDirectories=new ConcurrentQueue<JsonElement>();var analyzed=new ConcurrentQueue<JsonElement>();using var life=new CancellationTokenSource();var peers=new ConcurrentBag<Task>();
var listenerTask=Task.Run(async()=>{try{while(!life.IsCancellationRequested){var socket=await analyzerListener.AcceptTcpClientAsync(life.Token);peers.Add(Task.Run(async()=>{using(socket)using(var stream=new SslStream(socket.GetStream())){try{await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=cert},life.Token);while(!life.IsCancellationRequested){var frame=await SocketProtocol.ReadAsync(stream,life.Token);if(frame.Type=="analysis.data")analyzed.Enqueue(frame.Payload.Clone());if(frame.Type=="analysis.machineList")analyzerDirectories.Enqueue(frame.Payload.Clone());await SocketProtocol.WriteAsync(stream,SocketMessage.Create(AnalysisProtocol.Accepted,frame.RequestId,frame.Type=="analysis.ping"?(object)new{state="ready",capabilities=new[]{"machineList"}}:new{state="accepted"}),life.Token);}}catch(Exception e)when(e is IOException or OperationCanceledException){}}}));}}catch(OperationCanceledException){}});
var socketPort=FreePort();var adminKey=new string('a',64);var owner="test-admin";
var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.Configure<IngestionOptions>(o=>o.DataDirectory=Path.Combine(root,"data"));
builder.Services.Configure<SecurityOptions>(o=>o.Clients=[new ApiClient{Name=owner,KeySha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(adminKey))),CanConfigureRecording=true}]);
builder.Services.Configure<RecordingOptions>(_=>{});
builder.Services.Configure<DriverSocketOptions>(o=>{o.Enabled=true;o.ListenAddress="127.0.0.1";o.Port=socketPort;o.CertificatePath=pfx;});
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root,"keys")));
builder.Services.AddSingleton<LocalInbox>();builder.Services.AddSingleton<RecordingJournal>();builder.Services.AddSingleton<RecordingConfigurationStore>();builder.Services.AddSingleton<WebAdministration>();builder.Services.AddSingleton<IngestionService>();
builder.Services.AddSingleton<DriverSocketServer>();builder.Services.AddHostedService(p=>p.GetRequiredService<DriverSocketServer>());
builder.Services.AddSingleton<AnalysisCoordinator>();builder.Services.AddHostedService(p=>p.GetRequiredService<AnalysisCoordinator>());builder.Services.AddHostedService<RecordingWorker>();
await using var app=builder.Build();app.Use((context,next)=>ApiSecurity.AuthenticateAsync(context,next,new SecurityOptions(),true,app.Services.GetRequiredService<WebAdministration>()));WebAdministration.Map(app);DriverSocketServer.Map(app);
// The fixture hosts HTTP locally; emulate the trusted HTTPS boundary for playback endpoint checks.
app.Use((context,next)=>{context.Request.Scheme="https";return next();});AnalysisCoordinator.Map(app);
var missingFolderOnly=args.Contains("--missing-folder-only");
var recoveryJournal=app.Services.GetRequiredService<RecordingJournal>();
var absentFolder=Path.Combine(root,"deleted-recording");
var recoveryMachine=Guid.NewGuid();
var recoveryStart=DateTimeOffset.UtcNow.AddMinutes(-1);
if(missingFolderOnly) {
    recoveryJournal.Save(new ExecutionRecording{MachineId=recoveryMachine,ExecutionId="missing",State="recording",Folder=absentFolder,DriverStartedAtUtc=recoveryStart,DurationSeconds=42,CaptureEndedAtUtc=recoveryStart.AddSeconds(42)});
    var presentFolder=Path.Combine(root,"remaining-recording");Directory.CreateDirectory(presentFolder);
    recoveryJournal.Save(new ExecutionRecording{MachineId=recoveryMachine,ExecutionId="present",State="starting",Folder=presentFolder,DriverStartedAtUtc=recoveryStart});
}
await app.StartAsync();
if(missingFolderOnly) {
    await Until(()=>recoveryJournal.Find(recoveryMachine,"missing")?.State=="interrupted"&&recoveryJournal.Find(recoveryMachine,"present")?.State=="interrupted","Service starts and recovers other records despite a missing recording folder");
    var missing=recoveryJournal.Find(recoveryMachine,"missing")!;
    Check(missing.DurationSeconds==42&&missing.CaptureEndedAtUtc==recoveryStart.AddSeconds(42),"Missing-folder recovery preserves recorded duration and timestamps");
    Check(missing.Detail!.Contains("pasta"),"History explains why file recovery was skipped");
    Check(RecordingArtifacts.Duration(absentFolder)==0&&!RecordingArtifacts.HasRecordedVideo(absentFolder)&&RecordingArtifacts.Files(absentFolder,"*").Length==0,"Missing-folder inspection returns no media without enumerating files");
    RecordingArtifacts.Write(missing,new MachineRecordingConfiguration(),recoveryJournal);
    RecordingArtifacts.Diagnostics(absentFolder,new MachineRecordingConfiguration());
    Check(!Directory.Exists(absentFolder),"Recovery and artifact export never recreate a deleted recording folder");
    await app.StopAsync();life.Cancel();analyzerListener.Stop();await listenerTask;await Task.WhenAll(peers);
    Console.WriteLine($"PASS: {checks} missing-folder checks.");return;
}
using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};http.DefaultRequestHeaders.Add("X-Api-Key",adminKey);
var added=await http.PostAsJsonAsync("/api/recording/machines",new{machineName="Quality test CNC"});added.EnsureSuccessStatusCode();var machineJson=await added.Content.ReadFromJsonAsync<JsonElement>();var machine=machineJson.GetProperty("machineId").GetGuid();var driverKey=machineJson.GetProperty("driverKey").GetString()!;
var qualityResponse=await http.GetFromJsonAsync<JsonElement>("/api/recording/quality-key/"+machine);var qualityKey=qualityResponse.GetProperty("qualityKey").GetString()!;Check(qualityKey!=driverKey,"Independent recoverable machine keys");
var admin=app.Services.GetRequiredService<WebAdministration>();Check(!admin.Clients().Single(c=>c.DeviceRole=="Quality").CanConfigureRecording,"Classification grant cannot configure service");
var store=app.Services.GetRequiredService<RecordingConfigurationStore>();var config=store.Read(machine);config.Enabled=false;config.AnalyzerRealtimeEnabled=true;config.AnalyzerHost="localhost";config.AnalyzerPort=analyzerPort;config.AnalyzerCertificateSha256=Convert.ToHexString(SHA256.HashData(cert.RawData));config.AudioSourceType="RTSP";config.AudioRtspUrl="rtsp://localhost/test";store.Save(machine,config);
// Configure the shared destination independently from per-machine delivery modes.
var globalAnalyzer=store.ReadAnalyzerService();globalAnalyzer.Host="localhost";globalAnalyzer.Port=analyzerPort;globalAnalyzer.CertificateSha256=Convert.ToHexString(SHA256.HashData(cert.RawData));store.SaveAnalyzerService(globalAnalyzer);
var journalForHistory=app.Services.GetRequiredService<RecordingJournal>();
var past=new MachiningContext{MachineId=machine,DriverSessionId=Guid.NewGuid(),ContextId=Guid.NewGuid(),Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow.AddHours(-1),ExecutionId="past-completed",MachineState=MachineState.Idle};
journalForHistory.SaveContext(past);journalForHistory.Save(new ExecutionRecording{MachineId=machine,ExecutionId=past.ExecutionId,DriverSessionId=past.DriverSessionId,DriverStartedAtUtc=past.OccurredAtUtc,DriverEndedAtUtc=past.OccurredAtUtc.AddMinutes(1),State="completed"});
// An old run with recording disabled has no capture for startup recovery to interrupt.
var stale=AnalysisContextJson.Read(AnalysisContextJson.Write(past));stale.ContextId=Guid.NewGuid();stale.ExecutionId="old-run-without-end";stale.MachineState=MachineState.Running;stale.OccurredAtUtc=DateTimeOffset.UtcNow.AddMinutes(-5);
journalForHistory.SaveContext(stale);journalForHistory.Save(new ExecutionRecording{MachineId=machine,ExecutionId=stale.ExecutionId,DriverSessionId=stale.DriverSessionId,DriverStartedAtUtc=stale.OccurredAtUtc,State="disabled"});
var staleQualityGrant=admin.Clients().Single(c=>c.DeviceRole=="Quality");
var staleClassification=new MachiningEvent{MachineId=machine,EventId=Guid.NewGuid(),DriverSessionId=Guid.NewGuid(),ExecutionId=stale.ExecutionId,Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,Occurrence=EventOccurrence.QualityClassificationChanged,Value=JsonSerializer.SerializeToElement((int)QualityClassification.Excellent)};
Check((await app.Services.GetRequiredService<IngestionService>().ReceiveAsync(staleClassification,staleQualityGrant,default)).Code==409,"Unfinished historical execution cannot receive a new classification before a fresh Driver start");
var live=new ConcurrentQueue<JsonElement>();
MachiningEvent[] DeviceEvents()=>live.Where(p=>p.TryGetProperty("kind",out var kind)&&kind.GetString()=="event"&&p.TryGetProperty("event",out _)).Select(p=>p.GetProperty("event").Deserialize<MachiningEvent>(MachiningContractJson.Options)!).ToArray();
await using var driver=new PersistentDriverClient(new DriverClientOptions{Host="localhost",Port=socketPort,MachineId=machine,QueueDirectory=Path.Combine(root,"driver-queue"),ApiKeyProvider=_=>ValueTask.FromResult(driverKey),TrustedCaCertificatePath=ca,RevocationMode=X509RevocationMode.NoCheck});driver.Start();
using var device=new ControlDeviceSession("tls://localhost:"+socketPort,machine,qualityKey);device.ServiceDataReceived+=p=>live.Enqueue(p);device.Start();
var server=app.Services.GetRequiredService<DriverSocketServer>();
await using var servicePeer = new DeviceServicePeer();
await servicePeer.Connect(socketPort, qualityKey, cert);
int MachineListCount()=>servicePeer.Data.Count(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList");
await Until(()=>MachineListCount()==1,"Device service receives one machineList immediately after authentication, before any execution");
Check(!device.CanClassify,"Initial machineList does not enable classification before a Driver execution");
var probeListCount=MachineListCount();
Check(await server.ProbeAsync(Guid.Empty,"Quality",default),"One machine-independent TLS connection answers the global service probe");
using(var globalProbe=await http.PostAsJsonAsync("/api/recording/device-service/check",new{})){
    globalProbe.EnsureSuccessStatusCode();Check((await globalProbe.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("connected").GetBoolean(),"Global probe endpoint does not require a selected machine");
}
await Task.Delay(1500);Check(MachineListCount()==probeListCount,"Global connection verification does not resend an unchanged machineList");
await Until(()=>analyzerDirectories.Any(p=>p.GetProperty("machines").EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==machine)),"Analyzer startup menu receives the configured machine directory without starting any Driver execution");
var secondAdded=await http.PostAsJsonAsync("/api/recording/machines",new{machineName="Second CNC"});secondAdded.EnsureSuccessStatusCode();var secondJson=await secondAdded.Content.ReadFromJsonAsync<JsonElement>();var secondMachine=secondJson.GetProperty("machineId").GetGuid();
await Until(()=>MachineListCount()==probeListCount+1,"Adding a machine updates machineList without an execution");
Check(servicePeer.Data.Last(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList").GetProperty("machines").GetArrayLength()==2,"Added machine is present in the updated directory");
var globalKeyResponse=await http.GetFromJsonAsync<JsonElement>("/api/recording/device-service/key");Check(globalKeyResponse.GetProperty("qualityKey").GetString()==qualityKey,"Adding another machine preserves the single global key");
// Exercise membership and identity changes while the global service stays connected.
var temporaryAdded=await http.PostAsJsonAsync("/api/recording/machines",new{machineName="Temporary CNC"});temporaryAdded.EnsureSuccessStatusCode();var temporaryMachine=(await temporaryAdded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("machineId").GetGuid();
JsonElement LatestMachineList()=>servicePeer.Data.Last(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList").GetProperty("machines");
await Until(()=>LatestMachineList().GetArrayLength()==3,"New membership is delivered with no program start");
var replacementId=Guid.NewGuid();
using(var changedId=await http.PutAsJsonAsync("/api/recording/machines/"+temporaryMachine+"/identity",new{machineId=replacementId}))changedId.EnsureSuccessStatusCode();
await Until(()=>LatestMachineList().EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==replacementId)&&!LatestMachineList().EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==temporaryMachine),"MachineId change replaces the old identity in the delivered list without reconnecting");
var temporaryConfig=store.Read(replacementId);temporaryConfig.MachineName="Renamed temporary CNC";store.Save(replacementId,temporaryConfig);
await Until(()=>LatestMachineList().EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==replacementId&&m.GetProperty("machineName").GetString()=="Renamed temporary CNC"),"Machine name change is delivered without an execution");
using(var credentials=await http.PutAsJsonAsync("/api/recording/access/credentials",new{username="fixture-admin",password="Fixture-Only-160"}))credentials.EnsureSuccessStatusCode();
using(var deleted=await http.PostAsJsonAsync("/api/recording/remove-machine/"+replacementId,new{confirm=true,password="Fixture-Only-160"}))deleted.EnsureSuccessStatusCode();
await Until(()=>LatestMachineList().GetArrayLength()==2&&!LatestMachineList().EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==replacementId),"Deleting a machine updates the list without an execution");
var unchangedDirectoryCount=MachineListCount();
temporaryConfig=store.Read(secondMachine);temporaryConfig.ControlDevicePlaybackEnabled=!temporaryConfig.ControlDevicePlaybackEnabled;store.Save(secondMachine,temporaryConfig);
await Task.Delay(1500);Check(MachineListCount()==unchangedDirectoryCount,"Saving unrelated recording preferences does not resend machineList");
var secondConfig=store.Read(secondMachine);secondConfig.Enabled=false;secondConfig.ControlDeviceRealtimeEnabled=false;secondConfig.ControlDevicePlaybackEnabled=true;store.Save(secondMachine,secondConfig);
var testData=JsonSerializer.SerializeToElement(new{kind="multi-machine-check",machineId=secondMachine});
Check(server.SendControlDeviceData(secondMachine,testData)==0,"Second machine realtime switch is independent");
Check(server.SendControlDeviceData(secondMachine,testData,true)==1,"Second machine playback uses the same global TLS connection");
await Until(()=>servicePeer.Data.Any(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="multi-machine-check"),"Global connection receives the second machine identity");
Check((await servicePeer.Call("subscribe",new{executionId="missing"})).Type=="error","Global connection rejects ambiguous machine-scoped subscriptions");
var secondContext=new MachiningContext{MachineId=secondMachine,MachineName="Second CNC",DriverSessionId=Guid.NewGuid(),ContextId=Guid.NewGuid(),ExecutionId="second-execution",Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,ProgramName="SECOND.NC",MachineState=MachineState.Running};
var secondStart=new MachiningEvent{MachineId=secondMachine,EventId=Guid.NewGuid(),ContextId=secondContext.ContextId,DriverSessionId=secondContext.DriverSessionId,ExecutionId=secondContext.ExecutionId,Sequence=1,OccurredAtUtc=secondContext.OccurredAtUtc,Occurrence=EventOccurrence.ExecutionStarted,Value=AnalysisContextJson.Write(secondContext)};
var secondDriverGrant=admin.Clients().Single(c=>c.KeySha256==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secondJson.GetProperty("driverKey").GetString()!))));
var secondResult=await app.Services.GetRequiredService<IngestionService>().ReceiveAsync(secondStart,secondDriverGrant,default);Check(secondResult.Code==202,"Second machine starts independently");
await Until(()=>app.Services.GetRequiredService<RecordingJournal>().LatestContext(secondMachine,DateTimeOffset.UtcNow) is not null,"Second machine context is committed");
var restartedIngestion=new IngestionService(app.Services.GetRequiredService<LocalInbox>(),app.Services.GetRequiredService<RecordingJournal>());
var replayedStart=await restartedIngestion.ReceiveAsync(secondStart,secondDriverGrant,default);
Check(replayedStart.Receipt?.Duplicate==true&&!restartedIngestion.IsExecutionActive(secondContext),"Replaying a previously accepted start after service restart does not reactivate its execution");
Check(app.Services.GetRequiredService<IngestionService>().IsExecutionActive(secondContext),"A genuinely accepted current Driver start remains active independently of recording enablement");
var secondClassification=new MachiningEvent{MachineId=secondMachine,EventId=Guid.NewGuid(),DriverSessionId=Guid.NewGuid(),ExecutionId=secondContext.ExecutionId,Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,Occurrence=EventOccurrence.QualityClassificationChanged,Value=JsonSerializer.SerializeToElement((int)QualityClassification.Excellent)};
Check((await servicePeer.Call("event",secondClassification)).Type=="receipt","Single global connection submits classification for the second machine");
secondClassification.MachineId=Guid.NewGuid();secondClassification.EventId=Guid.NewGuid();Check((await servicePeer.Call("event",secondClassification)).Type=="error","Global connection rejects unregistered machine identities");
secondConfig=store.Read(secondMachine);secondConfig.ControlDeviceRealtimeEnabled=true;store.Save(secondMachine,secondConfig);
await Until(()=>servicePeer.Data.Any(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="context"&&p.TryGetProperty("context",out var ctx)&&ctx.GetProperty("machineId").GetGuid()==secondMachine),"Global connection forwards the second machine current context when realtime is enabled");
await Until(()=>admin.Clients().Any(c=>c.DeviceRole=="Quality"),"Classification role registered");
using var probeDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
while(!await server.ProbeAsync(machine,"Driver",probeDeadline.Token))await Task.Delay(50,probeDeadline.Token);
while(!await server.ProbeAsync(machine,"Quality",probeDeadline.Token))await Task.Delay(50,probeDeadline.Token);
Check(true,"Both devices answer service-originated probes before any execution");
Check(!await server.ProbeAsync(Guid.NewGuid(),"Quality",probeDeadline.Token),"Disconnected device is not reported connected");
var otherAdmin=new HttpClient{BaseAddress=http.BaseAddress};otherAdmin.DefaultRequestHeaders.Add("X-Api-Key",qualityKey);using(var denied=await otherAdmin.PostAsJsonAsync($"/api/recording/device-check/{machine}/Driver",new{}))Check(denied.StatusCode==HttpStatusCode.Forbidden,"Device key cannot probe or administer other devices");otherAdmin.Dispose();
await Task.Delay(1500);Check(!live.Any(p=>p.TryGetProperty("context",out _))&&!device.CanClassify,"Device waits for execution start instead of receiving a completed historical context");
Check(!servicePeer.Data.Any(p=>p.TryGetProperty("context",out var c)&&c.GetProperty("machineId").GetGuid()==machine),"Global device service does not receive an unfinished historical Running context before a fresh Driver start");
var listsBefore=MachineListCount();
Environment.SetEnvironmentVariable("CONTROLDEVICESIMULATOR_QUEUE_HOME",Path.Combine(root,"global-simulator-queue"));
using var globalSimulator=new ControlDeviceSession("tls://localhost:"+socketPort,qualityKey);
var globalSimulatorFrames=new ConcurrentQueue<JsonElement>();globalSimulator.ServiceDataReceived+=globalSimulatorFrames.Enqueue;globalSimulator.Start();
await Until(()=>globalSimulator.Machines.Length==2,"Global simulator authenticates without a machine and receives selectable names and IDs");
Check(globalSimulator.SelectedMachineId==Guid.Empty&&!globalSimulator.CanClassify,"Global simulator requires a machine selection before classification");
await Until(()=>globalSimulatorFrames.Any(p=>p.TryGetProperty("context",out var c)&&c.GetProperty("machineId").GetGuid()==secondMachine),"Global simulator caches production contexts before machine selection");
globalSimulator.SelectMachine(secondMachine);Check(globalSimulator.CanClassify,"Selecting an active machine uses its received cached context");
var globalReceipt=await globalSimulator.ClassifyAsync(QualityClassification.Good,"Global simulator selected second machine");
Check(app.Services.GetRequiredService<LocalInbox>().Find(globalReceipt.MessageId)!.Message.MachineId==secondMachine,"Global simulator classification carries the selected machine identity");
var globalListReceipts=globalSimulatorFrames.Count(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList");
globalSimulator.SelectMachine(machine);Check(!globalSimulator.CanClassify,"Switching to a machine without a current execution clears classification readiness");
await Task.Delay(1200);Check(globalSimulatorFrames.Count(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList")==globalListReceipts,"Machine selection does not reconnect the global transport or request another directory");
var invalidSelectionRejected=false;try{globalSimulator.SelectMachine(Guid.NewGuid());}catch(ArgumentException){invalidSelectionRejected=true;}Check(invalidSelectionRejected,"Global simulator rejects identities absent from its received directory");
using var anotherGlobalSimulator=new ControlDeviceSession("tls://localhost:"+socketPort,qualityKey);anotherGlobalSimulator.Start();
await Until(()=>anotherGlobalSimulator.Machines.Length==2,"A second global simulator opens concurrently in the same queue home with an independent durable slot");
anotherGlobalSimulator.SelectMachine(secondMachine);
await Until(()=>anotherGlobalSimulator.CanClassify,"Second instance selects a different active machine independently");
Check(globalSimulator.SelectedMachineId==machine&&!globalSimulator.CanClassify,"Selecting a machine in another instance does not change the first instance selection or readiness");
var source=Guid.NewGuid();var execution=Guid.NewGuid().ToString("N");var at=DateTimeOffset.UtcNow;
var context=new MachiningContext{MachineId=machine,MachineName="Quality test CNC",DriverSessionId=source,ContextId=Guid.NewGuid(),ExecutionId=execution,Sequence=1,OccurredAtUtc=at,ProgramName="PART.NC",MachineState=MachineState.Running,MachineActivity=MachineActivity.Machining,Operator="Steel",QualityClassification=QualityClassification.Unclassified};
var start=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=source,Sequence=1,OccurredAtUtc=at,ExecutionId=execution,ContextId=context.ContextId,ProgramName=context.ProgramName,Occurrence=EventOccurrence.ExecutionStarted,Value=AnalysisContextJson.Write(context)};
using var delivery=new CancellationTokenSource(TimeSpan.FromSeconds(60));await driver.WaitForDeliveryAsync(driver.EnqueueEvent(start),delivery.Token);
await Until(()=>device.CanClassify,"Device receives active context without starting its own CNC execution");
await Until(()=>servicePeer.Data.Any(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="context"&&p.TryGetProperty("context",out var ctx)&&ctx.GetProperty("machineId").GetGuid()==machine),"Same global connection also receives the first machine context");
var initialServiceContext=servicePeer.Data.First(p=>p.TryGetProperty("context",out var c)&&c.GetProperty("machineId").GetGuid()==machine);
Check(MachineListCount()==listsBefore,"Starting a program does not resend machineList");
var initialMachineList=servicePeer.Data.Last(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList");var machineDirectory=initialMachineList.GetProperty("machines");
Check(!initialServiceContext.TryGetProperty("machines",out _),"Initial context no longer embeds the machine directory");
Check(machineDirectory.GetArrayLength()==2&&machineDirectory.EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==machine&&m.GetProperty("machineName").GetString()=="Quality test CNC")&&machineDirectory.EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==secondMachine&&m.GetProperty("machineName").GetString()=="Second CNC"),"Directory contains current names and MachineIds for both configured machines");
var directoryLog=new DeviceServiceLog();var directoryLines=directoryLog.Receive(initialMachineList);
Check(directoryLines.SequenceEqual(new[]{"[Máquinas] Lista de máquinas recebida."}),"Simulator emits exactly one receipt line without machine names, identities or list contents");
Check(new DeviceServiceLog().Receive(JsonSerializer.SerializeToElement(new{kind="machineList",machines=Array.Empty<object>()})).SequenceEqual(new[]{"[Máquinas] Lista de máquinas recebida."}),"Simulator distinguishes an explicitly received empty directory from no directory");
Check(new DeviceServiceLog().Receive(JsonSerializer.SerializeToElement(new{kind="machineList",machines="invalid"})).SequenceEqual(new[]{"[Máquinas] Lista recebida inválida."}),"Malformed directories are diagnosed without crashing reception");
Check(machineDirectory.EnumerateArray().All(m=>m.EnumerateObject().Count()==2),"Directory contains only machine identities and names");
Check(live.Last(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList").GetProperty("machines").GetArrayLength()==2,"Machine-bound device connections also receive their authorized standalone directory");
await Until(()=>DeviceEvents().Count(e=>e.DriverSessionId==source)==3,"Service forwards start and both status events to the device");
Check(DeviceEvents().Where(e=>e.DriverSessionId==source).Select(e=>e.Sequence).SequenceEqual(new long[]{1,2,3}),"Forwarded events preserve Driver identities and order");
Environment.SetEnvironmentVariable("CONTROLDEVICESIMULATOR_QUEUE_HOME",Path.Combine(root,"late-device-queue"));
using(var lateDevice=new ControlDeviceSession("tls://localhost:"+socketPort,machine,qualityKey)){
    var lateEvents=new ConcurrentQueue<JsonElement>();lateDevice.ServiceDataReceived+=lateEvents.Enqueue;
    lateDevice.Start();await Until(()=>lateDevice.CanClassify,"A device joining an already running execution receives its current context");
    var lateFrames=lateEvents.ToArray();var lateContextIndex=Array.FindIndex(lateFrames,p=>p.TryGetProperty("context",out _));
    Check(lateFrames[0].GetProperty("kind").GetString()=="machineList"&&lateFrames[0].GetProperty("machines").GetArrayLength()==2&&lateFrames.Count(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList")==1,"Late connections receive one machineList on authentication and no extra list for the active program");
    Check(!lateEvents.Any(p=>p.TryGetProperty("event",out _)),"New connections receive current context without replaying historical Driver events");
}
await Until(()=>globalSimulator.CanClassify,"Selected first machine becomes ready only after its own Driver execution starts");
var firstGlobalReceipt=await globalSimulator.ClassifyAsync(QualityClassification.Acceptable,"Global simulator selected first machine");
Check(app.Services.GetRequiredService<LocalInbox>().Find(firstGlobalReceipt.MessageId)!.Message.MachineId==machine,"One global simulator connection classifies two different selected machines");
var receipt=await device.ClassifyAsync(QualityClassification.Excellent,"Operator classified the cut");Check(receipt.MessageId!=Guid.Empty,"Classification accepted durably with device key");Check(device.LastDeliveredClassification==QualityClassification.Excellent,"Classification log uses the actual accepted classification, including its enum number/name");
var journal=app.Services.GetRequiredService<RecordingJournal>();
await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow)?.QualityClassification==QualityClassification.Excellent,"Recording context updated from independent device session");
await Until(()=>analyzed.Any(p=>p.GetProperty("data").GetProperty("qualityClassification").GetInt32()==(int)QualityClassification.Excellent),"Analyzer receives updated complete context");
await Until(()=>live.Any(p=>p.TryGetProperty("data",out var mirrored)&&mirrored.GetProperty("qualityClassification").GetInt32()==(int)QualityClassification.Excellent),"Device receives the same analysis context envelope as Analyzer");
await Until(()=>servicePeer.Data.Any(p=>p.TryGetProperty("context",out var c)&&c.GetProperty("machineId").GetGuid()==machine&&c.GetProperty("qualityClassification").GetInt32()==(int)QualityClassification.Excellent),"Global connection receives an ordinary production context update");
Check(!directoryLog.Receive(servicePeer.Data.Last(p=>p.TryGetProperty("context",out var c)&&c.GetProperty("machineId").GetGuid()==machine)).Any(line=>line.StartsWith("[Máquinas]",StringComparison.Ordinal)),"Ordinary context updates do not falsely log another directory receipt");
Check(!servicePeer.Data.Last(p=>p.TryGetProperty("context",out var c)&&c.GetProperty("machineId").GetGuid()==machine).TryGetProperty("machines",out _),"Ordinary context updates do not repeat the initial machine directory");
await Until(()=>analyzerDirectories.Any(p=>p.GetProperty("machines").EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==machine)&&p.GetProperty("machines").EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==secondMachine)),"Analyzer capability negotiation delivers the complete configured machine list over TLS");
Check(analyzerDirectories.All(p=>p.GetProperty("machines").EnumerateArray().All(m=>m.EnumerateObject().Count()==2)),"Analyzer machine menu receives identities and names without credentials");
var latest=journal.LatestContext(machine,DateTimeOffset.UtcNow)!;Check(latest.DriverSessionId==source&&latest.Operator=="Steel"&&latest.ProgramName=="PART.NC","Device classification preserves CNC session and machining fields");
var ingestion=app.Services.GetRequiredService<IngestionService>();var qualityGrant=admin.Clients().Single(c=>c.DeviceRole=="Quality");var driverGrant=admin.Clients().Single(c=>c.KeySha256==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(driverKey))));
Check((await ingestion.ReceiveAsync(context,qualityGrant,default)).Code==403,"Device cannot submit full contexts");
var qualityEvent=JsonSerializer.Deserialize<MachiningEvent>(app.Services.GetRequiredService<LocalInbox>().Find(receipt.MessageId)!.Message.Payload,SocketProtocol.Json)!;
Check((await ingestion.ReceiveAsync(qualityEvent,driverGrant,default)).Code==403,"Driver cannot submit quality classifications");
Check((await ingestion.ReceiveAsync(qualityEvent,qualityGrant,default)).Receipt?.Duplicate==true,"Quality retry is idempotent");
var foreign=JsonSerializer.Deserialize<MachiningEvent>(JsonSerializer.Serialize(qualityEvent,SocketProtocol.Json),SocketProtocol.Json)!;foreign.EventId=Guid.NewGuid();foreign.MachineId=Guid.NewGuid();Check((await ingestion.ReceiveAsync(foreign,qualityGrant,default)).Code is 403 or 409,"Device cannot classify another machine");
var end=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=source,Sequence=driver.AllocateSequence(source),OccurredAtUtc=DateTimeOffset.UtcNow,ExecutionId=execution,ContextId=context.ContextId,Occurrence=EventOccurrence.ExecutionCompleted};await driver.WaitForDeliveryAsync(driver.EnqueueEvent(end),delivery.Token);
await Until(()=>journal.Find(machine,execution)?.DriverEndedAtUtc is not null,"CNC completion processed independently of device session");
Check(!ingestion.IsExecutionActive(context),"Accepted Driver completion clears the current active execution");
qualityEvent.EventId=Guid.NewGuid();qualityEvent.Sequence++;qualityEvent.OccurredAtUtc=DateTimeOffset.UtcNow;Check((await ingestion.ReceiveAsync(qualityEvent,qualityGrant,default)).Code==409,"Classification rejected after execution completion");
// Forwarding is service-owned and independent of Analyzer enablement or context changes.
config=store.Read(machine);config.AnalyzerRealtimeEnabled=false;store.Save(machine,config);
secondConfig=store.Read(secondMachine);secondConfig.MachineName="Second CNC renamed";store.Save(secondMachine,secondConfig);
await Until(()=>servicePeer.Data.Last(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="machineList").GetProperty("machines").EnumerateArray().Any(m=>m.GetProperty("machineId").GetGuid()==secondMachine&&m.GetProperty("machineName").GetString()=="Second CNC renamed"),"Renaming a machine sends machineList without starting another program");
var listsBeforeNextProgram=MachineListCount();
var offlineSource=Guid.NewGuid();var offlineExecution=Guid.NewGuid().ToString("N");
var offlineContext=AnalysisContextJson.Read(AnalysisContextJson.Write(context));offlineContext.DriverSessionId=offlineSource;offlineContext.ExecutionId=offlineExecution;offlineContext.ContextId=Guid.NewGuid();offlineContext.OccurredAtUtc=DateTimeOffset.UtcNow;
var offlineStart=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=offlineSource,ExecutionId=offlineExecution,Sequence=1,OccurredAtUtc=offlineContext.OccurredAtUtc,Occurrence=EventOccurrence.ExecutionStarted,Value=AnalysisContextJson.Write(offlineContext)};
await driver.WaitForDeliveryAsync(driver.EnqueueEvent(offlineStart),delivery.Token);
var unchanged=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=offlineSource,ExecutionId=offlineExecution,Sequence=driver.AllocateSequence(offlineSource),OccurredAtUtc=DateTimeOffset.UtcNow,Occurrence=EventOccurrence.FeedAdjusted,Value=JsonSerializer.SerializeToElement(100)};
await driver.WaitForDeliveryAsync(driver.EnqueueEvent(unchanged),delivery.Token);
await Until(()=>DeviceEvents().Any(e=>e.EventId==unchanged.EventId),"Service forwards events even without a context change or enabled Analyzer");
await Until(()=>servicePeer.Data.Any(p=>p.TryGetProperty("context",out var c)&&c.GetProperty("machineId").GetGuid()==machine&&c.GetProperty("executionId").GetString()==offlineExecution),"New execution receives a new initial production context");
Check(MachineListCount()==listsBeforeNextProgram,"Another program start does not resend the unchanged directory");
Check((await ingestion.ReceiveAsync(unchanged,driverGrant,default)).Receipt?.Duplicate==true,"Driver retry uses the existing committed event");
var otherMachine=Guid.NewGuid();var foreignDriverEvent=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=otherMachine,DriverSessionId=Guid.NewGuid(),ExecutionId="other-machine",Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,Occurrence=EventOccurrence.AlarmRaised};
Check((await ingestion.ReceiveAsync(foreignDriverEvent,new ApiClient{Name="other-driver",MachineIds=[otherMachine]},default)).Code==202,"Other-machine event is accepted independently");
var offlineEnd=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=offlineSource,ExecutionId=offlineExecution,Sequence=driver.AllocateSequence(offlineSource),OccurredAtUtc=DateTimeOffset.UtcNow,Occurrence=EventOccurrence.ExecutionCompleted};
await driver.WaitForDeliveryAsync(driver.EnqueueEvent(offlineEnd),delivery.Token);
await Until(()=>DeviceEvents().Count(e=>e.DriverSessionId==offlineSource)==7,"Device receives the complete event stream through final Idle events");
Check(DeviceEvents().Count(e=>e.EventId==unchanged.EventId)==1,"A duplicate Driver retry is not forwarded twice");
Check(DeviceEvents().All(e=>e.MachineId==machine&&e.Occurrence!=EventOccurrence.QualityClassificationChanged),"Device event stream excludes other machines and its own quality events");
Check(!analyzed.Any(p=>p.GetProperty("data").GetProperty("executionId").GetString()==offlineExecution),"Forwarding Driver events does not enable or depend on Analyzer analysis");
config=store.Read(machine);config.ControlDeviceRealtimeEnabled=false;config.ControlDevicePlaybackEnabled=true;store.Save(machine,config);
await Task.Delay(1500);
// Re-enable delivery against a genuinely active execution, not the completed
// offline execution above. A completed journal row must never establish a new context.
var suppressedSource=Guid.NewGuid();var suppressedExecution=Guid.NewGuid().ToString("N");
var suppressedContext=AnalysisContextJson.Read(AnalysisContextJson.Write(context));suppressedContext.DriverSessionId=suppressedSource;suppressedContext.ExecutionId=suppressedExecution;suppressedContext.ContextId=Guid.NewGuid();suppressedContext.Sequence=1;suppressedContext.OccurredAtUtc=DateTimeOffset.UtcNow;
var suppressedStart=new MachiningEvent{MachineId=machine,EventId=Guid.NewGuid(),ContextId=suppressedContext.ContextId,DriverSessionId=suppressedSource,ExecutionId=suppressedExecution,Sequence=1,OccurredAtUtc=suppressedContext.OccurredAtUtc,Occurrence=EventOccurrence.ExecutionStarted,Value=AnalysisContextJson.Write(suppressedContext)};
await driver.WaitForDeliveryAsync(driver.EnqueueEvent(suppressedStart),delivery.Token);
var suppressed=JsonSerializer.Deserialize<MachiningEvent>(JsonSerializer.Serialize(unchanged,SocketProtocol.Json),SocketProtocol.Json)!;
suppressed.DriverSessionId=suppressedSource;suppressed.ExecutionId=suppressedExecution;suppressed.ContextId=suppressedContext.ContextId;suppressed.EventId=Guid.NewGuid();suppressed.Sequence=driver.AllocateSequence(suppressedSource);suppressed.OccurredAtUtc=DateTimeOffset.UtcNow;suppressed.Value=JsonSerializer.SerializeToElement(127);
await driver.WaitForDeliveryAsync(driver.EnqueueEvent(suppressed),delivery.Token);
await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,suppressedExecution)?.FeedOverridePercent==127,"Service still processes Driver events while control-device live delivery is disabled");
await Task.Delay(1500);
Check(!DeviceEvents().Any(e=>e.EventId==suppressed.EventId),"Disabled live delivery suppresses Driver events");
Check(!live.Any(p=>p.TryGetProperty("context",out var c)&&c.TryGetProperty("feedOverridePercent",out var f)&&f.GetDouble()==127),"Disabled live delivery suppresses current contexts");
Check(await server.ProbeAsync(machine,"Quality",default),"Disabling live data does not disable connection verification");
var playbackId=Guid.NewGuid();
var packet=new PlaybackAnalysisRequest(machine,playbackId,"control-playback",new string('x',43),"test",DateTimeOffset.UtcNow.AddMinutes(10),1,0,
    JsonSerializer.SerializeToElement(new {ProgramName="CONTROL-PLAYBACK.NC",DriverSessionId=Guid.NewGuid(),MachineState=2,MachineActivity=3,Tool=new {Tool="T01"}}),[JsonSerializer.SerializeToElement(new{occurrence="ActualSpindleSpeedChanged",value=1350})]);
using(var prepared=await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/prepare",new{}))Check(prepared.IsSuccessStatusCode,"Device-only playback prepares without Analyzer or RTSP audio");
using(var played=await http.PostAsJsonAsync("/api/analysis/playback",packet))Check(played.IsSuccessStatusCode,"Device-only playback is accepted independently of real-time delivery");
await Until(()=>live.Any(p=>p.TryGetProperty("context",out var d)&&d.GetProperty("programName").GetString()=="CONTROL-PLAYBACK.NC"),"Control device receives the projected playback context with Analyzer disabled");
Check(!analyzed.Any(p=>p.GetProperty("data").GetProperty("programName").GetString()=="CONTROL-PLAYBACK.NC"),"Device-only playback does not contact Analyzer");
await Until(()=>DeviceEvents().Count(e=>e.DriverSessionId==playbackId)>=4,"Playback forwards lifecycle, state, activity and recorded events using live device frames");
var replayEvents=DeviceEvents().Where(e=>e.DriverSessionId==playbackId).ToArray();
Check(replayEvents.Any(e=>e.Occurrence==EventOccurrence.ExecutionStarted)&&replayEvents.Any(e=>e.Occurrence==EventOccurrence.MachineStateChanged&&e.Value?.GetInt32()==2)&&replayEvents.Any(e=>e.Occurrence==EventOccurrence.MachineActivityChanged&&e.Value?.GetInt32()==3)&&replayEvents.Any(e=>e.Occurrence==EventOccurrence.ActualSpindleSpeedChanged&&e.Value?.GetInt32()==1350),"Playback start and recorded occurrences retain their typed values");
using(var retry=await http.PostAsJsonAsync("/api/analysis/playback",packet))Check(retry.IsSuccessStatusCode,"Playback retry is accepted");
Check(DeviceEvents().Count(e=>e.DriverSessionId==playbackId)==replayEvents.Length,"HTTP retries do not duplicate device playback events");

using(var stop=await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{playbackId}/stop",new{}))Check(stop.IsSuccessStatusCode,"Device-only playback session stops without an Analyzer connection");
await Until(()=>DeviceEvents().Any(e=>e.DriverSessionId==playbackId&&e.Occurrence==EventOccurrence.ExecutionCompleted),"Playback stop delivers final lifecycle event");
Check(DeviceEvents().Any(e=>e.DriverSessionId==playbackId&&e.Occurrence==EventOccurrence.MachineStateChanged&&e.Value?.GetInt32()==1)&&DeviceEvents().Any(e=>e.DriverSessionId==playbackId&&e.Occurrence==EventOccurrence.MachineActivityChanged&&e.Value?.GetInt32()==1),"Playback stop delivers Idle state and activity events");
Check(live.Any(p=>p.TryGetProperty("context",out var c)&&c.GetProperty("driverSessionId").GetGuid()==playbackId&&c.GetProperty("machineState").GetInt32()==1&&c.GetProperty("machineActivity").GetInt32()==1),"Playback stop delivers final Idle context to devices");

var abortedPlayback=Guid.NewGuid();
using(var beganAbort=await http.PostAsJsonAsync("/api/analysis/playback",packet with {SessionId=abortedPlayback}))Check(beganAbort.IsSuccessStatusCode,"Independent aborted playback begins");
using(var recordedAbort=await http.PostAsJsonAsync("/api/analysis/playback",packet with {SessionId=abortedPlayback,Sequence=2,PositionSeconds=1,Context=JsonSerializer.SerializeToElement(new{ProgramName="CONTROL-PLAYBACK.NC",MachineState=1,MachineActivity=1}),Events=[JsonSerializer.SerializeToElement(new{occurrence="ExecutionAborted"})]}))Check(recordedAbort.IsSuccessStatusCode,"Recorded abort is accepted");
using(var endAbort=await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{abortedPlayback}/stop",new{}))Check(endAbort.IsSuccessStatusCode,"Aborted playback closes");
await Until(()=>DeviceEvents().Any(e=>e.DriverSessionId==abortedPlayback&&e.Occurrence==EventOccurrence.ExecutionAborted),"Recorded abort reaches control device");
Check(!DeviceEvents().Any(e=>e.DriverSessionId==abortedPlayback&&e.Occurrence==EventOccurrence.ExecutionCompleted),"Playback stop does not replace a recorded abort with normal completion");
var legacyIndex=Array.IndexOf(args,"--legacy-events");
if(legacyIndex>=0)
{
    var legacyEvents=JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(args[legacyIndex+1]))!;
    var legacyPlayback=Guid.NewGuid();
    using(var legacyReply=await http.PostAsJsonAsync("/api/analysis/playback",packet with{SessionId=legacyPlayback,Events=legacyEvents}))Check(legacyReply.IsSuccessStatusCode,"PowerShell-normalized real legacy events are accepted");
    await Until(()=>DeviceEvents().Any(e=>e.DriverSessionId==legacyPlayback&&e.Occurrence==EventOccurrence.ToolMeasurement)&&DeviceEvents().Any(e=>e.DriverSessionId==legacyPlayback&&e.Occurrence==EventOccurrence.ToolChange),"Real legacy tool changes and measurements reach device socket");
    using(var legacyStop=await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{legacyPlayback}/stop",new{}))Check(legacyStop.IsSuccessStatusCode,"Legacy replay closes normally");
    await Until(()=>DeviceEvents().Any(e=>e.DriverSessionId==legacyPlayback&&e.Occurrence==EventOccurrence.ExecutionCompleted)&&live.Any(p=>p.TryGetProperty("context",out var c)&&c.TryGetProperty("driverSessionId",out var id)&&id.GetGuid()==legacyPlayback&&c.GetProperty("machineState").GetInt32()==1&&c.GetProperty("machineActivity").GetInt32()==1),"Real legacy replay delivers its final Idle context and completion before capture");
}
var framesIndex=Array.IndexOf(args,"--playback-frames");
if(framesIndex>=0)File.WriteAllText(args[framesIndex+1],JsonSerializer.Serialize(live.Where(p=>(p.TryGetProperty("context",out var c)&&c.TryGetProperty("executionId",out var ce)&&ce.GetString()=="control-playback")||(p.TryGetProperty("event",out var e)&&e.TryGetProperty("executionId",out var ee)&&ee.GetString()=="control-playback")).ToArray()));
config=store.Read(machine);config.ControlDevicePlaybackEnabled=false;store.Save(machine,config);
config=store.Read(machine);config.AnalyzerPlaybackEnabled=true;store.Save(machine,config);
var analyzerOnlyId=Guid.NewGuid();var analyzerOnly=packet with{SessionId=analyzerOnlyId,AudioUrl="rtsp://127.0.0.1:8555/audio"};
using(var playedAnalyzerOnly=await http.PostAsJsonAsync("/api/analysis/playback",analyzerOnly))Check(playedAnalyzerOnly.IsSuccessStatusCode,"Analyzer-only playback is accepted while device playback is disabled");
await Until(()=>analyzed.Any(p=>p.GetProperty("sessionId").GetGuid()==analyzerOnlyId),"Analyzer still receives playback when device delivery is disabled");
using(var stopAnalyzerOnly=await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{analyzerOnlyId}/stop",new{}))Check(stopAnalyzerOnly.IsSuccessStatusCode,"Analyzer-only playback closes");
Check(!DeviceEvents().Any(e=>e.DriverSessionId==analyzerOnlyId)&&!live.Any(p=>p.TryGetProperty("context",out var c)&&c.TryGetProperty("driverSessionId",out var id)&&id.GetGuid()==analyzerOnlyId),"Disabled device playback suppresses contexts, recorded events and lifecycle events independently of Analyzer");
config=store.Read(machine);config.AnalyzerPlaybackEnabled=false;store.Save(machine,config);
using(var refused=await http.PostAsJsonAsync("/api/analysis/playback",packet with {SessionId=Guid.NewGuid()}))Check(refused.StatusCode==HttpStatusCode.Conflict,"Disabling both playback destinations rejects new playback delivery");
config=store.Read(machine);config.ControlDeviceRealtimeEnabled=true;store.Save(machine,config);
await Until(()=>live.Any(p=>p.TryGetProperty("context",out var c)&&c.TryGetProperty("feedOverridePercent",out var f)&&f.GetDouble()==127),"Re-enabling live delivery sends the current context");
Check(!DeviceEvents().Any(e=>e.EventId==suppressed.EventId),"Re-enabling live delivery does not replay events skipped while disabled");
var serviceLog=new DeviceServiceLog();
Check(serviceLog.Receive(JsonSerializer.SerializeToElement(new{kind="context",context=AnalysisContextJson.Write(context)})).All(line=>line.StartsWith("[Contexto] ",StringComparison.Ordinal)),"Received contexts are explicitly labelled in the device log");
var stateForLog=LifecycleEvents.StatusChanges(start,2,3)[0];
Check(serviceLog.Receive(JsonSerializer.SerializeToElement(new{kind="event",@event=stateForLog})).Single()=="[Evento] MachineStateChanged; Value = 2 (Running)","Received events have their own label and readable enum value");
Check(serviceLog.Receive(JsonSerializer.SerializeToElement(new{kind="event",@event=start})).Single()=="[Evento] ExecutionStarted; Value = contexto inicial","Start-event logging summarises its context without dumping identities");
config=store.Read(machine);config.AnalyzerRealtimeEnabled=true;store.Save(machine,config);
globalSimulator.SelectMachine(secondMachine);
using(var removedSelected=await http.PostAsJsonAsync("/api/recording/remove-machine/"+secondMachine,new{confirm=true,password="Fixture-Only-160"}))removedSelected.EnsureSuccessStatusCode();
await Until(()=>globalSimulator.Machines.All(m=>m.MachineId!=secondMachine)&&globalSimulator.SelectedMachineId==Guid.Empty&&!globalSimulator.CanClassify,"Removing the selected machine clears the selection, cached context and classification readiness");
var oldKey=qualityKey;using(var rotated=await http.PostAsJsonAsync("/api/recording/quality-key/"+machine,new{confirm=true}))rotated.EnsureSuccessStatusCode();Check(!admin.Clients().Any(c=>c.KeySha256==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldKey)))) ,"Rotating device key revokes old key without rotating Driver key");Check(admin.Clients().Any(c=>c.KeySha256==driverGrant.KeySha256),"Driver key survives device key rotation");
Check(!await server.ProbeAsync(machine,"Quality",default),"Revoked device connection no longer passes probe");
// Exercise manually chosen Driver values over the real persistent TLS client.
Environment.SetEnvironmentVariable("DRIVERSIMULATOR_QUEUE_HOME",Path.Combine(root,"manual-driver-queue"));
var parallelAdded=await http.PostAsJsonAsync("/api/recording/machines",new{machineName="Parallel Driver CNC"});parallelAdded.EnsureSuccessStatusCode();var parallelMachineJson=await parallelAdded.Content.ReadFromJsonAsync<JsonElement>();var parallelMachine=parallelMachineJson.GetProperty("machineId").GetGuid();var parallelKey=parallelMachineJson.GetProperty("driverKey").GetString()!;
using(var firstDriver=new DriverSimulator.SimulationSession("tls://localhost:"+socketPort,machine,driverKey,"PARALLEL-A.NC","Driver A","WORK-A"))
using(var anotherSameMachine=new DriverSimulator.SimulationSession("tls://localhost:"+socketPort,machine,driverKey,"IDLE.NC"))
using(var secondDriver=new DriverSimulator.SimulationSession("tls://localhost:"+socketPort,parallelMachine,parallelKey,"PARALLEL-B.NC","Driver B","WORK-B"))
{
    Check(true,"Concurrent Driver instances open independent queues even when both initially load the same machine");
    await Task.WhenAll(firstDriver.SendOccurrenceAsync(EventOccurrence.ExecutionStarted,""),secondDriver.SendOccurrenceAsync(EventOccurrence.ExecutionStarted,""));
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,firstDriver.ExecutionId)?.ProgramName=="PARALLEL-A.NC"&&journal.LatestContext(parallelMachine,DateTimeOffset.UtcNow,secondDriver.ExecutionId)?.ProgramName=="PARALLEL-B.NC","One service processes simultaneous Driver executions for different machines");
    Check(journal.LatestContext(machine,DateTimeOffset.UtcNow,firstDriver.ExecutionId)?.Work=="WORK-A"&&journal.LatestContext(parallelMachine,DateTimeOffset.UtcNow,secondDriver.ExecutionId)?.Work=="WORK-B","Parallel Driver programs and work orders remain isolated by machine");
    await Task.WhenAll(firstDriver.CompleteBeforeCloseAsync(),secondDriver.CompleteBeforeCloseAsync());
    await Until(()=>journal.Find(machine,firstDriver.ExecutionId)?.DriverEndedAtUtc is not null&&journal.Find(parallelMachine,secondDriver.ExecutionId)?.DriverEndedAtUtc is not null,"Both parallel Driver executions receive independent completion records");
}
using(var simulator=new DriverSimulator.SimulationSession("tls://localhost:"+socketPort,machine,driverKey,"MANUAL.NC","Manual values","ORDER-4096")) {
    await simulator.SendOccurrenceAsync(EventOccurrence.ExecutionStarted,"");
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,simulator.ExecutionId) is {SpindleOverridePercent:100,FeedOverridePercent:100},"Random Driver context starts with both overrides at 100 percent");
    await Until(()=>simulator.CurrentContext.ActualSpindleRpm is not null && simulator.CurrentContext.Tool is not null,"Driver editor receives actual generated values from the service context");
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,simulator.ExecutionId) is {Work:"ORDER-4096",ProgramName:"MANUAL.NC"},"Service preserves the Driver Work value independently of the simulated program");
    var eventReceipts=new List<DriverSimulator.SimulationEventReceipt>();simulator.EventReceiptReceived+=eventReceipts.Add;
    await simulator.SendOccurrenceAsync(EventOccurrence.FeedAdjusted,"",JsonSerializer.SerializeToElement(123.5));
    Check(eventReceipts.Any(r=>r.Occurrence==EventOccurrence.FeedAdjusted&&r.Value?.GetDouble()==123.5),"Driver receipt exposes the exact transmitted event and value for logging");
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,simulator.ExecutionId)?.FeedOverridePercent==123.5,"Driver sends the exact manually entered percentage");
    await simulator.SendOccurrenceAsync(EventOccurrence.SpindleAdjusted,"",JsonSerializer.SerializeToElement(135));
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,simulator.ExecutionId) is {SpindleOverridePercent:135,FeedOverridePercent:123.5},"Subsequent adjustment events independently update spindle and feed percentages");
    await simulator.SendOccurrenceAsync(EventOccurrence.MachineStateChanged,"",JsonSerializer.SerializeToElement((int)MachineState.Paused));
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,simulator.ExecutionId)?.MachineState==MachineState.Paused,"Driver sends the selected machine state");
    await simulator.SendOccurrenceAsync(EventOccurrence.ToolMeasurement,"",JsonSerializer.SerializeToElement(new{toolHeightMm=45.75}));
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,simulator.ExecutionId)?.ToolHeightMm==45.75,"Driver sends only the selected tool measurement fields");
    await simulator.SendOccurrenceAsync(EventOccurrence.ContextChanged,"",JsonSerializer.SerializeToElement(new{@operator="Operador manual"}));
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,simulator.ExecutionId)?.Operator=="Operador manual","Driver sends the manually edited context patch");
    var before=app.Services.GetRequiredService<LocalInbox>().ReadAfter(0,1000).Count;
    var invalid=false;try{await simulator.SendOccurrenceAsync(EventOccurrence.FeedAdjusted,"",JsonSerializer.SerializeToElement(151));}catch(ArgumentException){invalid=true;}
    Check(invalid&&app.Services.GetRequiredService<LocalInbox>().ReadAfter(0,1000).Count==before,"Invalid manual percentage is rejected before entering the service inbox");
    var endTail=app.Services.GetRequiredService<LocalInbox>().ReadAfter(0,1000).LastOrDefault().Ordinal;
    await simulator.CompleteBeforeCloseAsync();
    var endings=app.Services.GetRequiredService<LocalInbox>().ReadAfter(endTail,1000).Where(p=>p.Message.Kind=="event").Select(p=>JsonSerializer.Deserialize<MachiningEvent>(p.Message.Payload,MessageEnvelope.Json)!).ToArray();
    Check(endings.Length==3&&endings[0].Occurrence==EventOccurrence.ExecutionCompleted&&endings[1].Occurrence==EventOccurrence.MachineStateChanged&&endings[1].Value!.Value.GetInt32()==1&&endings[2].Occurrence==EventOccurrence.MachineActivityChanged&&endings[2].Value!.Value.GetInt32()==1,"Simulator close sends completion and both Idle status events");
    await simulator.CompleteBeforeCloseAsync();
    Check(app.Services.GetRequiredService<LocalInbox>().ReadAfter(endTail,1000).Count==3,"Repeated simulator shutdown does not duplicate the end batch");
    simulator.PrepareExecution("NEXT.NC","ORDER-NEXT");
    await simulator.SendOccurrenceAsync(EventOccurrence.ExecutionStarted,"");
    await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,simulator.ExecutionId) is {Work:"ORDER-NEXT",ProgramName:"NEXT.NC"},"The next execution uses its newly entered work order");
    await simulator.CompleteBeforeCloseAsync();
}
var emptyWork=DriverSimulator.SimulatedContext.Create(machine,"EMPTY-WORK.NC",Guid.NewGuid(),Guid.NewGuid(),"empty-work",DateTimeOffset.UtcNow,work:"");
Check(((MachiningContext)SimulationData.Materialize(emptyWork)).Work=="","An explicitly empty Work is not replaced by ProgramName");
var contextLog=new DeviceContextLog();
var logContext=new MachiningContext {MachineId=machine,DriverSessionId=Guid.NewGuid(),ContextId=Guid.NewGuid(),Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,ExecutionId="log-execution",MachineState=MachineState.Running,MachineActivity=MachineActivity.Machining};
Check(contextLog.Receive(logContext).SequenceEqual(new[]{"Contexto inicial recebido","MachineState = 2 (Running)"}),"Device initial context logs the compact receipt message and MachineState");
logContext.MachineState=MachineState.Paused;logContext.MachineActivity=MachineActivity.ToolChange;logContext.ActualFeedMmPerMin=300;
var differences=contextLog.Receive(logContext);
Check(differences.Contains("MachineState: 2 (Running) -> 3 (Paused)")&&differences.Contains("MachineActivity: 3 (Machining) -> 4 (ToolChange)"),"Device changed enums use Analyzer number/name formatting");
Check(differences.Contains("ActualFeedMmPerMin: 0 -> 300")&&!differences.Any(line=>line.StartsWith("AdjustedSpindleRpm",StringComparison.Ordinal)||line.StartsWith("AdjustedFeedMmPerMin",StringComparison.Ordinal)),"Device reports actual field changes while hiding adjusted feed and spindle values");
logContext.ContextId=Guid.NewGuid();logContext.Sequence++;logContext.OccurredAtUtc=DateTimeOffset.UtcNow;
Check(!contextLog.Receive(logContext).Any(),"Repeated context with only transport changes adds no log lines");
logContext.ExecutionId="another-execution";
Check(contextLog.Receive(logContext).SequenceEqual(new[]{"Contexto inicial recebido","MachineState = 3 (Paused)"}),"New execution has an independent initial context receipt");
await CompleteDriverExampleChecks.Run(app.Services.GetRequiredService<LocalInbox>(),socketPort,machine,driverKey,ca,root);
await app.StopAsync();life.Cancel();analyzerListener.Stop();await listenerTask;await Task.WhenAll(peers);Console.WriteLine($"PASS: {checks} control-device integration checks.");
