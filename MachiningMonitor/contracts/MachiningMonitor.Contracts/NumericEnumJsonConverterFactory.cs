using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Writes enum values as JSON numbers; also reads existing named values without changing new output.</summary>
public sealed class NumericEnumJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(NumericEnumConverter<>).MakeGenericType(typeToConvert), nonPublic: true)!;

    private sealed class NumericEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && Enum.TryParse<T>(reader.GetString(), true, out var named)) return named;
            if (reader.TokenType != JsonTokenType.Number) throw new JsonException("Expected a numeric enum value.");
            var number = JsonSerializer.Deserialize(ref reader, Enum.GetUnderlyingType(typeof(T)), options)!;
            return (T)Enum.ToObject(typeof(T), number);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            var type = Enum.GetUnderlyingType(typeof(T));
            JsonSerializer.Serialize(writer, Convert.ChangeType(value, type, CultureInfo.InvariantCulture), type, options);
        }
    }
}
