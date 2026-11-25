using System.Text.Json;
using System.Text.Json.Nodes;

namespace MachiningMonitor.Core;

/// <summary>Hosts the single shared v366 compatibility adapter for recording file operations.</summary>
public sealed class RecordingEngine(string dataPath, string ffmpegPath, string destinationPath, string powerShellPath)
{
    public string DestinationPath { get; set; } = destinationPath;

    /// <summary>Executes the requested operation and returns its captured result after checking process completion.</summary>
    public async Task<JsonNode> Run(string operation, string folder, JsonNode? payload, CancellationToken token, Action<JsonObject>? onProgress = null)
    {
        var temporary = Path.Combine(dataPath, "jobs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        var cancel = Path.Combine(temporary, "cancel");
        var request = new JsonObject { ["operation"] = operation, ["folder"] = folder,
            ["contracts"] = ContractOptions.ToJson(),
            ["temporaryPath"] = temporary, ["cancelPath"] = cancel,
            ["ffmpeg"] = ffmpegPath, ["destination"] = DestinationPath,
            ["payload"] = payload?.DeepClone() };
        try {
        var processing = Processes.Run(powerShellPath,
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                Path.Combine(AppContext.BaseDirectory, "Compatibility", "PowerShell366", "MA", "WebBridge.ps1")], token, request.ToJsonString(), cancellationFile: cancel);
        if (onProgress is not null)
            while (!processing.IsCompleted)
            {
                await Task.WhenAny(processing, Task.Delay(250));
                var status = Path.Combine(temporary, "progress.json");
                try { if (File.Exists(status) && JsonNode.Parse(await File.ReadAllTextAsync(status)) is JsonObject progress) onProgress(progress); }
                catch (Exception error) when (error is IOException or JsonException) { }
            }
        var output = await processing;
        return JsonNode.Parse(output.TrimStart('\uFEFF')) ?? throw new JsonException("Resposta inválida do motor de gravações.");
        }
        catch (IOException error)
        {
            var message = error.Message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? error.Message;
            throw new InvalidOperationException(message, error);
        }
        finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
    }
}
