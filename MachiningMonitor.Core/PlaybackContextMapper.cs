using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Core;

/// <summary>Converts the Recording Manager's projected snapshot into the shared analysis contract.</summary>
public static class PlaybackContextMapper
{
    private static readonly Dictionary<string, string[]> Paths = new()
    {
        ["MachineName"] = ["Machine"],
        ["Tool"] = ["Tool", "Tool"], ["ToolType"] = ["Tool", "Type"],
        ["ToolTypeDesignation"] = ["Tool", "TypeDesignation"],
        ["ToolMaterial"] = ["Tool", "Material"], ["ToolMaterialDesignation"] = ["Tool", "MaterialDesignation"],
        ["ToolHeightMm"] = ["Tool", "HeightMm"], ["ToolDiameterMm"] = ["Tool", "DiameterMm"],
        ["ToolCornerRadiusMm"] = ["Tool", "CornerRadiusMm"], ["ToolTeethCount"] = ["Tool", "Flutes"],
        ["ToolRemainingUsePercent"] = ["Tool", "RemainingUsePercent"],
        ["ToolUsageTimeAtProgramStartMinutes"] = ["Tool", "UsageTimeAtProgramStartMinutes"],
        ["ToolUsageTimeMinutes"] = ["Tool", "UsageTimeMinutes"],
        ["StockXYMm"] = ["Parameters", "StkXY"], ["StockZMm"] = ["Parameters", "StkZ"],
        ["IncrementXYMm"] = ["Parameters", "IncXY"], ["IncrementZMm"] = ["Parameters", "IncZ"],
        ["ProgrammedSpindleRpm"] = ["Parameters", "SpindleSpeed", "ProgrammedRpm"],
        ["SpindleOverridePercent"] = ["Parameters", "SpindleSpeed", "AdjustmentPercent"],
        // Suspended: ["AdjustedSpindleRpm"] = ["Parameters", "SpindleSpeed", "AdjustedRpm"],
        ["ProgrammedFeedMmPerMin"] = ["Parameters", "FeedRate", "ProgrammedMmPerMin"],
        ["FeedOverridePercent"] = ["Parameters", "FeedRate", "AdjustmentPercent"],
        // Suspended: ["AdjustedFeedMmPerMin"] = ["Parameters", "FeedRate", "AdjustedMmPerMin"]
    };

    /// <summary>Maps fields and units without forwarding Manager wrappers or events to the Analyzer.</summary>
    public static MachiningContext Map(PlaybackAnalysisRequest request, DateTimeOffset sessionStartedAtUtc)
    {
        var root = request.Context;
        if (root.ValueKind != JsonValueKind.Object) throw new ArgumentException("Playback context must be an object.");
        var node = new JsonObject();
        foreach (var property in typeof(MachiningContext).GetProperties())
        {
            var value = Find(root, [property.Name]);
            if ((value.ValueKind == JsonValueKind.Undefined || (property.Name == "Tool" && value.ValueKind == JsonValueKind.Object)) && Paths.TryGetValue(property.Name, out var path))
                value = Find(root, path);
            if (value.ValueKind == JsonValueKind.Undefined) continue;
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var key = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            if (value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()) && type != typeof(string)))
                node[key] = null;
            else if ((type == typeof(int) || type == typeof(long)) && (value.ValueKind == JsonValueKind.Number || value.ValueKind == JsonValueKind.String))
            {
                var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
                if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || decimal.Truncate(number) != number ||
                    number < (type == typeof(int) ? int.MinValue : long.MinValue) || number > (type == typeof(int) ? int.MaxValue : long.MaxValue))
                    throw new ArgumentException("Invalid playback integer: " + property.Name);
                node[key] = JsonValue.Create((long)number);
            }
            else if (type == typeof(double) && value.ValueKind == JsonValueKind.String)
            {
                if (!double.TryParse(value.GetString()!.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    throw new ArgumentException("Invalid playback number: " + property.Name);
                node[key] = JsonValue.Create(number);
            }
            else node[key] = JsonNode.Parse(value.GetRawText());
        }
        // Older recording exports placed the designation in the enum field. Preserve it explicitly.
        Material<WorkpieceMaterial>(node, "partMaterial", "partMaterialDesignation");
        Material<ToolType>(node, "toolType", "toolTypeDesignation");
        Material<ToolMaterial>(node, "toolMaterial", "toolMaterialDesignation");
        LegacyStrategy(node);
        // The Manager uses labels in its own files; the analysis contract always uses numeric enums.
        foreach (var property in typeof(MachiningContext).GetProperties())
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var key = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            if (type.IsEnum && node[key] is JsonValue value && value.TryGetValue<string>(out var label))
            {
                if (!Enum.TryParse(type, label, true, out var parsed) || parsed is null || !Enum.IsDefined(type, parsed))
                    throw new ArgumentException("Invalid playback enum: " + property.Name);
                node[key] = JsonValue.Create(Convert.ToInt32(parsed, CultureInfo.InvariantCulture));
            }
        }
        node["machineId"] = JsonValue.Create(request.MachineId);
        node["executionId"] = request.ExecutionId;
        if (!ValidGuid(node["contextId"])) node["contextId"] = JsonValue.Create(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(request.SessionId + ":" + request.Sequence))[..16]));
        // Replays are isolated sources even when the recording retains its original Driver identity.
        node["driverSessionId"] = JsonValue.Create(request.SessionId);
        if (node["sequence"] is null) node["sequence"] = request.Sequence;
        if (node["occurredAtUtc"] is null) node["occurredAtUtc"] = JsonValue.Create((request.SentAtUtc ?? sessionStartedAtUtc).ToUniversalTime());
        return AnalysisContextJson.Read(JsonSerializer.SerializeToElement(node));
    }

    /// <summary>Compares actual context values, excluding snapshot identity, sequence and timestamp metadata.</summary>
    public static bool SameValues(MachiningContext previous, MachiningContext current) =>
        typeof(MachiningContext).GetProperties()
            .Where(p => p.Name is not ("ContextId" or "Sequence" or "OccurredAtUtc"))
            .All(p => Equals(p.GetValue(previous), p.GetValue(current)));

    /// <summary>Checks whether a JSON field identifies a non-empty GUID.</summary>
    private static bool ValidGuid(JsonNode? value) => value is not null && Guid.TryParse(value.ToString(), out var guid) && guid != Guid.Empty;

    /// <summary>Finds a nested JSON field with case-insensitive contract property matching.</summary>
    private static JsonElement Find(JsonElement root, string[] path)
    {
        foreach (var name in path)
        {
            if (root.ValueKind != JsonValueKind.Object) return default;
            var found = false;
            foreach (var item in root.EnumerateObject())
                if (item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { root = item.Value; found = true; break; }
            if (!found) return default;
        }
        return root;
    }

    /// <summary>Preserves free-text strategies from older recordings without guessing their canonical meaning.</summary>
    private static void LegacyStrategy(JsonObject node)
    {
        if (node["strategy"] is not JsonValue value || !value.TryGetValue<string>(out var label) || string.IsNullOrWhiteSpace(label)) return;
        if (Enum.TryParse<MachiningStrategy>(label, true, out var strategy) && Enum.IsDefined(strategy)) return;
        // Numeric invalid enum values remain validation errors; only historical designations are adapted.
        if (decimal.TryParse(label, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return;
        node["strategy"] = (int)MachiningStrategy.Other;
        var designation = "Recorded strategy: " + label;
        var notes = node["notes"]?.GetValue<string>();
        node["notes"] = string.IsNullOrEmpty(notes) ? designation : notes + "\n" + designation;
    }

    /// <summary>Preserves legacy designations while normalizing the associated material or tool enum.</summary>
    private static void Material<T>(JsonObject node, string field, string designation) where T : struct, Enum
    {
        if (node[field] is not JsonValue value || !value.TryGetValue<string>(out var text)) return;
        if (Enum.TryParse<T>(text, true, out var parsed) && Enum.IsDefined(parsed)) { node[field] = parsed.ToString(); return; }
        node[field] = "Other";
        if (node[designation] is null || string.IsNullOrEmpty(node[designation]!.ToString())) node[designation] = text;
    }
}
