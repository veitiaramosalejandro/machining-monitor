using System.Globalization;

namespace DriverSimulator;

public static class SimulatorLog
{
    public static bool IsWarning(string state, string? detail) =>
        state is "failed" or "interrupted" or "aborted" or "conflict" or "missed" or "ended_without_start" ||
        new[] { "falha", "falhou", "indispon", "incompleto", "incompleta", "não foi possível", "não conter todos" }.Any(word => detail?.Contains(word,StringComparison.OrdinalIgnoreCase) == true);

    public static string Describe(string state, string? detail)
    {
        var description = state switch { "starting" => "A iniciar a gravação", "recording" => "A gravar", "stopping" => "A finalizar", "completed" => "Gravação concluída", "disabled" => "Gravação desativada nesta máquina", "failed" => "Falha na gravação", "aborted" => "Gravação abortada", "conflict" => "Já existe uma gravação nesta máquina", "missed" => "Início fora da janela permitida", "interrupted" => "Gravação interrompida", "ended_without_start" => "Fim recebido sem início de gravação", _ => state };
        if (string.IsNullOrWhiteSpace(detail)) return description + ".";
        var text = detail.Trim();
        if (text.Equals(description,StringComparison.OrdinalIgnoreCase)) return text + ".";
        if (text.StartsWith(description + ".",StringComparison.OrdinalIgnoreCase) || text.StartsWith(description + " ",StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("A gravação foi interrompida.",StringComparison.OrdinalIgnoreCase) || text.StartsWith("A gravação falhou",StringComparison.OrdinalIgnoreCase)) return text;
        return description + ". " + text;
    }

    public static string Format(DateTimeOffset at, string message)
    {
        var singleLine = string.Join(" ", message.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries));
        return at.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss",CultureInfo.InvariantCulture) + "  " + singleLine + Environment.NewLine;
    }
}
