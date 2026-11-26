using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace MachiningMonitor.Contracts;

/// <summary>Reads suspended context fields from historical payloads without publishing or restoring their values.</summary>
public static class MachiningContextCompatibility
{
    // Keep persisted canonical payload order stable independently of source-code grouping.
    private static readonly string[] WireOrder =
    [
        "SchemaVersion",
        "Simulation",
        "ContextId",
        "MachineId",
        "DriverSessionId",
        "Sequence",
        "OccurredAtUtc",
        "ExecutionId",
        "ProgramName",
        "ProgramPath",
        "MachineName",
        "Operator",
        "Work",
        "Part",
        "PartMaterial",
        "PartMaterialDesignation",
        "Operation",
        "Strategy",
        "Tool",
        "ToolType",
        "ToolTypeDesignation",
        "ToolMaterial",
        "ToolMaterialDesignation",
        "ToolHeightMm",
        "ToolDiameterMm",
        "ToolCornerRadiusMm",
        "ToolTeethCount",
        "ToolRemainingUsePercent",
        "ToolUsageTimeAtProgramStartMinutes",
        "StockXYMm",
        "StockZMm",
        "IncrementXYMm",
        "IncrementZMm",
        "ProgrammedSpindleRpm",
        "SpindleOverridePercent",
        "AdjustedSpindleRpm",
        "ProgrammedFeedMmPerMin",
        "FeedOverridePercent",
        "AdjustedFeedMmPerMin",
        "ActualSpindleRpm",
        "ActualFeedMmPerMin",
        "SPowerPercent",
        "WPowerPercent",
        "MachineState",
        "MachineActivity",
        "QualityClassification",
        "ToolUsageTimeMinutes",
        "Notes",
    ];
    private static readonly string[] Candidates = ["AdjustedSpindleRpm", "AdjustedFeedMmPerMin"];

    /// <summary>Detects suspended members dynamically so uncommenting a property restores normal JSON handling.</summary>
    public static bool IsSuspended(string name) => Candidates.Any(candidate=>candidate.Equals(name,StringComparison.OrdinalIgnoreCase)&&typeof(MachiningContext).GetProperty(candidate,BindingFlags.Public|BindingFlags.Instance) is null);

    /// <summary>Ignores only known suspended properties; unrelated unknown contract fields remain invalid.</summary>
    public static DefaultJsonTypeInfoResolver CreateResolver()
    {
        var resolver=new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info=>{
            if(info.Type!=typeof(MachiningContext))return;
            foreach(var property in info.Properties){
                var position=Array.FindIndex(WireOrder,name=>name.Equals(property.Name,StringComparison.OrdinalIgnoreCase));
                property.Order=position>=0?position:WireOrder.Length;
            }
            foreach(var name in Candidates.Where(IsSuspended)){
                var property=info.CreateJsonPropertyInfo(typeof(JsonElement),JsonNamingPolicy.CamelCase.ConvertName(name));
                property.Set=(_,_)=>{};
                property.ShouldSerialize=(_,_)=>false;
                info.Properties.Add(property);
            }
        });
        return resolver;
    }

    /// <summary>Discards suspended fields in old context patches while leaving all other edits intact.</summary>
    public static void RemoveSuspended(JsonObject patch)
    {
        foreach(var name in patch.Select(p=>p.Key).Where(IsSuspended).ToArray())patch.Remove(name);
    }
}
