using System.Globalization;
using System.Text.Json.Nodes;

namespace MachiningMonitor.Core;

/// <summary>Reads scalar values shared by recording metadata, timeline adapters, and Web responses.</summary>
public static class RecordingValue
{

    /// <summary>Reads a finite invariant numeric value from a JSON field without depending on its CLR number representation.</summary>
    public static double Number(JsonNode? node) => double.TryParse(node?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0;
}
