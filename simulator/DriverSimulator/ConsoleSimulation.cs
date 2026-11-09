// Module: Program.cs
// Sends a sample CNC context and execution sequence over HTTP, retaining request identities during bounded retries.

using System.Net;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;


namespace DriverSimulator;

internal static class ConsoleSimulation
{
    // Argumentos: URL, maquina, duracao em segundos e programa. Chave lida de MACHININGMONITOR_API_KEY; nao passar como argumento.
    public static async Task<int> Run(string[] args)
    {
var baseUrl = args.ElementAtOrDefault(0) ?? "https://localhost:7243";
var machine = args.ElementAtOrDefault(1) ?? "CNC-01";
var holdSeconds = 20;
if (args.Length > 2 && (!int.TryParse(args[2], out holdSeconds) || holdSeconds is < 1 or > 3600))
{ Console.Error.WriteLine("The optional third argument is the recording duration in seconds (1-3600)."); return 1; }
var programName = args.ElementAtOrDefault(3)?.Trim() ?? "SIMULATION.NC";
if (string.IsNullOrWhiteSpace(programName) || programName.Length > 256) { Console.Error.WriteLine("Program name must contain 1-256 characters."); return 1; }
var key = Environment.GetEnvironmentVariable("MACHININGMONITOR_API_KEY");
if (string.IsNullOrWhiteSpace(key)) { Console.Error.WriteLine("Set MACHININGMONITOR_API_KEY before running the simulator."); return 1; }
using var client = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(15) };
client.DefaultRequestHeaders.Add("X-Api-Key", key);
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
// Estes IDs sao comuns a toda a simulacao. Um Driver real mantem DriverSessionId durante a sessao e incrementa Sequence entre mensagens.
var session = Guid.NewGuid();
var execution = "sim-" + Guid.NewGuid().ToString("N");
var contextId = Guid.NewGuid();
var at = DateTimeOffset.UtcNow;
var messages = new List<(string Path, object Payload)>
{
    ("contexts", SimulatedContext.Create(machine, programName, session, contextId, execution, at))
};

// Adds a sample occurrence to the shared simulation session, applying any occurrence-specific payload fields.
void Event(long sequence, EventCategory category, EventOccurrence occurrence, Action<Dictionary<string, object?>>? fields = null)
{
    var value = new Dictionary<string, object?>
    {
        ["schemaVersion"] = 6, ["eventId"] = Guid.NewGuid(), ["machineId"] = machine,
        ["driverSessionId"] = session, ["sequence"] = sequence, ["occurredAtUtc"] = at,
        ["executionId"] = execution, ["contextId"] = contextId, ["category"] = category, ["occurrence"] = occurrence
    };
    fields?.Invoke(value);
    messages.Add(("events", value));
}
// O inicio e o fim sao eventos do programa; os eventos intermedios mostram ajustes, medicoes e qualidade, nao sao necessarios para um teste minimo.
Event(2, EventCategory.Execution, EventOccurrence.ExecutionStarted);
Event(3, EventCategory.Adjustment, EventOccurrence.SpindleAdjusted, x => x["adjustedSpindleRpm"] = 1080);
Event(4, EventCategory.Adjustment, EventOccurrence.FeedAdjusted, x => x["feedOverridePercent"] = 90);
Event(5, EventCategory.Measurement, EventOccurrence.ActualSpindleSpeedChanged, x => x["actualSpindleRpm"] = 1078);
Event(6, EventCategory.Measurement, EventOccurrence.ActualFeedRateChanged, x => x["actualFeedMmPerMin"] = 448);
Event(7, EventCategory.Measurement, EventOccurrence.SPowerChanged, x => x["sPowerPercent"] = 58);
Event(8, EventCategory.Measurement, EventOccurrence.WPowerChanged, x => x["wPowerPercent"] = 32);
Event(9, EventCategory.Quality, EventOccurrence.QualityClassificationChanged, x =>
{
    x["classification"] = QualityClassification.Acceptable;
    x["classificationSource"] = QualityAssessmentSource.LiveOperator;
    x["classifiedAtUtc"] = DateTimeOffset.UtcNow;
    x["classifiedBy"] = "simulated-operator";
});
Event(10, EventCategory.Execution, EventOccurrence.ExecutionCompleted);

// Retries reuse the exact serialized request and identity; no new event is generated.
foreach (var (path, payload) in messages)
{
    if (payload is Dictionary<string, object?> fields)
    {
        if (fields["occurrence"] is EventOccurrence.ExecutionCompleted)
        {
            Console.WriteLine($"Waiting {holdSeconds} seconds before sending ExecutionCompleted. A configured service may be recording real media.");
            await Task.Delay(TimeSpan.FromSeconds(holdSeconds));
        }
        fields["occurredAtUtc"] = DateTimeOffset.UtcNow;
        if (fields.ContainsKey("classifiedAtUtc")) fields["classifiedAtUtc"] = DateTimeOffset.UtcNow;
    }
    // Serializar antes das tentativas: nao atualizar timestamp, IDs nem conteudo dentro do ciclo de repeticao.
    var json = JsonSerializer.Serialize(payload, payload.GetType(), jsonOptions);
    var accepted = false;
    // Apenas falhas de rede, 429 e 5xx sao repetidas automaticamente. Outros 4xx exigem corrigir o pedido/configuracao.
    for (var attempt = 0; attempt < 5; attempt++)
    {
        try
        {
            using var response = await client.PostAsync("/api/v6/" + path, new StringContent(json, Encoding.UTF8, "application/json"));
            if (response.IsSuccessStatusCode)
            {
                Console.WriteLine($"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                accepted = true;
                break;
            }
            if (response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500)
            { Console.Error.WriteLine($"Request rejected: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}"); return 1; }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        { Console.Error.WriteLine("Connection unavailable; retrying the same message."); }
        await Task.Delay(TimeSpan.FromSeconds(Math.Min(8, 1 << attempt)));
    }
    if (!accepted) { Console.Error.WriteLine("Delivery was not acknowledged. This simulator has no disk queue; a real Driver must persist unsent messages."); return 1; }
}
Console.WriteLine("Simulation complete. No CNC commands were sent. If recording is enabled for this machine, inspect /recording for the capture result.");
return 0;

    }
}
