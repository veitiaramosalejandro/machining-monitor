using AnalyzerSimulator;
using MachiningMonitor.Contracts;
using System.Collections.Concurrent;

// A deterministic child audio reader: fail once, then emit PCM until cancelled.
// It exercises the real process/reconnect path without an RTSP server or device.
var marker=Environment.GetEnvironmentVariable("MACHININGMONITOR_TEST_AUDIO_READER");
if(marker is not null&&args.Contains("-hide_banner")) {
    if(!File.Exists(marker)) {
        File.WriteAllText(marker,"failed once");
        Console.Error.WriteLine("Connection refused: rtsp://test-user:test-secret@localhost/test");
        return;
    }
    using var output=Console.OpenStandardOutput();
    while(true) {await output.WriteAsync(new byte[3200]);await output.FlushAsync();await Task.Delay(50);}
}

var lines=new ConcurrentQueue<string>();
// No audio device/network is needed: this check exercises the real Analyzer context receiver.
await using var engine=new AnalysisEngine("missing-audio-test-reader.exe",lines.Enqueue);
var machine=Guid.NewGuid();var session=Guid.NewGuid();
await engine.StartAsync(new(session,"rtsp://localhost/test","","",MachineId:machine,Origin:"Driver"));
var initial=new MachiningContext{ContextId=Guid.NewGuid(),MachineId=machine,DriverSessionId=Guid.NewGuid(),Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,MachineState=MachineState.Running,MachineActivity=MachineActivity.Machining};
await engine.DataAsync(new(session,1,"context",AnalysisContextJson.Write(initial)));
if(!lines.Contains("Contexto inicial recebido"))throw new Exception("Missing initial-context header");
if(!lines.Any(s=>s.StartsWith("Receção de áudio RTSP interrompida:")&&s.Contains("contextos mantém-se ativa"))||lines.Any(s=>s=="Receção de dados interrompida"))throw new Exception("Audio failure is confused with context reception");
if(!lines.Contains("    MachineState = 2 (Running)")||!lines.Contains("    MachineActivity = 3 (Machining)"))throw new Exception("Initial context hides state/activity");
var final=AnalysisContextJson.Read(AnalysisContextJson.Write(initial));
final.MachineState=MachineState.Idle;final.MachineActivity=MachineActivity.Idle;
// Suspended properties are not part of MachiningContext while disabled.
await engine.DataAsync(new(session,2,"context",AnalysisContextJson.Write(final)));
var state=lines.ToArray();
if(!state.Contains("    MachineState: 2 (Running) -> 1 (Idle)")||!state.Contains("    MachineActivity: 3 (Machining) -> 1 (Idle)"))throw new Exception("Final context hides state/activity differences");
if(state.Any(s=>s.Contains("AdjustedSpindleRpm")||s.Contains("AdjustedFeedMmPerMin")))throw new Exception("Previously hidden adjusted fields became visible");
if(state.Count(s=>s.Contains("Início de receção de dados"))!=1||state.Any(s=>s=="Sessão terminada"))throw new Exception("Context delivery restarted/ended the session");
await engine.StopAsync(session);
foreach(var line in lines.Where(s=>s.Contains("MachineState")||s.Contains("MachineActivity")))Console.WriteLine(line.Trim());
Console.WriteLine("PASS: initial Running/Machining, final Idle differences in the same session, and adjusted fields still hidden.");

var testRoot=Path.Combine(Path.GetTempPath(),"analyzer-audio-recovery-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(testRoot);
Environment.SetEnvironmentVariable("MACHININGMONITOR_TEST_AUDIO_READER",Path.Combine(testRoot,"first-failure"));
try {
    var executable=Path.ChangeExtension(System.Reflection.Assembly.GetExecutingAssembly().Location,OperatingSystem.IsWindows()?".exe":null);
    var recoveryLines=new ConcurrentQueue<string>();
    await using var recovery=new AnalysisEngine(executable,recoveryLines.Enqueue);
    var recoveringSession=Guid.NewGuid();
    await recovery.StartAsync(new(recoveringSession,"rtsp://localhost/test","","",MachineId:machine,Origin:"Driver"));
    await recovery.DataAsync(new(recoveringSession,1,"context",AnalysisContextJson.Write(initial)));
    using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        while(!recoveryLines.Contains("Receção de áudio RTSP restabelecida."))await Task.Delay(20,timeout.Token);
    var accepted=await recovery.DataAsync(new(recoveringSession,2,"context",AnalysisContextJson.Write(final)));
    if(accepted.State!="dataAccepted"||recoveryLines.Count(s=>s.StartsWith("Receção de áudio RTSP interrompida:"))!=1||!recoveryLines.Any(s=>s.Contains("ligação à origem RTSP recusada")))throw new Exception("Audio did not reconnect cleanly with one useful diagnostic");
    if(recoveryLines.Any(s=>s.Contains("test-user")||s.Contains("test-secret")||s.Contains("rtsp://")))throw new Exception("Raw authenticated RTSP diagnostics were exposed");
    if(!recoveryLines.Contains("Contexto inicial recebido")||!recoveryLines.Contains("    MachineState: 2 (Running) -> 1 (Idle)"))throw new Exception("Context reception was lost across audio recovery");
    await recovery.StopAsync(recoveringSession);
    Console.WriteLine("PASS: audio-only interruption, safe cause, automatic recovery and uninterrupted context reception.");
}
finally {Environment.SetEnvironmentVariable("MACHININGMONITOR_TEST_AUDIO_READER",null);}
