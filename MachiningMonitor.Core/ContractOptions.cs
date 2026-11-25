using System.Text.Json;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Core;

/// <summary>Exposes editor choices directly from the canonical Contracts enum definitions.</summary>
public static class ContractOptions
{
    private static readonly Dictionary<string, string> Portuguese = new()
    {
        ["ExecutionStarted"]="Início da execução", ["ExecutionCompleted"]="Execução concluída", ["ExecutionAborted"]="Execução abortada",
        ["SpindleAdjusted"]="Ajuste de rotação", ["FeedAdjusted"]="Ajuste de avanço", ["ToolChange"]="Troca de ferramenta",
        ["ToolMeasurement"]="Medição de ferramenta", ["MachineActivityChanged"]="Alteração de atividade da máquina",
        ["MachineStateChanged"]="Alteração de estado da máquina", ["ToolUsageTimeChanged"]="Alteração do tempo de utilização da ferramenta",
        ["AlarmRaised"]="Alarme ativado", ["AlarmCleared"]="Alarme limpo", ["QualityClassificationChanged"]="Classificação de qualidade",
        ["ActualSpindleSpeedChanged"]="Rotação lida", ["ActualFeedRateChanged"]="Avanço lido", ["SPowerChanged"]="Potência S lida",
        ["WPowerChanged"]="Potência W lida", ["ContextChanged"]="Alteração de contexto", ["Unknown"]="Desconhecido",
        ["Idle"]="Inativa", ["Running"]="Em execução", ["Paused"]="Em pausa", ["Stopped"]="Parada", ["Alarm"]="Alarme",
        ["WarmUp"]="Aquecimento", ["Machining"]="Maquinagem", ["Unclassified"]="Sem classificação", ["VeryPoor"]="Não conforme",
        ["Poor"]="Deficiente", ["Acceptable"]="Conforme", ["Good"]="Boa", ["Excellent"]="Excelente"
    };

    /// <summary>Enumerates defined values, preserving stable numeric identifiers and localized labels.</summary>
    public static EnumOption[] Values<T>(bool excludeUnknown = false) where T : struct, Enum => Enum.GetValues<T>()
        .Where(value => !excludeUnknown || Convert.ToInt32(value) != 0)
        .Select(value => new EnumOption(value.ToString(), Portuguese.GetValueOrDefault(value.ToString(), value.ToString()), Convert.ToInt32(value))).ToArray();

    /// <summary>Returns all domain choices consumed by the Web editor and the legacy-format adapter.</summary>
    public static object All => new
    {
        // The legacy v366 editor cannot reopen a recording containing ContextChanged.
        // Keep that member available to readers/reducers, while authoring compatible occurrences.
        occurrences = Values<EventOccurrence>(true).Where(option => option.Value != (int)EventOccurrence.ContextChanged).ToArray(),
        allOccurrences = Values<EventOccurrence>(true), qualities = Values<QualityClassification>(),
        states = Values<MachineState>(), activities = Values<MachineActivity>(),
        contextEnums = new { Strategy = Values<MachiningStrategy>(), PartMaterial = Values<WorkpieceMaterial>(), Type = Values<ToolType>(), Material = Values<ToolMaterial>() },
        contextFields = typeof(MachiningContext).GetProperties().Select(property =>
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            return new { name, canPatch = MachiningContextReducer.AllowedPatchFields.Contains(name),
                kind = type.IsEnum ? "enum" : type == typeof(double) || type == typeof(int) || type == typeof(long) ? "number" : "text",
                values = type.IsEnum ? Enum.GetValues(type).Cast<object>().Select(value => new EnumOption(value.ToString()!, Portuguese.GetValueOrDefault(value.ToString()!, value.ToString()!), Convert.ToInt32(value))).ToArray() : null };
        })
    };

    /// <summary>Serializes editor definitions with Web property casing for headless adapter requests.</summary>
    public static System.Text.Json.Nodes.JsonNode ToJson() => JsonSerializer.SerializeToNode(All, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}

/// <summary>Pairs a canonical enum member name and numeric identifier with its interface label.</summary>
public sealed record EnumOption(string Id, string Label, int Value);
