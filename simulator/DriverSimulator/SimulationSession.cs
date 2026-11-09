using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace DriverSimulator;

// One execution, with stable request identities even when the user retries after a timeout.
public sealed class SimulationSession : IDisposable
{
    private readonly HttpClient client;
    // As mensagens ficam serializadas em memoria: repetir conserva IDs, sequencia e instante originais. Um Driver real deve persistir esta fila em disco.
    private readonly string contextJson;
    private string? startJson;
    private string? endJson;
    private bool contextAccepted;
    private long notificationCursor;
    public bool NotificationsSupported { get; private set; } = true;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // ExecutionId liga contexto, inicio, fim e consultas. DriverSessionId identifica a sessao do Driver; ContextId identifica o snapshot do contexto.
    public string ExecutionId { get; } = "sim-" + Guid.NewGuid().ToString("N");
    private readonly Guid session = Guid.NewGuid();
    private readonly Guid context = Guid.NewGuid();
    public string Machine { get; }
    public string ProgramName { get; }
    public bool StartAttempted { get; private set; }
    public bool StartAccepted { get; private set; }
    public bool EndAccepted { get; private set; }
    public bool RecordingTerminated { get; private set; }
    // Finished serve a interface: fim HTTP aceite OU estado terminal. EndAccepted nao prova que o FFmpeg ja fechou os ficheiros.
    public bool Finished => EndAccepted || RecordingTerminated;
    public DateTimeOffset? StartedAt { get; private set; }

    // Uma instancia por execucao de programa. Validar a chave da maquina; HTTPS usa a validacao normal de certificados do sistema.
    public SimulationSession(string address, string machine, string key, string program)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath is not ("/" or "/recording"))
            throw new ArgumentException("Indique o endereço HTTP/HTTPS do serviço, por exemplo https://localhost:7243.");
        Machine = machine.Trim();
        if (Machine.Length is < 1 or > 128 || Machine.Any(char.IsControl)) throw new ArgumentException("Indique o identificador da máquina.");
        if (key.Length is < 32 or > 1024 || key.Any(char.IsWhiteSpace)) throw new ArgumentException("Introduza a chave do Driver desta máquina.");
        if (string.IsNullOrWhiteSpace(program) || program.Length > 256) throw new ArgumentException("Indique um nome de programa até 256 caracteres.");
        client = new HttpClient { BaseAddress = new Uri(uri.GetLeftPart(UriPartial.Authority)), Timeout = TimeSpan.FromSeconds(10) };
        // Autenticacao do Driver, nao a chave administrativa. Nunca escrever este cabecalho nos logs.
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        ProgramName = program.Trim();
        contextJson = JsonSerializer.Serialize(SimulatedContext.Create(Machine, ProgramName, session, context, ExecutionId, DateTimeOffset.UtcNow), Json);
    }

    // Cria um evento de execucao com os mesmos IDs do contexto. O JSON Web usa camelCase; os conversores dos enums em Contracts enviam nomes como ExecutionStarted.
    private string Event(EventOccurrence occurrence, long sequence) => JsonSerializer.Serialize(new MachiningEvent {
        EventId = Guid.NewGuid(), MachineId = Machine, DriverSessionId = session, Sequence = sequence,
        OccurredAtUtc = DateTimeOffset.UtcNow, ExecutionId = ExecutionId, ContextId = context,
        Category = EventCategory.Execution, Occurrence = occurrence
    }, Json);

    // POST /api/v6/contexts ou /api/v6/events. 2xx confirma aceitacao HTTP, nao o arranque/finalizacao fisica da gravacao.
    private async Task Send(string route, string json)
    {
        using var response = await client.PostAsync("/api/v6/" + route, new StringContent(json, Encoding.UTF8, "application/json"));
        if (response.IsSuccessStatusCode) return;
        string? title = null;
        try { title = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString(); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException) { }
        throw new HttpRequestException($"Pedido recusado ({(int)response.StatusCode}). {title ?? response.ReasonPhrase}", null, response.StatusCode);
    }

    // Botao Iniciar: enviar primeiro contexto (Sequence=1), depois ExecutionStarted (Sequence=2). Nao criar outra sessao se a resposta se perder.
    public async Task StartAsync()
    {
        if (Finished) throw new InvalidOperationException("Esta execução já foi terminada.");
        if (StartAccepted) return;
        if (!contextAccepted) { await Send("contexts", contextJson); contextAccepted = true; }
        // ??= gera o evento apenas uma vez: nova tentativa envia exatamente o mesmo EventId, timestamp e corpo.
        startJson ??= Event(EventOccurrence.ExecutionStarted, 2);
        StartAttempted = true;
        await Send("events", startJson);
        StartAccepted = true;
        StartedAt ??= DateTimeOffset.UtcNow;
    }

    // Botao Parar: ExecutionCompleted (Sequence=3) para a mesma execucao. Pode ser enviado mesmo sem confirmacao do inicio apos um timeout.
    public async Task StopAsync()
    {
        if (Finished) return;
        if (!StartAttempted) throw new InvalidOperationException("Ainda não foi enviado um início de execução.");
        // Fim normal neste simulador. Para um aborto real usar ExecutionAborted, conservando a identidade da execucao; nao enviar ambos como fins normais.
        endJson ??= Event(EventOccurrence.ExecutionCompleted, 3);
        await Send("events", endJson);
        EndAccepted = true;
    }

    // Consultar ate observar o estado efetivo: recording confirma captura; completed/aborted/failed/etc. indicam estado terminal. 404 pode ser transitorio.
    public async Task<ExecutionStatus?> StatusAsync()
    {
        using var response = await client.GetAsync("/api/recording/execution/" + Uri.EscapeDataString(Machine) + "/" + Uri.EscapeDataString(ExecutionId));
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var record = await response.Content.ReadFromJsonAsync<ExecutionStatus>(Json);
        if (record?.State is "completed" or "aborted" or "failed" or "interrupted" or "disabled" or "missed" or "conflict" or "ended_without_start") RecordingTerminated = true;
        return record;
    }

    // Historico incremental por execucao: after e o ultimo Id consumido. O cursor so avanca apos a leitura das paginas desta chamada.
    public async Task<List<SimulationNotification>> NotificationsAsync()
    {
        var result = new List<SimulationNotification>();
        var cursor = notificationCursor;
        if (!NotificationsSupported) return result;
        for (var page = 0; page < 10; page++)
        {
            using var response = await client.GetAsync("/api/recording/notifications/" + Uri.EscapeDataString(Machine) + "/" + Uri.EscapeDataString(ExecutionId) + "?after=" + cursor + "&limit=100");
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return result;
            response.EnsureSuccessStatusCode();
            var batch = (await response.Content.ReadFromJsonAsync<NotificationPage>(Json))!;
            // An older service may return no notification page. Keep status polling usable.
            if (batch.Items is null) { NotificationsSupported = false; return result; }
            foreach (var item in batch.Items.OrderBy(item => item.Id))
                if (item.Id > cursor) { result.Add(item); cursor = item.Id; }
            if (!batch.HasMore) break;
            if (batch.Items.Count == 0) break;
        }
        notificationCursor = cursor;
        return result;
    }

    public void Dispose() => client.Dispose();
}

// DTO da consulta do servico. DurationSeconds e comunicado pelo servico; o cronometro da janela nao mede a duracao real dos media.
public sealed class ExecutionStatus
{
    public string MachineId { get; set; } = "";
    // ExecutionId liga contexto, inicio, fim e consultas. DriverSessionId identifica a sessao do Driver; ContextId identifica o snapshot do contexto.
    public string ExecutionId { get; set; } = "";
    public string State { get; set; } = "";
    public string? Detail { get; set; }
    public double DurationSeconds { get; set; }
}

// Notificacao ordenada por Id: usar State para logica e Detail para diagnostico/apresentacao, nunca analisar o texto como protocolo.
public sealed class SimulationNotification
{
    public long Id { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public string State { get; set; } = "";
    public string? Detail { get; set; }
}
// Pagina do historico. A implementacao atual calcula o cursor pelos IDs recebidos e usa HasMore para pedir a pagina seguinte.
public sealed class NotificationPage
{
    public List<SimulationNotification>? Items { get; set; }
    public long NextCursor { get; set; }
    public bool HasMore { get; set; }
}
