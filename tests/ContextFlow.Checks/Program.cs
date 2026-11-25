using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Driver.Client;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Persistence;
using MachiningMonitor.Service.Recording;
using Microsoft.Extensions.Options;
using Microsoft.Data.Sqlite;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

var root = Path.Combine(Path.GetTempPath(), "MachiningMonitor-ContextFlow-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var machine = Guid.NewGuid(); var driver = Guid.NewGuid(); var contextId = Guid.NewGuid();
    var execution = Guid.NewGuid().ToString("N"); var at = DateTimeOffset.UtcNow.AddMinutes(-1);
    var initial = new MachiningContext
    {
        ContextId = contextId, MachineId = machine, DriverSessionId = driver, ExecutionId = execution,
        Sequence = 1, OccurredAtUtc = at, ProgramName = "TEST.NC", Operator = "Operador A",
        Tool = "T01", ToolType = ToolType.EndMill, PartMaterial = WorkpieceMaterial.Steel, Strategy = MachiningStrategy.Roughing, QualityClassification = QualityClassification.Good, ProgrammedFeedMmPerMin = 1000
    };
    MachiningEvent Event(EventOccurrence occurrence, long sequence, int seconds, object? value) => new()
    {
        EventId = Guid.NewGuid(), MachineId = machine, DriverSessionId = driver, ExecutionId = execution,
        ContextId = contextId, Sequence = sequence, OccurredAtUtc = at.AddSeconds(seconds),
        ProgramName = "TEST.NC", Occurrence = occurrence,
        Value = value is null ? null : JsonSerializer.SerializeToElement(value, MessageEnvelope.Json)
    };
    var empty = new MachiningContext { ContextId=Guid.NewGuid(),MachineId=machine,DriverSessionId=driver,OccurredAtUtc=at };
    foreach(var field in typeof(MachiningContext).GetProperties().Where(p=>Nullable.GetUnderlyingType(p.PropertyType)?.IsEnum==true))
        Check(field.GetValue(empty) is not null && Convert.ToInt32(field.GetValue(empty))==0, "Enum default must be zero: "+field.Name);
    var start = Event(EventOccurrence.ExecutionStarted, 1, 0, initial);
    await using (var driverClient = new PersistentDriverClient(new DriverClientOptions
    {
        Host = "localhost", MachineId = machine, QueueDirectory = Path.Combine(root, "driver"),
        ApiKeyProvider = _ => ValueTask.FromResult(new string('x', 32))
    }))
    {
        var queued = driverClient.StartRecording(initial);
        Check(driverClient.GetDelivery(queued.StartMessageId)?.State == DeliveryState.Pending,
            "The start occurrence was not queued.");
        using var database = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(root, "driver", "driver.db"), Pooling = false }.ToString());
        database.Open();
        using var query = database.CreateCommand();
        query.CommandText = "SELECT Kind,Payload FROM Outbox";
        using var rows = query.ExecuteReader();
        Check(rows.Read() && rows.GetString(0) == "event", "The Driver queued a standalone context.");
        using var queuedJson = JsonDocument.Parse(rows.GetString(1));
        Check(queuedJson.RootElement.GetProperty("occurrence").ValueKind == JsonValueKind.Number && queuedJson.RootElement.GetProperty("occurrence").GetInt32() == (int)EventOccurrence.ExecutionStarted, "The Driver must queue numeric occurrence values.");
        Check(queuedJson.RootElement.GetProperty("value").GetProperty("qualityClassification").GetInt32() == 4 && queuedJson.RootElement.GetProperty("value").GetProperty("toolType").GetInt32() == (int)ToolType.EndMill, "The Driver initial context must contain numeric enums.");
        Check(queuedJson.RootElement.GetProperty("notes").ValueKind == JsonValueKind.String && queuedJson.RootElement.TryGetProperty("contextId", out _), "The Driver event must retain its contract fields.");
        var queuedStart = JsonSerializer.Deserialize<MachiningEvent>(rows.GetString(1), MessageEnvelope.Json)!;
        Check(queuedStart.Occurrence == EventOccurrence.ExecutionStarted &&
            queuedStart.Value?.ValueKind == JsonValueKind.Object && ContractValidator.Validate(queuedStart).Count == 0,
            "The queued start does not contain a valid initial context.");
        var statuses=new List<MachiningEvent>();
        while(rows.Read())statuses.Add(JsonSerializer.Deserialize<MachiningEvent>(rows.GetString(1),MachiningContractJson.Options)!);
        Check(statuses.Count==2&&statuses[0].Occurrence==EventOccurrence.MachineStateChanged&&statuses[1].Occurrence==EventOccurrence.MachineActivityChanged,"Start must include two atomic status events.");
        Check(statuses.All(e=>e.OccurredAtUtc==queuedStart.OccurredAtUtc),"Atomic statuses must share the boundary timestamp.");
        var startSnapshot = queuedStart.Value!.Value.Deserialize<MachiningContext>(MachiningContractJson.Options)!;
        Check(startSnapshot.MachineState == MachineState.Running && startSnapshot.MachineActivity == MachineActivity.Machining, "Start snapshot must contain Running/Machining.");
        rows.Close();
        Check(driverClient.StartRecording(initial).StartMessageId == queued.StartMessageId, "Retrying start changed its identity.");
        driverClient.EnqueueEvent(Event(EventOccurrence.FeedAdjusted, 4, 3, 120));
        driverClient.EnqueueEvent(Event(EventOccurrence.ToolChange, 5, 5, new { tool = "T02" }));
        var ended = driverClient.StopRecording(execution, at.AddSeconds(10));
        Check(driverClient.StopRecording(execution, at.AddSeconds(10)) == ended, "Retrying completion changed its identity.");
        query.CommandText = "SELECT Payload FROM Outbox ORDER BY Ordinal";
        using var allRows = query.ExecuteReader();
        var boundaries = new List<MachiningEvent>();
        while (allRows.Read()) boundaries.Add(JsonSerializer.Deserialize<MachiningEvent>(allRows.GetString(0), MachiningContractJson.Options)!);
        Check(boundaries.Count == 8 && boundaries[5].Occurrence == EventOccurrence.ExecutionCompleted && boundaries[6].Occurrence==EventOccurrence.MachineStateChanged && boundaries[7].Occurrence==EventOccurrence.MachineActivityChanged, "Completion must retain its full context and two atomic statuses.");
        Check(boundaries[5].Value is null,"ExecutionCompleted.Value must be null.");
        using var readCurrent=database.CreateCommand();readCurrent.CommandText="SELECT Payload FROM CurrentContexts WHERE Execution=$execution";readCurrent.Parameters.AddWithValue("$execution",execution);
        var final=JsonSerializer.Deserialize<MachiningContext>((string)readCurrent.ExecuteScalar()!,MachiningContractJson.Options)!;
        Check(final.MachineState == MachineState.Idle && final.MachineActivity == MachineActivity.Idle && final.Tool == "T02" && final.FeedOverridePercent == 120, "Final snapshot lost the current tool/feed or Idle states.");
        Check(ContractValidator.Validate(boundaries[5]).Count == 0, "Final context must match the event envelope.");
        Check(boundaries.Select(e => e.Sequence).SequenceEqual(Enumerable.Range(1,8).Select(n=>(long)n)), "Boundary and atomic status sequences must remain ordered without collisions.");
        allRows.Close();
        var abortedContext = JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(initial, MachiningContractJson.Options), MachiningContractJson.Options)!;
        abortedContext.ExecutionId = "aborted-" + execution; abortedContext.ContextId = Guid.NewGuid();
        driverClient.StartRecording(abortedContext);
        var abortId = driverClient.AbortRecording(abortedContext.ExecutionId, at.AddSeconds(20));
        Check(driverClient.AbortRecording(abortedContext.ExecutionId, at.AddSeconds(20)) == abortId, "Retrying abort changed its identity.");
        using var abortedRows = query.ExecuteReader();
        var abortedEvents = new List<MachiningEvent>();
        while (abortedRows.Read()) abortedEvents.Add(JsonSerializer.Deserialize<MachiningEvent>(abortedRows.GetString(0), MachiningContractJson.Options)!);
        Check(abortedEvents.Count == 14 && abortedEvents[11].Occurrence == EventOccurrence.ExecutionAborted && abortedEvents[12].Occurrence==EventOccurrence.MachineStateChanged && abortedEvents[13].Occurrence==EventOccurrence.MachineActivityChanged, "Abort must include complete context and atomic Idle statuses.");
        Check(abortedEvents[11].Value is null,"ExecutionAborted.Value must be null.");
        readCurrent.Parameters["$execution"].Value=abortedContext.ExecutionId;
        var aborted=JsonSerializer.Deserialize<MachiningContext>((string)readCurrent.ExecuteScalar()!,MachiningContractJson.Options)!;
        Check(aborted.MachineState == MachineState.Idle && aborted.MachineActivity == MachineActivity.Idle, "Abort must carry both Idle states.");
    }
    var restartQueue = Path.Combine(root,"restart-driver");
    var restartOptions = new DriverClientOptions { Host="localhost",MachineId=machine,QueueDirectory=restartQueue,ApiKeyProvider=_=>ValueTask.FromResult(new string('x',32)) };
    await using(var firstClient=new PersistentDriverClient(restartOptions))
    {
        firstClient.StartRecording(initial);
        firstClient.EnqueueEvent(Event(EventOccurrence.FeedAdjusted,4,3,120));
        firstClient.EnqueueEvent(Event(EventOccurrence.ToolChange,5,5,new{tool="T02"}));
        using var database=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(restartQueue,"driver.db"),Pooling=false}.ToString());
        database.Open();using var mark=database.CreateCommand();mark.CommandText="UPDATE Outbox SET State='Delivered',DeliveredAt='2000-01-01T00:00:00.0000000+00:00' WHERE Sequence IN (4,5)";mark.ExecuteNonQuery();
        Check(firstClient.PurgeDeliveredBefore(DateTimeOffset.UtcNow)==2,"Delivered intermediate receipts must be purgeable.");
    }
    await using(var restoredClient=new PersistentDriverClient(restartOptions))
    {
        var id=restoredClient.StopRecording(execution,at.AddSeconds(10));
        using var database=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(restartQueue,"driver.db"),Pooling=false}.ToString());
        database.Open();using var read=database.CreateCommand();read.CommandText="SELECT Payload FROM Outbox WHERE MessageId=$id";read.Parameters.AddWithValue("$id",id.ToString("D"));
        var item=JsonSerializer.Deserialize<MachiningEvent>((string)read.ExecuteScalar()!,MachiningContractJson.Options)!;
        Check(item.Value is null,"Restored completion must still have null Value.");
        read.CommandText="SELECT Payload FROM CurrentContexts WHERE Execution=$execution";read.Parameters.AddWithValue("$execution",execution);
        var restored=JsonSerializer.Deserialize<MachiningContext>((string)read.ExecuteScalar()!,MachiningContractJson.Options)!;
        Check(restored.Tool=="T02"&&restored.FeedOverridePercent == 120,"Restart/purge must not discard the latest final context.");
    }
    var limitedQueue=Path.Combine(root,"limited-driver");
    await using(var limited=new PersistentDriverClient(new DriverClientOptions{Host="localhost",MachineId=machine,QueueDirectory=limitedQueue,MaximumPendingMessages=2,ApiKeyProvider=_=>ValueTask.FromResult(new string('x',32))}))
    {
        var rejected=false;try{limited.StartRecording(initial);}catch(DriverQueueFullException){rejected=true;}
        Check(rejected,"Insufficient capacity must reject the entire lifecycle group.");
        using var database=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(limitedQueue,"driver.db"),Pooling=false}.ToString());
        database.Open();using var count=database.CreateCommand();count.CommandText="SELECT COUNT(*) FROM Outbox";
        Check((long)count.ExecuteScalar()! == 0,"Failed lifecycle group must not leave partial rows.");
    }
    var feed = Event(EventOccurrence.FeedAdjusted, 4, 3, 120);
    var tool = Event(EventOccurrence.ToolChange, 5, 5, new { tool = "T02" });
    var operatorChange = Event(EventOccurrence.ContextChanged, 4, 7, new { @operator = "Operador B", toolHeightMm = (double?)null });
    var completion = Event(EventOccurrence.ExecutionCompleted, 5, 9, null);
    foreach (var item in new[] { start, feed, tool, operatorChange, completion })
        Check(ContractValidator.Validate(item).Count == 0, "Event validation failed: " + item.Occurrence);
    Check(ContractValidator.Validate(Event(EventOccurrence.ExecutionStarted, 9, 0, null)).ContainsKey("Value"),
        "Start without an initial context was accepted.");
    var current = ContextProjection.Initial(start);
    current = ContextProjection.Advance(current, feed)!;
    Check(current.FeedOverridePercent == 120, "Feed projection failed.");
    current = ContextProjection.Advance(current, tool)!;
    Check(current.Tool == "T02", "Tool projection failed.");
    current = ContextProjection.Advance(current, operatorChange)!;
    Check(current.Operator == "Operador B", "Operator projection failed.");

    foreach (var occurrence in Enum.GetValues<EventOccurrence>())
    {
        var item = Event(occurrence, 10, 8, null);
        var json = JsonSerializer.SerializeToElement(item, MachiningContractJson.Options);
        Check(json.GetProperty("occurrence").ValueKind == JsonValueKind.Number && json.GetProperty("occurrence").GetInt32() == (int)occurrence, "Every occurrence must be written as a number.");
        var restored = json.Deserialize<MachiningEvent>(MachiningContractJson.Options)!;
        Check(json.EnumerateObject().Count() == typeof(MachiningEvent).GetProperties().Length && typeof(MachiningEvent).GetProperties().All(p => Equals(p.GetValue(item), p.GetValue(restored))), "All event properties must preserve their values and declared types.");
        Check(restored.Occurrence == occurrence && restored.EventId == item.EventId && restored.Value is null && json.GetProperty("value").ValueKind == JsonValueKind.Null && json.GetProperty("notes").ValueKind == JsonValueKind.Null, "Event round trip must retain enum types, identities and null fields.");
    }
    foreach (var item in new[] {
        Event(EventOccurrence.QualityClassificationChanged, 6, 6, QualityClassification.Good),
        Event(EventOccurrence.MachineStateChanged, 7, 7, MachineState.Running),
        Event(EventOccurrence.MachineActivityChanged, 8, 8, MachineActivity.Machining) })
    {
        using var frame = new MemoryStream();
        await SocketProtocol.WriteAsync(frame, SocketMessage.Create("event", Guid.NewGuid(), item), default);
        frame.Position = 0;
        var wire = await SocketProtocol.ReadAsync(frame, default);
        Check(wire.Payload.GetProperty("occurrence").ValueKind == JsonValueKind.Number && wire.Payload.GetProperty("value").ValueKind == JsonValueKind.Number, "Driver frame must preserve numeric enum occurrence and value.");
        var received = wire.Payload.Deserialize<MachiningEvent>(MachiningContractJson.Options)!;
        Check(ContractValidator.Validate(received).Count == 0, "The Service must accept numeric state and classification values.");
        var stored = EventRecord.FromContract(received);
        Check(received.Occurrence switch
        {
            EventOccurrence.QualityClassificationChanged => stored.Classification == QualityClassification.Good,
            EventOccurrence.MachineStateChanged => stored.State == MachineState.Running,
            _ => stored.Activity == MachineActivity.Machining
        }, "Numeric enum values must also populate the SQL event columns correctly.");
        current = ContextProjection.Advance(current, received) ?? current;
    }
    Check(current.QualityClassification == QualityClassification.Good && current.MachineState == MachineState.Running && current.MachineActivity == MachineActivity.Machining, "Numeric event values must update the typed context.");
    var journal = new RecordingJournal(Options.Create(new IngestionOptions { DataDirectory = root }));
    journal.SaveContext(ContextProjection.Initial(start));
    foreach (var item in new[] { start, feed, tool, operatorChange, completion })
        journal.SaveMessage(MessageEnvelope.Create(item, "check"), execution);
    var initialStatuses = LifecycleEvents.StatusChanges(start, 2, 3);
    foreach (var item in initialStatuses)
        journal.SaveMessage(MessageEnvelope.Create(item, "check"), execution);
    var beforeStart = Event(EventOccurrence.MachineStateChanged, 0, -1, MachineState.Idle);
    journal.SaveMessage(MessageEnvelope.Create(beforeStart, "check"), execution);
    var recording = new ExecutionRecording
    {
        MachineId = machine, DriverSessionId = driver, ExecutionId = execution, StartEventId = start.EventId,
        DriverStartedAtUtc = at, CaptureStartedAtUtc = at.AddMilliseconds(500), DurationSeconds = 10,
        State = "completed", Folder = root
    };
    RecordingArtifacts.Write(recording, new MachineRecordingConfiguration(), journal);
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contexts.json")));
    var entries = document.RootElement.GetProperty("contexts").EnumerateArray().ToArray();
    Check(entries.Length == 1 && entries[0].GetProperty("timestamp_seconds").GetDouble() == 0,
        "contexts.json must contain only the initial context.");
    using var events = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "events.json")));
    var changes = events.RootElement.GetProperty("annotations").EnumerateArray().ToArray();
    foreach (var status in initialStatuses)
    {
        var exported = changes.Single(e => e.GetProperty("id").GetString() == status.EventId.ToString());
        Check(status.Simulation == 0 && exported.GetProperty("timestamp_seconds").GetDouble() == 0,
            "Real initial Running/Machining events must be exported at playback zero despite capture startup delay.");
        Check(exported.GetProperty("driver").GetProperty(nameof(MachiningEvent.OccurredAtUtc)).GetDateTimeOffset() == at,
            "Anchoring playback must not alter the original Driver event timestamp.");
    }
    Check(!changes.Any(e => e.GetProperty("id").GetString() == beforeStart.EventId.ToString()),
        "Unrelated events before execution start must not be included in the recording.");
    Check(changes.Any(e => e.GetProperty("occurrence").GetString() == "FeedAdjusted") &&
        changes.Any(e => e.GetProperty("occurrence").GetString() == "ContextChanged"),
        "The events needed for dynamic context projection were not exported.");
    // New format: complete snapshots, with no independent lifecycle status events.
    var startFull = LifecycleContexts.ForEvent(initial, start);
    foreach(var redundant in LifecycleEvents.StatusChanges(start,2,3))
        Check(ContextProjection.Advance(startFull,redundant) is null,"Redundant initial atomic status must not create another context.");
    var changedState=Event(EventOccurrence.MachineStateChanged,40,5,MachineState.Paused);
    Check(ContextProjection.Advance(startFull,changedState)?.MachineState==MachineState.Paused,"A real state change must still create a new context.");
    var finalEvent = Event(EventOccurrence.ExecutionCompleted, 8, 9, null);
    var latest = ContextProjection.Advance(startFull, feed)!;
    latest = ContextProjection.Advance(latest, tool)!;
    var finalFull = LifecycleContexts.ForEvent(latest, finalEvent);
    finalEvent.ContextId = finalFull.ContextId;
    finalEvent.Value = JsonSerializer.SerializeToElement(finalFull, MachiningContractJson.Options);
    Check(ContractValidator.Validate(finalEvent).Count==0, "New final snapshot validation failed.");
    var projected = ContextProjection.Advance(latest, finalEvent)!;
    foreach(var redundant in LifecycleEvents.StatusChanges(finalEvent,9,10))
        Check(ContextProjection.Advance(projected,redundant) is null,"Redundant final atomic status must not create another context.");
    Check(projected.MachineState==MachineState.Idle && projected.MachineActivity==MachineActivity.Idle && projected.Tool=="T02" && projected.FeedOverridePercent == 120, "Service must project the complete final snapshot.");
    journal.SaveContext(projected);
    Check(journal.Context(machine,driver,finalEvent.OccurredAtUtc)?.MachineState==MachineState.Idle &&
        journal.Context(machine,driver,at)?.MachineState==MachineState.Running,
        "The final snapshot must persist without replacing or being ignored as the initial context.");
    var newEvents = new System.Text.Json.Nodes.JsonArray();
    foreach(var item in new[]{start,feed,tool,finalEvent}) newEvents.Add(new System.Text.Json.Nodes.JsonObject {
        ["id"]=item.EventId.ToString(),["timestamp_seconds"]=(item.OccurredAtUtc-at).TotalSeconds,["occurrence"]=item.Occurrence.ToString(),["value"]=System.Text.Json.Nodes.JsonNode.Parse(item.Value!.Value.GetRawText())});
    var timeline=MachiningMonitor.Core.RecordingTimeline.Build("web-test",RecordingArtifacts.Context(initial,machine),newEvents);
    var web=MachiningMonitor.Core.RecordingTimeline.At(timeline,10)["contract"]!.Deserialize<MachiningContext>(MachiningContractJson.Options)!;
    Check(web.MachineState==MachineState.Idle && web.MachineActivity==MachineActivity.Idle && web.Tool=="T02" && web.FeedOverridePercent == 120,"Web manager must project new full boundary snapshots.");
    var modernExecution="modern-"+execution;
    var modernInitial=JsonSerializer.Deserialize<MachiningContext>(JsonSerializer.Serialize(startFull,MachiningContractJson.Options),MachiningContractJson.Options)!;
    modernInitial.ContextId=Guid.NewGuid();modernInitial.ExecutionId=modernExecution;
    var modernStart=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=driver,Sequence=20,OccurredAtUtc=at,ExecutionId=modernExecution,ContextId=modernInitial.ContextId,Occurrence=EventOccurrence.ExecutionStarted};
    modernStart.Value=JsonSerializer.SerializeToElement(LifecycleContexts.ForEvent(modernInitial,modernStart),MachiningContractJson.Options);
    var modernEnd=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=driver,Sequence=23,OccurredAtUtc=at.AddSeconds(9),ExecutionId=modernExecution,ContextId=modernInitial.ContextId,Occurrence=EventOccurrence.ExecutionCompleted};
    modernEnd.Value=JsonSerializer.SerializeToElement(LifecycleContexts.ForEvent(finalFull,modernEnd),MachiningContractJson.Options);
    journal.SaveContext(ContextProjection.Initial(modernStart));
    journal.SaveMessage(MessageEnvelope.Create(modernStart,"check"),modernExecution);
    journal.SaveMessage(MessageEnvelope.Create(modernEnd,"check"),modernExecution);
    var modernFolder=Path.Combine(root,"modern-recording");Directory.CreateDirectory(modernFolder);
    RecordingArtifacts.Write(new ExecutionRecording{MachineId=machine,DriverSessionId=driver,ExecutionId=modernExecution,StartEventId=modernStart.EventId,DriverStartedAtUtc=at,CaptureStartedAtUtc=at.AddMilliseconds(500),DurationSeconds=10,State="completed",Folder=modernFolder},new MachineRecordingConfiguration(),journal);
    using var modernJson=JsonDocument.Parse(File.ReadAllText(Path.Combine(modernFolder,"events.json")));
    var modernEvents=modernJson.RootElement.GetProperty("annotations").EnumerateArray().ToArray();
    Check(modernEvents.Length==2&&modernEvents[0].GetProperty("timestamp_seconds").GetDouble()==0&&modernEvents.All(e=>e.GetProperty("occurrence").GetString() is "ExecutionStarted" or "ExecutionCompleted"),"Modern recordings must contain only the two full boundary events, without generated status events.");
    Check(modernEvents[1].GetProperty("machine_state").GetString()=="idle"&&modernEvents[1].GetProperty("value").GetProperty("machineActivity").GetInt32()==1&&modernEvents[1].GetProperty("value").GetProperty("tool").GetString()=="T01","Modern recording export must retain final Idle state/activity and updated tool.");
    foreach(var status in LifecycleEvents.StatusChanges(modernStart,21,22).Concat(LifecycleEvents.StatusChanges(modernEnd,24,25)))
        journal.SaveMessage(MessageEnvelope.Create(status,"check"),modernExecution);
    RecordingArtifacts.Write(new ExecutionRecording{MachineId=machine,DriverSessionId=driver,ExecutionId=modernExecution,StartEventId=modernStart.EventId,DriverStartedAtUtc=at,CaptureStartedAtUtc=at.AddMilliseconds(500),DurationSeconds=10,State="completed",Folder=modernFolder},new MachineRecordingConfiguration(),journal);
    using var atomicJson=JsonDocument.Parse(File.ReadAllText(Path.Combine(modernFolder,"events.json")));
    var atomicRows=atomicJson.RootElement.GetProperty("annotations").EnumerateArray().ToArray();
    Check(atomicRows.Length==6&&atomicRows.Count(e=>e.GetProperty("occurrence").GetString()=="MachineStateChanged")==2&&atomicRows.Count(e=>e.GetProperty("occurrence").GetString()=="MachineActivityChanged")==2,"Both initial and final atomic state/activity events must be exported for the event list.");
    // Reproduce the simulator: rich Service-generated context, sparse Driver final payload.
    var rich=SimulationData.Create(machine,"PROGRAM-CHANGED.NC",driver,Guid.NewGuid(),execution,at,"M01");
    rich.MachineState=MachineState.Running;rich.MachineActivity=MachineActivity.Machining;
    rich.FeedOverridePercent=80;rich.SpindleOverridePercent=90;rich.ActualFeedMmPerMin=1038;rich.ActualSpindleRpm=1888;rich.SPowerPercent=80;rich.WPowerPercent=17;
    foreach(var ending in new[]{EventOccurrence.ExecutionCompleted,EventOccurrence.ExecutionAborted})
    {
        var sparse=new MachiningContext{ContextId=rich.ContextId,MachineId=machine,DriverSessionId=driver,OccurredAtUtc=at.AddSeconds(30),ExecutionId=execution,Sequence=50};
        var endOnly=new MachiningEvent{EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=driver,OccurredAtUtc=at.AddSeconds(30),ExecutionId=execution,ContextId=rich.ContextId,Sequence=50,ProgramName="STALE-PROGRAM.NC",Occurrence=ending};
        endOnly.Value=JsonSerializer.SerializeToElement(LifecycleContexts.ForEvent(sparse,endOnly),MachiningContractJson.Options);
        var kept=ContextProjection.Advance(rich,endOnly)!;
        var transport=new HashSet<string>{"ContextId","MachineId","DriverSessionId","Sequence","OccurredAtUtc","ExecutionId","Simulation","SchemaVersion","MachineState","MachineActivity"};
        foreach(var property in typeof(MachiningContext).GetProperties().Where(p=>!transport.Contains(p.Name)))
            Check(Equals(property.GetValue(rich),property.GetValue(kept)),ending+" reset field "+property.Name);
        Check(kept.MachineState==MachineState.Idle&&kept.MachineActivity==MachineActivity.Idle,"Final state/activity must be Idle.");
        endOnly.Value=null;
        var effective=ContextProjection.Advance(rich,endOnly) ?? rich;
        foreach(var status in LifecycleEvents.StatusChanges(endOnly,51,52)) effective=ContextProjection.Advance(effective,status) ?? effective;
        foreach(var property in typeof(MachiningContext).GetProperties().Where(p=>!transport.Contains(p.Name)))
            Check(Equals(property.GetValue(rich),property.GetValue(effective)),ending+" null Value/atomic flow reset "+property.Name);
        Check(effective.MachineState==MachineState.Idle&&effective.MachineActivity==MachineActivity.Idle,"Atomic final values must both be Idle.");
    }
    Console.WriteLine("PASS: complete/atomic contexts; SDK retries/queue/restart; legacy/new recording export; Service/Web projection; every machining value preserved on completion and abort despite sparse final payload.");
}
finally { Directory.Delete(root, true); }
