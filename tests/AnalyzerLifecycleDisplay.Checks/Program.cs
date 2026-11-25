using AnalyzerSimulator;
using MachiningMonitor.Contracts;
using System.Collections.Concurrent;

var lines=new ConcurrentQueue<string>();
// No audio device/network is needed: this check exercises the real Analyzer context receiver.
await using var engine=new AnalysisEngine("missing-audio-test-reader.exe",lines.Enqueue);
var machine=Guid.NewGuid();var session=Guid.NewGuid();
await engine.StartAsync(new(session,"rtsp://localhost/test","","",MachineId:machine,Origin:"Driver"));
var initial=new MachiningContext{ContextId=Guid.NewGuid(),MachineId=machine,DriverSessionId=Guid.NewGuid(),Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,MachineState=MachineState.Running,MachineActivity=MachineActivity.Machining};
await engine.DataAsync(new(session,1,"context",AnalysisContextJson.Write(initial)));
if(!lines.Contains("Contexto inicial recebido"))throw new Exception("Missing initial-context header");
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
