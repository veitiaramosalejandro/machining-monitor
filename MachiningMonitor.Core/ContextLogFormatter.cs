using System.Reflection;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Core;

/// <summary>Formats the initial machining definition and subsequent field changes in declaration order.</summary>
public static class ContextLogFormatter
{
    private static readonly JsonSerializerOptions DisplayJson = new(AnalysisContextJson.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly PropertyInfo[] Fields = typeof(MachiningContext).GetProperties();
    private static readonly HashSet<string> ControlFields =
    [
        nameof(MachiningContext.SchemaVersion),
        nameof(MachiningContext.Simulation),
        nameof(MachiningContext.ContextId),
        nameof(MachiningContext.MachineId),
        nameof(MachiningContext.DriverSessionId),
        nameof(MachiningContext.Sequence),
        nameof(MachiningContext.OccurredAtUtc),
        nameof(MachiningContext.ExecutionId),
        // These values remain in the analysis context but are hidden from console diagnostics.
        "AdjustedSpindleRpm",
        "AdjustedFeedMmPerMin",
    ];
    private static readonly HashSet<string> InitialFields =
    [
        nameof(MachiningContext.ProgramName),
        nameof(MachiningContext.ProgramPath),
        nameof(MachiningContext.MachineName),
        nameof(MachiningContext.Operator),
        nameof(MachiningContext.Work),
        nameof(MachiningContext.Part),
        nameof(MachiningContext.PartMaterial),
        nameof(MachiningContext.PartMaterialDesignation),
        nameof(MachiningContext.Operation),
        nameof(MachiningContext.Strategy),
        nameof(MachiningContext.Tool),
        nameof(MachiningContext.ToolType),
        nameof(MachiningContext.ToolTypeDesignation),
        nameof(MachiningContext.ToolMaterial),
        nameof(MachiningContext.ToolMaterialDesignation),
        nameof(MachiningContext.ToolHeightMm),
        nameof(MachiningContext.ToolDiameterMm),
        nameof(MachiningContext.ToolCornerRadiusMm),
        nameof(MachiningContext.ToolTeethCount),
        nameof(MachiningContext.ToolRemainingUsePercent),
        nameof(MachiningContext.ToolUsageTimeAtProgramStartMinutes),
        nameof(MachiningContext.StockXYMm),
        nameof(MachiningContext.StockZMm),
        nameof(MachiningContext.IncrementXYMm),
        nameof(MachiningContext.IncrementZMm),
        nameof(MachiningContext.ProgrammedSpindleRpm),
        nameof(MachiningContext.ProgrammedFeedMmPerMin),
        nameof(MachiningContext.MachineState),
        nameof(MachiningContext.MachineActivity),
        nameof(MachiningContext.Notes),
    ];

    /// <summary>Includes nulls, enum names and escaped strings without losing differences between values.</summary>
    public static IEnumerable<string> Changes(MachiningContext? previous, MachiningContext current, bool includeAdjusted = false)
    {
        foreach (var field in Fields)
        {
            if (ControlFields.Contains(field.Name) && !(includeAdjusted && field.Name is "AdjustedSpindleRpm" or "AdjustedFeedMmPerMin")) continue;
            if (previous is null && !InitialFields.Contains(field.Name)) continue;
            var value = field.GetValue(current);
            if (previous is null) yield return field.Name + " = " + Format(value, field.PropertyType, field.Name == nameof(MachiningContext.Notes));
            else
            {
                var before = field.GetValue(previous);
                if (!Equals(before, value)) yield return field.Name + ": " + Format(before, field.PropertyType, field.Name == nameof(MachiningContext.Notes)) + " -> " + Format(value, field.PropertyType, field.Name == nameof(MachiningContext.Notes));
            }
        }
    }

    /// <summary>Formats scalars and enums consistently while preserving readable multiline notes.</summary>
    private static string Format(object? value, Type type, bool notes)
    {
        if (notes && value is string text)
            return "\"" + text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine + "    ") + "\"";
        if (value is Enum item) return Convert.ToInt64(item, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture) + " (" + item + ")";
        return JsonSerializer.Serialize(value, type, DisplayJson);
    }
}
