using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Persistence;
using MachiningMonitor.Service.Recording;

/// <summary>
/// Exercises the real JSON-driven Driver example against the local test service, including delivery,
/// file validation and graceful shutdown.
/// </summary>
internal static class CompleteDriverExampleChecks
{

    /// <summary>
    /// Runs isolated example processes and asserts template completeness, numeric enums, configured
    /// event order/delays and exactly one final lifecycle batch.
    /// </summary>
    public static async Task Run(LocalInbox inbox, int port, Guid machine, string key, string ca, string root)
    {
        var assembly = typeof(CompleteDriverUsage.Program).Assembly;
        var folder = Path.Combine(root, "json-example"); Directory.CreateDirectory(folder);
        var settingsFile = Path.Combine(folder, "settings.json");
        var contextFile = Path.Combine(folder, "context.json");
        var eventsFile = Path.Combine(folder, "events.json");
        foreach (var name in new[] { "settings.json", "context.json", "events.json" })
        {
            using var source = assembly.GetManifestResourceStream("CompleteDriverUsage." + name)!;
            using var target = File.Create(Path.Combine(folder, name)); source.CopyTo(target);
        }
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); }
        void Save(string file, JsonNode data) => File.WriteAllText(file, data.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var settings = JsonNode.Parse(File.ReadAllText(settingsFile))!.AsObject();
        settings["serviceAddress"] = "tls://localhost:" + port; settings["machineId"] = machine.ToString();
        settings["machineName"] = "JSON CNC"; settings["driverKey"] = key; settings["caCertificateFile"] = ca;
        settings["queueDirectory"] = "queue"; Save(settingsFile, settings);
        var context = JsonNode.Parse(File.ReadAllText(contextFile))!.AsObject();
        var expectedFields = typeof(MachiningContext).GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).ToHashSet();
        Check(context.Select(p => p.Key).ToHashSet().SetEquals(expectedFields), "context.json contains every active MachiningContext property");
        Check(typeof(MachiningContext).GetProperties().Where(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType).IsEnum).All(p => context[JsonNamingPolicy.CamelCase.ConvertName(p.Name)] is null || context[JsonNamingPolicy.CamelCase.ConvertName(p.Name)]!.GetValueKind() == JsonValueKind.Number), "All context enum fields use numeric values");
        Check(context["partMaterialDesignation"]!.GetValue<string>() == "Stainless Steel" && context["toolTypeDesignation"]!.GetValue<string>() == "Face mill" && context["toolMaterialDesignation"]!.GetValue<string>() == "Cemented carbide", "Material and tool designations are complete and in English");
        context["programName"] = "FROM-JSON.NC"; context["toolDiameterMm"] = 8.25; context["stockXYMm"] = 1.5;
        Save(contextFile, context);
        EventOccurrence Occurrence(JsonNode? entry) => entry!["occurrence"]!.Deserialize<EventOccurrence>(MachiningContractJson.Options);
        var baseline = JsonNode.Parse(File.ReadAllText(eventsFile))!.AsObject();
        Check(baseline["events"]!.AsArray().All(e => e!["occurrence"]!.GetValueKind() == JsonValueKind.Number), "All scenario occurrence fields use numeric enum identifiers");
        foreach (var node in baseline["events"]!.AsArray()) node!["delaySeconds"] = 0;
        baseline["events"]!.AsArray().First(e => Occurrence(e) == EventOccurrence.SpindleAdjusted)!["delaySeconds"] = 0.2;
        void WriteEvents(JsonObject data) => Save(eventsFile, data);
        WriteEvents(baseline);
        string? credential = key;
        ProcessStartInfo Start(params string[] arguments)
        {
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            start.ArgumentList.Add(assembly.Location); start.ArgumentList.Add("--settings"); start.ArgumentList.Add(settingsFile);
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            // The JSON file owns all connection fields. Only this test's rejected-key
            // case overrides credentials; no developer/machine environment is inherited.
            foreach (var name in new[] { "MACHININGMONITOR_API_KEY", "MACHININGMONITOR_TLS_CA", "MACHININGMONITOR_MACHINE_ID", "MACHININGMONITOR_MACHINE_NAME", "MACHININGMONITOR_SERVICE_URL", "MACHININGMONITOR_QUEUE_HOME", "MACHININGMONITOR_SETTINGS_FILE" }) start.Environment.Remove(name);
            if (credential is not null) start.Environment["MACHININGMONITOR_API_KEY"] = credential;
            return start;
        }
        async Task<(int Code, string Output)> Execute(params string[] arguments)
        {
            using var process = Process.Start(Start(arguments))!; process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            try { await process.WaitForExitAsync(timeout.Token); } catch { process.Kill(true); throw; }
            return (process.ExitCode, await output + await error);
        }
        long Tail() => inbox.ReadAfter(0, 1000).LastOrDefault().Ordinal;
        MachiningEvent[] Events(long tail) => inbox.ReadAfter(tail, 1000).Where(p => p.Message.Kind == "event").Select(p => JsonSerializer.Deserialize<MachiningEvent>(p.Message.Payload, MessageEnvelope.Json)!).ToArray();
        var help = await Execute("--help"); Check(help.Code == 0 && help.Output.Contains("--recover-only"), "Example explains file playback and recovery options");
        var invalid = await Execute("--no-wait", "--machine", "not-a-guid"); Check(invalid.Code != 0 && invalid.Output.Contains("machine GUID"), "Invalid connection configuration is diagnosed");
        credential = new string('x', 64);
        var rejected = await Execute("--no-wait"); Check(rejected.Code != 0 && rejected.Output.Contains("AUTHENTICATION REJECTED (401)") && !rejected.Output.Contains(credential), "Wrong Driver key gives an actionable 401 diagnostic");
        credential = key;
        foreach (var abort in new[] { false, true })
        {
            var scenario = baseline.DeepClone().AsObject();
            foreach (var e in scenario["events"]!.AsArray())
            {
                var name = Occurrence(e);
                if (name == EventOccurrence.ExecutionCompleted) e!["enabled"] = !abort;
                if (name == EventOccurrence.ExecutionAborted) e!["enabled"] = abort;
            }
            WriteEvents(scenario); var tail = Tail();
            var result = await Execute("--no-wait"); if (result.Code != 0) throw new Exception(result.Output);
            var events = Events(tail);
            Check(events.Length == 20, "JSON sequence sends all Driver event types and exactly one start/end status triple");
            Check(events[0].Occurrence == EventOccurrence.ExecutionStarted && events[1].Value!.Value.GetInt32() == 2 && events[2].Value!.Value.GetInt32() == 3, "First JSON triple is sent once as Running/Machining");
            Check(events[^3].Occurrence == (abort ? EventOccurrence.ExecutionAborted : EventOccurrence.ExecutionCompleted) && events[^3].Value is null && events[^2].Value!.Value.GetInt32() == 1 && events[^1].Value!.Value.GetInt32() == 1, "Enabled final outcome and both Idle companions come from the JSON sequence");
            Check(events.Select(e => e.Sequence).SequenceEqual(Enumerable.Range(1, 20).Select(i => (long)i)) && events.Select(e => e.EventId).Distinct().Count() == 20, "JSON events share the SDK sequence allocator and unique identities");
            var initial = events[0].Value!.Value.Deserialize<MachiningContext>(MachiningContractJson.Options)!;
            Check(initial.ProgramName == "FROM-JSON.NC" && initial.ToolDiameterMm == 8.25 && initial.StockXYMm == 1.5, "Initial context uses edited JSON machining data");
            Check(initial.MachineId == machine && initial.ContextId != Guid.Empty && initial.DriverSessionId != Guid.Empty && initial.ExecutionId == events[0].ExecutionId && initial.OccurredAtUtc.Year > 2000, "Runtime replaces template identity/date placeholders");
            Check((events[3].OccurredAtUtc - events[2].OccurredAtUtc).TotalSeconds >= 0.19, "Configured fractional delay occurs before the ordinary event");
            Check(events.Take(3).Select(e => e.OccurredAtUtc).Distinct().Count() == 1 && events.TakeLast(3).Select(e => e.OccurredAtUtc).Distinct().Count() == 1, "Zero-delay lifecycle companions share their boundary timestamp");
            Check(!result.Output.Contains(key, StringComparison.Ordinal), "Protocol logs do not expose the Driver key");
            Check(new[]{"Connection settings:","Service: tls://","Local durable queue:","Initial context:","Event sequence:","NEXT:"}.All(text=>!result.Output.Contains(text,StringComparison.Ordinal)), "Example hides setup paths, machine identity and upcoming-event diagnostics");
            if(!abort)
            {
                // Export the actual accepted example events with the service writer,
                // then open that recording with the standalone Windows PowerShell reader.
                var recordingJournal=new RecordingJournal(Microsoft.Extensions.Options.Options.Create(new MachiningMonitor.Service.IngestionOptions{DataDirectory=Path.Combine(root,"data")}));
                using(var wait=new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                    while(recordingJournal.Messages(machine,events[0].ExecutionId!).Count<20)await Task.Delay(50,wait.Token);
                var exported=Path.Combine(folder,"service-recording");Directory.CreateDirectory(exported);
                RecordingArtifacts.Write(new ExecutionRecording{MachineId=machine,MachineName="JSON CNC",ExecutionId=events[0].ExecutionId!,DriverSessionId=events[0].DriverSessionId,StartEventId=events[0].EventId,DriverStartedAtUtc=events[0].OccurredAtUtc,CaptureStartedAtUtc=events[0].OccurredAtUtc,DriverEndedAtUtc=events[^3].OccurredAtUtc,State="completed",DurationSeconds=300,Folder=exported},new MachineRecordingConfiguration{Mode="AUDIO"},recordingJournal);
                var solution=Directory.GetCurrentDirectory();while(!File.Exists(Path.Combine(solution,"MachiningMonitor.slnx")))solution=Directory.GetParent(solution)!.FullName;
                var reader=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var argument in new[]{"-NoProfile","-File",Path.Combine(solution,"tests/RecordingManager.Checks/Test-ServiceEvents.ps1"),"-RecordingFolder",exported,"-SolutionRoot",solution})reader.ArgumentList.Add(argument);
                using var reading=Process.Start(reader)!;var output=reading.StandardOutput.ReadToEndAsync();var error=reading.StandardError.ReadToEndAsync();
                await reading.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                var diagnostics=await output+await error;if(reading.ExitCode!=0)throw new Exception(diagnostics);
                Check(true,"Standalone PowerShell opens an actual CompleteDriverUsage service export, including ContextChanged");
            }
        }
        var saved = JsonNode.Parse(File.ReadAllText(settingsFile))!;
        Check(saved["driverKey"]!.GetValue<string>() == key && saved["machineId"]!.GetValue<Guid>() == machine, "Editable connection fields persist beside the scenario files");
        // Disable all but two ordinary events, edit their values and swap their order.
        var subset = baseline.DeepClone().AsObject(); var entries = subset["events"]!.AsArray();
        for (var i = 3; i < entries.Count - 4; i++) entries[i]!["enabled"] = false;
        var feed = entries.First(e => Occurrence(e) == EventOccurrence.FeedAdjusted)!;
        var measure = entries.First(e => Occurrence(e) == EventOccurrence.ToolMeasurement)!;
        feed["enabled"] = true; feed["value"] = 98; measure["enabled"] = true; measure["value"]!["toolDiameterMm"] = 77;
        var feedIndex = entries.IndexOf(feed); var measureIndex = entries.IndexOf(measure);
        var swappedFeed = feed.DeepClone(); var swappedMeasure = measure.DeepClone(); entries[feedIndex] = swappedMeasure; entries[measureIndex] = swappedFeed;
        WriteEvents(subset); credential = null; var subsetTail = Tail(); var subsetResult = await Execute("--no-wait");
        if (subsetResult.Code != 0) throw new Exception(subsetResult.Output);
        var subsetEvents = Events(subsetTail);
        Check(subsetEvents.Length == 8 && subsetEvents[3].Occurrence == EventOccurrence.ToolMeasurement && subsetEvents[3].Value!.Value.GetProperty("toolDiameterMm").GetDouble() == 77 && subsetEvents[4].Value!.Value.GetDouble() == 98, "Edited values, enabled flags and file order control playback without code changes");
        // Validate complete files before sending ANY event, rather than discovering a
        // bad final boundary only after a recording has already started.
        foreach (var broken in new[] { "boundary", "delay", "quality", "value" })
        {
            var scenario = baseline.DeepClone().AsObject();
            if (broken == "boundary") scenario["events"]![1]!["value"] = 3;
            if (broken == "delay") scenario["events"]![3]!["delaySeconds"] = -1;
            if (broken == "quality") scenario["events"]![3]!["occurrence"] = (int)EventOccurrence.QualityClassificationChanged;
            if (broken == "value") scenario["events"]![3]!["value"] = 999;
            WriteEvents(scenario); var tail = Tail(); var result = await Execute("--no-wait");
            Check(result.Code != 0 && Events(tail).Length == 0, "Invalid " + broken + " scenario is rejected before execution start");
        }
        // A real final wait: keep stdin open and prove the process stays alive after
        // the final batch, while all six lifecycle events have already been accepted.
        var boundaries = baseline.DeepClone().AsObject();
        for (var i = 3; i < boundaries["events"]!.AsArray().Count - 4; i++) boundaries["events"]![i]!["enabled"] = false;
        WriteEvents(boundaries); var waitTail = Tail();
        using (var process = Process.Start(Start())!)
        {
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var output = Task.Run(async () => { while (await process.StandardOutput.ReadLineAsync() is { } line) if (line.Contains("Sequence finished.")) finished.TrySetResult(); });
            var error = process.StandardError.ReadToEndAsync();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Check(!process.HasExited && Events(waitTail).Length == 6 && Events(waitTail)[^3].Occurrence == EventOccurrence.ExecutionCompleted, "Application waits for a key only after the end and Idle events have arrived");
            await process.StandardInput.WriteLineAsync(); process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); await output;
            Check(process.ExitCode == 0, "Final key releases the connection and exits successfully: " + await error);
        }
        // Cancellation during a long event delay exercises q/Ctrl+C and the native
        // close adapter without closing the test runner's actual console window.
        WriteEvents(baseline);
        foreach (var windowClosing in new[] { false, true })
        {
            var delayed = baseline.DeepClone().AsObject(); delayed["events"]![3]!["delaySeconds"] = 30; WriteEvents(delayed);
            var tail = Tail();
            var settingsType = assembly.GetType("CompleteDriverUsage.ExampleSettings")!;
            var runSettings = Activator.CreateInstance(settingsType, new object?[] { new Uri("tls://localhost:" + port), machine, "Cancellation test", key, Path.Combine(root, windowClosing ? "json-window-close" : "json-cancel"), ca, contextFile, eventsFile, false, false, false })!;
            using var cancellation = new CancellationTokenSource();
            var run = (Task)typeof(CompleteDriverUsage.Program).GetMethod("RunAsync", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { runSettings, cancellation.Token })!;
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                while (!Events(tail).Any(e => e.Occurrence == EventOccurrence.ExecutionStarted)) await Task.Delay(10, timeout.Token);
            var closeType = assembly.GetType("CompleteDriverUsage.ConsoleWindowCloseHandler")!;
            using var closeGuard = (IDisposable)Activator.CreateInstance(closeType, cancellation)!;
            Task<bool>? signal = null;
            if (windowClosing) signal = Task.Run(() => (bool)closeType.GetMethod("HandleSignal", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(closeGuard, new object[] { (uint)2 })!);
            else cancellation.Cancel();
            try { await run; } catch (OperationCanceledException) { }
            finally { closeType.GetMethod("Complete")!.Invoke(closeGuard, null); }
            if (signal is not null) Check(await signal, "Console window close signal is handled");
            var ended = Events(tail);
            Check(ended.Length == 6 && ended[^3].Occurrence == EventOccurrence.ExecutionCompleted && ended[^2].Value!.Value.GetInt32() == 1 && ended[^1].Value!.Value.GetInt32() == 1, "Early " + (windowClosing ? "window close" : "cancellation") + " during JSON delay sends one complete final triple");
        }
        WriteEvents(baseline);
    }
}
