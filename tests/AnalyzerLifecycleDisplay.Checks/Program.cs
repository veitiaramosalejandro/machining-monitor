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

var displayRoot=Path.Combine(Path.GetTempPath(),"analyzer-display-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(displayRoot);
// An obsolete cache must never populate a fresh startup menu.
File.WriteAllText(Path.Combine(displayRoot,"machines.json"),"[{\"machineId\":\""+Guid.NewGuid()+"\",\"machineName\":\"Quality test CNC\"}]");
var display=new AnalyzerDisplay();
if(display.Machines.Length!=0)throw new Exception("Startup displayed stale machines.");
var menuOutput=new StringWriter();var previousOutput=Console.Out;
try{Console.SetOut(menuOutput);display.ShowMenu();}finally{Console.SetOut(previousOutput);}
if(!menuOutput.ToString().Contains("A aguardar a lista do serviço")||menuOutput.ToString().Contains("Quality test CNC"))throw new Exception("Startup menu did not wait for the service.");
var firstMachine=Guid.NewGuid();var secondMachine=Guid.NewGuid();
display.UpdateMachines([new(firstMachine,"CNC Alpha"),new(secondMachine,"CNC Beta")]);display.Select(firstMachine);
var filteredLines=new ConcurrentQueue<string>();
await using(var filteredEngine=new AnalysisEngine("missing-audio-test-reader.exe",filteredLines.Enqueue,display))
{
    var firstSession=Guid.NewGuid();var secondSession=Guid.NewGuid();
    await filteredEngine.StartAsync(new(firstSession,"rtsp://localhost/first","","",MachineId:firstMachine,Origin:"Driver"));
    await filteredEngine.StartAsync(new(secondSession,"rtsp://localhost/second","","",MachineId:secondMachine,Origin:"RecordingManager"));
    if(!filteredLines.Any(l=>l.Contains("Início de receção")&&l.Contains("CNC Alpha (")&&l.Contains(firstMachine.ToString())))throw new Exception("Session start omitted the machine name or GUID.");
    var firstContext=AnalysisContextJson.Read(AnalysisContextJson.Write(initial));firstContext.MachineId=firstMachine;firstContext.MachineName="CNC Alpha";
    var secondContext=AnalysisContextJson.Read(AnalysisContextJson.Write(initial));secondContext.MachineId=secondMachine;secondContext.MachineName="CNC Beta";
    await filteredEngine.DataAsync(new(firstSession,1,"context",AnalysisContextJson.Write(firstContext)));
    var hidden=await filteredEngine.DataAsync(new(secondSession,1,"context",AnalysisContextJson.Write(secondContext)));
    if(hidden.SessionId!=secondSession||filteredLines.Any(l=>l.Contains("CNC Beta")||l.Contains(secondMachine.ToString())))throw new Exception("Hidden playback analysis was rejected or leaked into the selected machine log.");
    display.Select(null);await filteredEngine.DataAsync(new(secondSession,2,"context",AnalysisContextJson.Write(secondContext)));
    if(!filteredLines.Any(l=>l.Contains("Contexto recebido")&&l.Contains("CNC Beta")&&l.Contains("RecordingManager")))throw new Exception("Showing all lost the hidden playback session state.");
    display.Select(secondMachine);var before=filteredLines.Count;
    firstContext.MachineState=MachineState.Paused;await filteredEngine.DataAsync(new(firstSession,2,"context",AnalysisContextJson.Write(firstContext)));
    if(filteredLines.Skip(before).Any(l=>l.Contains("CNC Alpha")||l.Contains("MachineState")))throw new Exception("Selected playback machine still displays another Driver machine's context.");
    var restored=new AnalyzerDisplay();if(restored.Machines.Length!=0)throw new Exception("New Analyzer inherited an earlier directory.");
    restored.UpdateMachines([new(secondMachine,"CNC Beta")]);if(restored.Machines.Length!=1||restored.Machines[0].MachineId!=secondMachine)throw new Exception("Fresh service inventory was not displayed.");
}
Console.WriteLine("PASS: Analyzer all/single-machine selection preserves processing and ordered state for concurrent live and playback sessions.");

var testRoot=Path.Combine(Path.GetTempPath(),"analyzer-audio-recovery-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(testRoot);
Environment.SetEnvironmentVariable("MACHININGMONITOR_TEST_AUDIO_READER",Path.Combine(testRoot,"first-failure"));
try {
    var executable=Path.ChangeExtension(System.Reflection.Assembly.GetExecutingAssembly().Location,OperatingSystem.IsWindows()?".exe":null);
    var recoveryLines=new ConcurrentQueue<string>();
    await using var recovery=new AnalysisEngine(executable,recoveryLines.Enqueue);
    var recoveringSession=Guid.NewGuid();
    await recovery.StartAsync(new(recoveringSession,"rtsp://localhost/test?token=query-secret#fragment-secret","test-user","test-secret",MachineId:machine,Origin:"Driver"));
    await recovery.DataAsync(new(recoveringSession,1,"context",AnalysisContextJson.Write(initial)));
    using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        while(!recoveryLines.Any(s=>s.StartsWith("Receção de áudio RTSP restabelecida.")))await Task.Delay(20,timeout.Token);
    if(!recoveryLines.Any(s=>s.StartsWith("Receção de áudio RTSP restabelecida.")&&s.Contains("URL: rtsp://localhost/test")&&s.Contains(machine.ToString())))throw new Exception("Audio reception omitted the safe source URL or machine identity.");
    var accepted=await recovery.DataAsync(new(recoveringSession,2,"context",AnalysisContextJson.Write(final)));
    if(accepted.State!="dataAccepted"||recoveryLines.Count(s=>s.StartsWith("Receção de áudio RTSP interrompida:"))!=1||!recoveryLines.Any(s=>s.Contains("ligação à origem RTSP recusada")))throw new Exception("Audio did not reconnect cleanly with one useful diagnostic");
    if(recoveryLines.Any(s=>s.Contains("test-user")||s.Contains("test-secret")||s.Contains("query-secret")||s.Contains("?token=")||s.Contains("fragment-secret")))throw new Exception("Raw authenticated RTSP diagnostics were exposed");
    if(!recoveryLines.Contains("Contexto inicial recebido")||!recoveryLines.Contains("    MachineState: 2 (Running) -> 1 (Idle)"))throw new Exception("Context reception was lost across audio recovery");
    await recovery.StopAsync(recoveringSession);
    Console.WriteLine("PASS: audio-only interruption, safe cause, automatic recovery and uninterrupted context reception.");
    var namedLines = new ConcurrentQueue<string>();
    display.Select(null);
    await using var namedAudio = new AnalysisEngine(executable, namedLines.Enqueue, display);
    var namedSession = Guid.NewGuid();
    await namedAudio.StartAsync(new(namedSession, "rtsp://127.0.0.1:8555/audio", "", "", MachineId: firstMachine, Origin: "RecordingManager", WaitForAudio: true));
    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        while (!namedLines.Any(l => l.StartsWith("A receber áudio RTSP."))) await Task.Delay(20, timeout.Token);
    if (!namedLines.Any(l => l.StartsWith("A receber áudio RTSP.") && l.Contains("URL: rtsp://127.0.0.1:8555/audio") && l.Contains("CNC Alpha (") && l.Contains(firstMachine.ToString()))) throw new Exception("Audio receipt omitted the machine name, GUID or effective RTSP URL.");
    await namedAudio.StartAsync(new(namedSession, "rtsp://127.0.0.1:8555/audio", "", "", MachineId: firstMachine, Origin: "RecordingManager", WaitForAudio: false));
    await namedAudio.StopAsync(namedSession);
    if (!namedLines.Any(l => l.StartsWith("Fim de receção de dados") && l.Contains("CNC Alpha (") && l.Contains(firstMachine.ToString()))) throw new Exception("Session end omitted the machine name or GUID.");
    Console.WriteLine("PASS: machine names and GUIDs identify session start/end; audio receipt and recovery show the effective RTSP endpoint without credentials or tokens.");

}
finally {Environment.SetEnvironmentVariable("MACHININGMONITOR_TEST_AUDIO_READER",null);}
