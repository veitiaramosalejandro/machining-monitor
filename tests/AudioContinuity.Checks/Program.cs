using System.Diagnostics;
using System.Text.Json;
using AnalyzerSimulator;
using MachiningMonitor.Contracts;
Console.OutputEncoding=new System.Text.UTF8Encoding(false);
if(args.Length!=4)throw new ArgumentException("Pass ffmpeg, RTSP URL, test user and test token.");
int recoveries=0,interruptions=0;
await using var engine=new AnalysisEngine(args[0],message=>{
    Console.WriteLine(message);
    if(message.Contains("Áudio restabelecido"))Interlocked.Increment(ref recoveries);
    if(message.Contains("Áudio interrompido"))Interlocked.Increment(ref interruptions);
});
var session=Guid.NewGuid();var machine=Guid.NewGuid();
var context=new MachiningContext{ContextId=Guid.NewGuid(),MachineId=machine,DriverSessionId=session,Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow};
var start=new AnalysisStart(session,args[1],args[2],args[3],MachineId:machine,Origin:"RecordingManager",WaitForAudio:true);
var watch=Stopwatch.StartNew();
await engine.StartAsync(start);
Console.WriteLine("READY "+watch.ElapsedMilliseconds+" ms");
watch.Restart();long sequence=0;
while(watch.Elapsed.TotalSeconds<13){await engine.DataAsync(new(session,++sequence,"context",AnalysisContextJson.Write(context),watch.Elapsed.TotalSeconds));await Task.Delay(100);}
if(recoveries!=1||interruptions!=1)throw new Exception("Expected exactly one planned interruption and one recovery; got "+interruptions+"/"+recoveries);
watch.Restart();await engine.StopAsync(session);if(watch.ElapsedMilliseconds>1000)throw new Exception("Audio stop was delayed.");
Console.WriteLine("PASS continuous Analyzer audio, recovery after a forced RTSP disconnect and stop in "+watch.ElapsedMilliseconds+" ms.");
