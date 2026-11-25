using System.Globalization;

namespace DriverSimulator;
// Convert service states into UI messages. The Driver must not treat these descriptions as its contract.
public static class SimulatorLog
{

    /// <summary>Formats the durable service receipt that confirms ingestion of a context or machining event.</summary>
    public static string EventReceipt(string transport, SimulationEventReceipt receipt) =>
        $"Serviço ({transport}): receção confirmada — {receipt.Route ?? "mensagem"}, #{receipt.MessageId}, estado {receipt.Status}{(receipt.Duplicate ? ", duplicado" : "")}.";

    /// <summary>Marks an actual service notification with its transport and stable ID so reception is visible in the log.</summary>
    public static string ServiceConfirmation(string transport, SimulationNotification notification) =>
        $"Serviço ({transport}, #{notification.Id}{(notification.ExecutionId is { } execution ? $", execução {execution}" : "")}): {Describe(notification.State, notification.Detail)}";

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
        return at.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture) + "  " + singleLine + Environment.NewLine;
    }
}
