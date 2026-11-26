using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;
using MachiningMonitor.Core;

var checks = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; Console.WriteLine("PASS: " + message); }
var options = ContractOptions.ToJson();
Check(options["allOccurrences"]!.AsArray().Count == Enum.GetValues<EventOccurrence>().Length - 1 &&
    options["occurrences"]!.AsArray().All(option=>option!["id"]!.ToString()!=nameof(EventOccurrence.ContextChanged)), "Editor occurrences come from Contracts while preserving v366 authoring compatibility");
Check(options["qualities"]!.AsArray().Count == Enum.GetValues<QualityClassification>().Length, "Editor classifications come from the shared contract enum");
Check(typeof(PlaybackAnalysisRequest).Assembly == typeof(MachiningContext).Assembly, "Both applications use the playback DTO defined in Contracts");
var current = new MachiningContext { MachineId = Guid.NewGuid(), ContextId = Guid.NewGuid(), DriverSessionId = Guid.NewGuid(),
    OccurredAtUtc = DateTimeOffset.UnixEpoch, Sequence = 1, ExecutionId = "test", Operator = "Initial", ProgrammedFeedMmPerMin = 100,
    FeedOverridePercent = 100, ProgrammedSpindleRpm = 1000, SpindleOverridePercent = 100, 
    QualityClassification = QualityClassification.Unclassified, MachineState = MachineState.Idle, Tool = "T1" };
var legacy = RecordingContextAdapter.ToLegacy(current, current.MachineId); legacy["CustomLegacyField"] = "preserve";
Check(legacy["Parameters"]!["SpindleSpeed"]!.AsObject().ContainsKey("AdjustedRpm") && legacy["Parameters"]!["SpindleSpeed"]!["AdjustedRpm"] is null &&
    legacy["Parameters"]!["FeedRate"]!.AsObject().ContainsKey("AdjustedMmPerMin") && legacy["Parameters"]!["FeedRate"]!["AdjustedMmPerMin"] is null,"Legacy export preserves required null placeholders for PowerShell without reactivating canonical fields");
var annotations = new JsonArray
{
    new JsonObject { ["id"]="feed",["timestamp_seconds"]=1,["occurrence"]=nameof(EventOccurrence.FeedAdjusted),["value"]=120 },
    new JsonObject { ["id"]="quality",["timestamp_seconds"]=2,["occurrence"]=nameof(EventOccurrence.QualityClassificationChanged),["value"]="Good" },
    new JsonObject { ["id"]="operator",["timestamp_seconds"]=3,["occurrence"]=nameof(EventOccurrence.ContextChanged),["value"]=new JsonObject{["@unused"]=null} }
};
annotations[2]!["value"] = new JsonObject { ["operator"]="Updated" };
var projected = RecordingTimeline.Build("test", legacy, annotations);
Check(projected.Count == 4, "The common reducer builds one initial snapshot and one snapshot per actual change");
Check(RecordingValue.Number(RecordingTimeline.At(projected,1)["context"]!["Parameters"]!["FeedRate"]!["AdjustmentPercent"]) == 120, "Playback preserves the shared feed override percentage");
Check(RecordingTimeline.At(projected,2)["context"]!["QualityClassification"]!.ToString() == "Good", "Named classifications preserve their shared contract meaning");
Check(RecordingTimeline.At(projected,3)["context"]!["Operator"]!.ToString() == "Updated", "The common context patch updates the selected operator");
Check(RecordingTimeline.At(projected,3)["context"]!["CustomLegacyField"]!.ToString() == "preserve", "Legacy fields survive canonical context projection");
Check(legacy["Operator"]!.ToString() == "Initial", "Projection does not mutate the source context");
var extended = new JsonArray();
for (var index = 1; index <= 300; index++) extended.Add(new JsonObject { ["id"]="event-"+index,["timestamp_seconds"]=index,["occurrence"]=nameof(EventOccurrence.FeedAdjusted),["value"]=index%151 });
var compact = RecordingTimeline.Build("long-test", legacy, extended);
Check(compact.OfType<JsonObject>().Count(snapshot=>snapshot["context"] is not null)==3 && compact[1]!["contextChanges"] is not null,
    "Long event histories use bounded checkpoints and compact context deltas");
Check(RecordingValue.Number(RecordingTimeline.At(compact,300)["context"]!["Parameters"]!["FeedRate"]!["AdjustmentPercent"])==300%151,
    "Seeking beyond multiple checkpoints reconstructs the exact canonical context");
var fields = options["contextFields"]!.AsArray().OfType<JsonObject>().ToArray();
Check(fields.Any(field=>field["name"]!.ToString()=="operator"&&field["canPatch"]!.GetValue<bool>()) &&
    fields.Any(field=>field["name"]!.ToString()=="machineId"&&!field["canPatch"]!.GetValue<bool>()), "Editor patch choices reuse canonical editable field rules");
var root = Directory.GetCurrentDirectory();
while(!File.Exists(Path.Combine(root,"MachiningMonitor.slnx"))) root = Directory.GetParent(root)?.FullName ?? throw new Exception("Solution not found.");
var managerProject = await File.ReadAllTextAsync(Path.Combine(root,"MachiningMonitor.RecordingManager","MachiningMonitor.RecordingManager.csproj"));
Check(managerProject.Contains("MachiningMonitor.Contracts.csproj") && managerProject.Contains("MachiningMonitor.Core.csproj") && !managerProject.Contains("MachiningMonitor.Service.csproj"), "RecordingManager directly references Contracts and Core without referencing Service");
Check(!Directory.EnumerateFiles(Path.Combine(root,"MachiningMonitor.RecordingManager"),"*AnalyzerConnection*",SearchOption.TopDirectoryOnly).Any(), "RecordingManager contains no direct Analyzer connection implementation");
CatalogProgramChecks.Run(Check);
Console.WriteLine($"PASS: {checks} shared architecture and context checks.");
