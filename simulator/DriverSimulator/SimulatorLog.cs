using System.Globalization;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace DriverSimulator;
// Convert service states into UI messages. The Driver must not treat these descriptions as its contract.

/// <summary>
/// Formats concise Driver event receipts, enum values and service-issued recording outcomes for display.
/// </summary>
public static class SimulatorLog
{

    /// <summary>Displays a concise acknowledgment without transport metadata or message identifiers.</summary>
    public static string EventReceipt(string transport, SimulationEventReceipt receipt) =>
        receipt.Occurrence is { } occurrence
            ? "Evento enviado: " + occurrence + "; Value = " + EventValue(occurrence,receipt.Value) + (receipt.Duplicate ? " (já aceite pelo serviço)." : ".")
            : (receipt.Route == "contexts" ? "Contexto" : "Evento") + (receipt.Duplicate ? " já aceite pelo serviço." : " aceite pelo serviço.");

    /// <summary>Formats transmitted values without exposing initial context identities or transport metadata.</summary>
    public static string EventValue(EventOccurrence occurrence,JsonElement? value)
    {
        if(value is null || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)return "null";
        if(occurrence==EventOccurrence.ExecutionStarted)return "contexto inicial";
        if(occurrence==EventOccurrence.MachineStateChanged && MachiningMonitor.Core.MachiningContextReducer.TryEnum<MachineState>(value,out var state))return ((int)state).ToString(CultureInfo.InvariantCulture)+" ("+state+")";
        if(occurrence==EventOccurrence.MachineActivityChanged && MachiningMonitor.Core.MachiningContextReducer.TryEnum<MachineActivity>(value,out var activity))return ((int)activity).ToString(CultureInfo.InvariantCulture)+" ("+activity+")";
        if(value.Value.ValueKind==JsonValueKind.Object)
            return "{" + string.Join(", ",value.Value.EnumerateObject().Select(property=>{
                var field=typeof(MachiningContext).GetProperty(property.Name,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.IgnoreCase);
                var type=field is null?null:Nullable.GetUnderlyingType(field.PropertyType)??field.PropertyType;
                var formatted=property.Value.GetRawText();
                if(type?.IsEnum==true&&property.Value.ValueKind!=JsonValueKind.Null) {
                    var parsed=(Enum?)property.Value.Deserialize(type,MachiningContractJson.Options);
                    if(parsed is not null)formatted=Convert.ToInt32(parsed,CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)+" ("+parsed+")";
                }
                return (field?.Name??property.Name)+" = "+formatted;
            })) + "}";
        return value.Value.GetRawText();
    }

    /// <summary>Displays the actual service lifecycle confirmation without internal identifiers.</summary>
    public static string ServiceConfirmation(string transport, SimulationNotification notification) =>
        $"Serviço: {Describe(notification.State, notification.Detail)}";

    // Highlight warning states/details; this color rule does not control the execution lifecycle.

    /// <summary>Recognizes abnormal lifecycle states or partial-failure detail that should be highlighted as warnings.</summary>
    public static bool IsWarning(string state, string? detail) => state is "failed" or "interrupted" or "aborted" or "conflict" or "missed" or "ended_without_start" || new[]
    {
        "falha",
        "falhou",
        "indispon",
        "incompleto",
        "incompleta",
        "não foi possível",
        "não conter todos"
    }.Any(word => detail?.Contains(word, StringComparison.OrdinalIgnoreCase) == true);
    // Avoid repeating a summary already included in the service detail.

    /// <summary>Translates a service lifecycle state into a concise simulator description and appends relevant diagnostic detail.</summary>
    public static string Describe(string state, string? detail)
    {
        var description = state switch
        {
            "starting" => "A iniciar a gravação",
            "recording" => "A gravar",
            "stopping" => "A finalizar",
            "completed" => "Gravação concluída",
            "disabled" => "Gravação desativada nesta máquina",
            "failed" => "Falha na gravação",
            "aborted" => "Gravação abortada",
            "conflict" => "Já existe uma gravação nesta máquina",
            "missed" => "Início fora da janela permitida",
            "interrupted" => "Gravação interrompida",
            "ended_without_start" => "Fim recebido sem início de gravação",
            _ => state
        };
        if (string.IsNullOrWhiteSpace(detail))
            return description + ".";
        var text = detail.Trim();
        if (state == "disabled" && text.StartsWith("Gravação automática desativada para esta máquina.", StringComparison.OrdinalIgnoreCase))
            return text;
        if (text.Equals(description, StringComparison.OrdinalIgnoreCase))
            return text + ".";
        if (text.StartsWith(description + ".", StringComparison.OrdinalIgnoreCase) || text.StartsWith(description + " ", StringComparison.OrdinalIgnoreCase) || text.StartsWith("A gravação foi interrompida.", StringComparison.OrdinalIgnoreCase) || text.StartsWith("A gravação falhou", StringComparison.OrdinalIgnoreCase))
            return text;
        return description + ". " + text;
    }

    // Normalize line breaks and display local time in the visual log.

    /// <summary>Formats a complete simulator log line with the supplied local timestamp and message.</summary>
    public static string Format(DateTimeOffset at, string message)
    {
        var singleLine = string.Join(" ", message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return "[" + at.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + "] " + singleLine + Environment.NewLine;
    }
}
