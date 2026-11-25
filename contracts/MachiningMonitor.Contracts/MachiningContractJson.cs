using System.Text.Json;
using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Defines lossless JSON for MachiningContext and MachiningEvent on the machining data paths.</summary>
public static class MachiningContractJson
{

    /// <summary>Preserves every property and null, uses numeric enums, and rejects unknown contract members.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = MachiningContextCompatibility.CreateResolver(),
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        MaxDepth = 64,
        Converters = { new NumericEnumJsonConverterFactory() }
    };
}
