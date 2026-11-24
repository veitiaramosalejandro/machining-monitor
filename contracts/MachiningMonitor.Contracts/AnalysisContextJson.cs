using System.Text.Json;
using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Defines the single, complete MachiningContext JSON shape used by both analysis paths.</summary>
public static class AnalysisContextJson
{

    /// <summary>Includes null fields, writes enum values as numbers and rejects fields outside the shared context contract.</summary>
    public static JsonSerializerOptions Options { get; } = MachiningContractJson.Options;

    /// <summary>Reads and validates the context identity and all supplied enum values.</summary>
    public static MachiningContext Read(JsonElement value)
    {
        try
        {
            var context = value.Deserialize<MachiningContext>(Options) ?? throw new ArgumentException("Missing MachiningContext.");
            if (context.SchemaVersion != 6 || context.ContextId == Guid.Empty || context.MachineId == Guid.Empty ||
                context.DriverSessionId == Guid.Empty || context.Sequence < 1 || context.OccurredAtUtc == default)
                throw new ArgumentException("Invalid MachiningContext identity or schema.");
            foreach (var property in typeof(MachiningContext).GetProperties())
            {
                var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (type.IsEnum && property.GetValue(context) is { } item && !Enum.IsDefined(type, item))
                    throw new ArgumentException("Invalid MachiningContext enum: " + property.Name);
            }
            return context;
        }
        catch (JsonException error) { throw new ArgumentException("Invalid MachiningContext JSON.", error); }
    }

    /// <summary>Writes every context property, including nulls, using the shared field names.</summary>
    public static JsonElement Write(MachiningContext context) => JsonSerializer.SerializeToElement(context, Options);
}
