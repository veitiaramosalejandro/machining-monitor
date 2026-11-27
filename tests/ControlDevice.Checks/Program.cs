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
var analyzed=new ConcurrentQueue<JsonElement>();using var life=new CancellationTokenSource();var peers=new ConcurrentBag<Task>();
var listenerTask=Task.Run(async()=>{try{while(!life.IsCancellationRequested){var socket=await analyzerListener.AcceptTcpClientAsync(life.Token);peers.Add(Task.Run(async()=>{using(socket)using(var stream=new SslStream(socket.GetStream())){try{await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=cert},life.Token);while(!life.IsCancellationRequested){var frame=await SocketProtocol.ReadAsync(stream,life.Token);if(frame.Type=="analysis.data")analyzed.Enqueue(frame.Payload.Clone());await SocketProtocol.WriteAsync(stream,SocketMessage.Create(AnalysisProtocol.Accepted,frame.RequestId,new{state="accepted"}),life.Token);}}catch(Exception e)when(e is IOException or OperationCanceledException){}}}));}}catch(OperationCanceledException){}});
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
var journalForHistory=app.Services.GetRequiredService<RecordingJournal>();
var past=new MachiningContext{MachineId=machine,DriverSessionId=Guid.NewGuid(),ContextId=Guid.NewGuid(),Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow.AddHours(-1),ExecutionId="past-completed",MachineState=MachineState.Idle};
journalForHistory.SaveContext(past);journalForHistory.Save(new ExecutionRecording{MachineId=machine,ExecutionId=past.ExecutionId,DriverSessionId=past.DriverSessionId,DriverStartedAtUtc=past.OccurredAtUtc,DriverEndedAtUtc=past.OccurredAtUtc.AddMinutes(1),State="completed"});
var live=new ConcurrentQueue<JsonElement>();
MachiningEvent[] DeviceEvents()=>live.Where(p=>p.TryGetProperty("kind",out var kind)&&kind.GetString()=="event"&&p.TryGetProperty("event",out _)).Select(p=>p.GetProperty("event").Deserialize<MachiningEvent>(MachiningContractJson.Options)!).ToArray();
await using var driver=new PersistentDriverClient(new DriverClientOptions{Host="localhost",Port=socketPort,MachineId=machine,QueueDirectory=Path.Combine(root,"driver-queue"),ApiKeyProvider=_=>ValueTask.FromResult(driverKey),TrustedCaCertificatePath=ca,RevocationMode=X509RevocationMode.NoCheck});driver.Start();
using var device=new ControlDeviceSession("tls://localhost:"+socketPort,machine,qualityKey);device.ServiceDataReceived+=p=>live.Enqueue(p);device.Start();
var server=app.Services.GetRequiredService<DriverSocketServer>();
await using var servicePeer = new DeviceServicePeer();
await servicePeer.Connect(socketPort, qualityKey, cert);
Check(await server.ProbeAsync(Guid.Empty,"Quality",default),"One machine-independent TLS connection answers the global service probe");
using(var globalProbe=await http.PostAsJsonAsync("/api/recording/device-service/check",new{})){
    globalProbe.EnsureSuccessStatusCode();Check((await globalProbe.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("connected").GetBoolean(),"Global probe endpoint does not require a selected machine");
}
var secondAdded=await http.PostAsJsonAsync("/api/recording/machines",new{machineName="Second CNC"});secondAdded.EnsureSuccessStatusCode();var secondJson=await secondAdded.Content.ReadFromJsonAsync<JsonElement>();var secondMachine=secondJson.GetProperty("machineId").GetGuid();
var globalKeyResponse=await http.GetFromJsonAsync<JsonElement>("/api/recording/device-service/key");Check(globalKeyResponse.GetProperty("qualityKey").GetString()==qualityKey,"Adding another machine preserves the single global key");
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
await Task.Delay(1500);Check(live.IsEmpty&&!device.CanClassify,"Device waits for execution start instead of receiving a completed historical context");
var source=Guid.NewGuid();var execution=Guid.NewGuid().ToString("N");var at=DateTimeOffset.UtcNow;
var context=new MachiningContext{MachineId=machine,MachineName="Quality test CNC",DriverSessionId=source,ContextId=Guid.NewGuid(),ExecutionId=execution,Sequence=1,OccurredAtUtc=at,ProgramName="PART.NC",MachineState=MachineState.Running,MachineActivity=MachineActivity.Machining,Operator="Steel",QualityClassification=QualityClassification.Unclassified};
var start=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=source,Sequence=1,OccurredAtUtc=at,ExecutionId=execution,ContextId=context.ContextId,ProgramName=context.ProgramName,Occurrence=EventOccurrence.ExecutionStarted,Value=AnalysisContextJson.Write(context)};
using var delivery=new CancellationTokenSource(TimeSpan.FromSeconds(60));await driver.WaitForDeliveryAsync(driver.EnqueueEvent(start),delivery.Token);
await Until(()=>device.CanClassify,"Device receives active context without starting its own CNC execution");
await Until(()=>servicePeer.Data.Any(p=>p.TryGetProperty("kind",out var k)&&k.GetString()=="context"&&p.TryGetProperty("context",out var ctx)&&ctx.GetProperty("machineId").GetGuid()==machine),"Same global connection also receives the first machine context");
await Until(()=>DeviceEvents().Count(e=>e.DriverSessionId==source)==3,"Service forwards start and both status events to the device");
Check(DeviceEvents().Where(e=>e.DriverSessionId==source).Select(e=>e.Sequence).SequenceEqual(new long[]{1,2,3}),"Forwarded events preserve Driver identities and order");
Environment.SetEnvironmentVariable("CONTROLDEVICESIMULATOR_QUEUE_HOME",Path.Combine(root,"late-device-queue"));
using(var lateDevice=new ControlDeviceSession("tls://localhost:"+socketPort,machine,qualityKey)){
    var lateEvents=new ConcurrentQueue<JsonElement>();lateDevice.ServiceDataReceived+=lateEvents.Enqueue;
    lateDevice.Start();await Until(()=>lateDevice.CanClassify,"A device joining an already running execution receives its current context");
    Check(!lateEvents.Any(p=>p.TryGetProperty("event",out _)),"New connections receive current context without replaying historical Driver events");
}
var receipt=await device.ClassifyAsync(QualityClassification.Excellent,"Operator classified the cut");Check(receipt.MessageId!=Guid.Empty,"Classification accepted durably with device key");Check(device.LastDeliveredClassification==QualityClassification.Excellent,"Classification log uses the actual accepted classification, including its enum number/name");
var journal=app.Services.GetRequiredService<RecordingJournal>();
await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow)?.QualityClassification==QualityClassification.Excellent,"Recording context updated from independent device session");
await Until(()=>analyzed.Any(p=>p.GetProperty("data").GetProperty("qualityClassification").GetInt32()==(int)QualityClassification.Excellent),"Analyzer receives updated complete context");
await Until(()=>live.Any(p=>p.TryGetProperty("data",out var mirrored)&&mirrored.GetProperty("qualityClassification").GetInt32()==(int)QualityClassification.Excellent),"Device receives the same analysis context envelope as Analyzer");
var latest=journal.LatestContext(machine,DateTimeOffset.UtcNow)!;Check(latest.DriverSessionId==source&&latest.Operator=="Steel"&&latest.ProgramName=="PART.NC","Device classification preserves CNC session and machining fields");
var ingestion=app.Services.GetRequiredService<IngestionService>();var qualityGrant=admin.Clients().Single(c=>c.DeviceRole=="Quality");var driverGrant=admin.Clients().Single(c=>c.KeySha256==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(driverKey))));
Check((await ingestion.ReceiveAsync(context,qualityGrant,default)).Code==403,"Device cannot submit full contexts");
var qualityEvent=JsonSerializer.Deserialize<MachiningEvent>(app.Services.GetRequiredService<LocalInbox>().Find(receipt.MessageId)!.Message.Payload,SocketProtocol.Json)!;
Check((await ingestion.ReceiveAsync(qualityEvent,driverGrant,default)).Code==403,"Driver cannot submit quality classifications");
Check((await ingestion.ReceiveAsync(qualityEvent,qualityGrant,default)).Receipt?.Duplicate==true,"Quality retry is idempotent");
var foreign=JsonSerializer.Deserialize<MachiningEvent>(JsonSerializer.Serialize(qualityEvent,SocketProtocol.Json),SocketProtocol.Json)!;foreign.EventId=Guid.NewGuid();foreign.MachineId=Guid.NewGuid();Check((await ingestion.ReceiveAsync(foreign,qualityGrant,default)).Code is 403 or 409,"Device cannot classify another machine");
var end=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=source,Sequence=driver.AllocateSequence(source),OccurredAtUtc=DateTimeOffset.UtcNow,ExecutionId=execution,ContextId=context.ContextId,Occurrence=EventOccurrence.ExecutionCompleted};await driver.WaitForDeliveryAsync(driver.EnqueueEvent(end),delivery.Token);
await Until(()=>journal.Find(machine,execution)?.DriverEndedAtUtc is not null,"CNC completion processed independently of device session");
qualityEvent.EventId=Guid.NewGuid();qualityEvent.Sequence++;qualityEvent.OccurredAtUtc=DateTimeOffset.UtcNow;Check((await ingestion.ReceiveAsync(qualityEvent,qualityGrant,default)).Code==409,"Classification rejected after execution completion");
// Forwarding is service-owned and independent of Analyzer enablement or context changes.
config=store.Read(machine);config.AnalyzerRealtimeEnabled=false;store.Save(machine,config);
var offlineSource=Guid.NewGuid();var offlineExecution=Guid.NewGuid().ToString("N");
var offlineContext=AnalysisContextJson.Read(AnalysisContextJson.Write(context));offlineContext.DriverSessionId=offlineSource;offlineContext.ExecutionId=offlineExecution;offlineContext.ContextId=Guid.NewGuid();offlineContext.OccurredAtUtc=DateTimeOffset.UtcNow;
var offlineStart=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=offlineSource,ExecutionId=offlineExecution,Sequence=1,OccurredAtUtc=offlineContext.OccurredAtUtc,Occurrence=EventOccurrence.ExecutionStarted,Value=AnalysisContextJson.Write(offlineContext)};
await driver.WaitForDeliveryAsync(driver.EnqueueEvent(offlineStart),delivery.Token);
var unchanged=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=offlineSource,ExecutionId=offlineExecution,Sequence=driver.AllocateSequence(offlineSource),OccurredAtUtc=DateTimeOffset.UtcNow,Occurrence=EventOccurrence.FeedAdjusted,Value=JsonSerializer.SerializeToElement(100)};
await driver.WaitForDeliveryAsync(driver.EnqueueEvent(unchanged),delivery.Token);
await Until(()=>DeviceEvents().Any(e=>e.EventId==unchanged.EventId),"Service forwards events even without a context change or enabled Analyzer");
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
var suppressed=JsonSerializer.Deserialize<MachiningEvent>(JsonSerializer.Serialize(unchanged,SocketProtocol.Json),SocketProtocol.Json)!;
suppressed.EventId=Guid.NewGuid();suppressed.Sequence=driver.AllocateSequence(offlineSource);suppressed.OccurredAtUtc=DateTimeOffset.UtcNow;suppressed.Value=JsonSerializer.SerializeToElement(127);
await driver.WaitForDeliveryAsync(driver.EnqueueEvent(suppressed),delivery.Token);
await Until(()=>journal.LatestContext(machine,DateTimeOffset.UtcNow,offlineExecution)?.FeedOverridePercent==127,"Service still processes Driver events while control-device live delivery is disabled");
await Task.Delay(1500);
Check(!DeviceEvents().Any(e=>e.EventId==suppressed.EventId),"Disabled live delivery suppresses Driver events");
Check(!live.Any(p=>p.TryGetProperty("context",out var c)&&c.TryGetProperty("feedOverridePercent",out var f)&&f.GetDouble()==127),"Disabled live delivery suppresses current contexts");
Check(await server.ProbeAsync(machine,"Quality",default),"Disabling live data does not disable connection verification");
var playbackId=Guid.NewGuid();
var packet=new PlaybackAnalysisRequest(machine,playbackId,"control-playback",new string('x',43),"test",DateTimeOffset.UtcNow.AddMinutes(10),1,0,
    JsonSerializer.SerializeToElement(new {ProgramName="CONTROL-PLAYBACK.NC",Tool=new {Tool="T01"}}),[]);
using(var prepared=await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/prepare",new{}))Check(prepared.IsSuccessStatusCode,"Device-only playback prepares without Analyzer or RTSP audio");
using(var played=await http.PostAsJsonAsync("/api/analysis/playback",packet))Check(played.IsSuccessStatusCode,"Device-only playback is accepted independently of real-time delivery");
await Until(()=>live.Any(p=>p.TryGetProperty("data",out var d)&&d.GetProperty("programName").GetString()=="CONTROL-PLAYBACK.NC"),"Control device receives the projected playback context with Analyzer disabled");
Check(!analyzed.Any(p=>p.GetProperty("data").GetProperty("programName").GetString()=="CONTROL-PLAYBACK.NC"),"Device-only playback does not contact Analyzer");
using(var stop=await http.PostAsJsonAsync($"/api/analysis/playback/{machine}/{playbackId}/stop",new{}))Check(stop.IsSuccessStatusCode,"Device-only playback session stops without an Analyzer connection");
config=store.Read(machine);config.ControlDevicePlaybackEnabled=false;store.Save(machine,config);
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
var oldKey=qualityKey;using(var rotated=await http.PostAsJsonAsync("/api/recording/quality-key/"+machine,new{confirm=true}))rotated.EnsureSuccessStatusCode();Check(!admin.Clients().Any(c=>c.KeySha256==Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldKey)))) ,"Rotating device key revokes old key without rotating Driver key");Check(admin.Clients().Any(c=>c.KeySha256==driverGrant.KeySha256),"Driver key survives device key rotation");
Check(!await server.ProbeAsync(machine,"Quality",default),"Revoked device connection no longer passes probe");
// Exercise manually chosen Driver values over the real persistent TLS client.
Environment.SetEnvironmentVariable("DRIVERSIMULATOR_QUEUE_HOME",Path.Combine(root,"manual-driver-queue"));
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
