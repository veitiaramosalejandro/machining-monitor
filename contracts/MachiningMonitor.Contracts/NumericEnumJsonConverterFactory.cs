using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Writes enum values as JSON numbers; also reads existing named values without changing new output.</summary>
public sealed class NumericEnumJsonConverterFactory : JsonConverterFactory
{

    /// <summary>
    /// Recognizes enum types so their contract values are serialized as numbers.
    /// </summary>
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    /// <summary>
    /// Constructs a typed numeric converter for the requested enum without changing the shared
    /// serializer settings.
    /// </summary>
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(NumericEnumConverter<>).MakeGenericType(typeToConvert), nonPublic: true)!;

    /// <summary>
    /// Preserves numeric enum identifiers on output while accepting legacy named values on input.
    /// </summary>
    private sealed class NumericEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {

        /// <summary>
        /// Reads a named or numeric enum representation; defined-value validation remains the
        /// responsibility of the contract validator.
        /// </summary>
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && Enum.TryParse<T>(reader.GetString(), true, out var named)) return named;
            if (reader.TokenType != JsonTokenType.Number) throw new JsonException("Expected a numeric enum value.");
            var number = JsonSerializer.Deserialize(ref reader, Enum.GetUnderlyingType(typeof(T)), options)!;
            return (T)Enum.ToObject(typeof(T), number);
        }

        /// <summary>
        /// Writes the enum using its underlying numeric type, keeping identifiers stable across
        /// localized display names.
        /// </summary>
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            var type = Enum.GetUnderlyingType(typeof(T));
            JsonSerializer.Serialize(writer, Convert.ChangeType(value, type, CultureInfo.InvariantCulture), type, options);
        }
    }
}
