using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Driver.Client;

namespace ControlDeviceSimulator;

/// <summary>Owns the control device identity, persistent service connection, incoming data and durable outgoing events.</summary>
/// <remarks>
/// Connection and reception are independent of individual device features. Quality classification is
/// currently the only outgoing operation authorized by the service; broader names do not grant new permissions.
/// </remarks>
public sealed class ControlDeviceSession : IDisposable
{
    private readonly PersistentDriverClient client;
    private readonly Guid deviceSessionId = Guid.NewGuid();
    private readonly Guid machine;
    private readonly bool global;
    // Network callbacks and UI selections share this gate; context snapshots remain
    // independent per machine so switching never reuses another machine's execution.
    private readonly object gate = new();
    private readonly Dictionary<Guid, MachiningContext> contexts = new();
    private ControlDeviceMachine[] machines = [];
    private Guid selectedMachine;
    private Guid pendingMachine;

    /// <summary>Reports a refreshed directory received from the service.</summary>
    public event Action? MachinesChanged;

    /// <summary>Returns the current received machine directory without exposing mutable session state.</summary>
    public ControlDeviceMachine[] Machines { get { lock (gate) return machines.ToArray(); } }

    /// <summary>Returns the selected production machine, independently of the global transport identity.</summary>
    public Guid SelectedMachineId { get { lock (gate) return selectedMachine; } }

    /// <summary>Selects a machine from the received directory without replacing the TLS connection or queued events.</summary>
    public void SelectMachine(Guid id)
    {
        lock (gate)
        {
            if (!global) throw new InvalidOperationException("Esta ligação tem uma máquina fixa.");
            if (id != Guid.Empty && !machines.Any(m => m.MachineId == id)) throw new ArgumentException("Selecione uma máquina da lista recebida.");
            selectedMachine = id;
            Volatile.Write(ref productionContext, contexts.GetValueOrDefault(id));
        }
        ProductionContextReceived?.Invoke();
    }
    private MachiningContext? productionContext;
    private Guid? pendingClassificationMessageId;
    private QualityClassification? pendingClassification;

    /// <summary>
    /// Actual classification associated with the last accepted pending event, used for acknowledgment
    /// logging rather than the current UI selection.
    /// </summary>
    public QualityClassification? LastDeliveredClassification { get; private set; }

    /// <summary>Reports connection supervision changes independently of CNC execution and event submission.</summary>
    public event Action<string>? StatusChanged;

    /// <summary>Reports a refreshed production snapshot that may be used by device operations such as quality classification.</summary>
    public event Action? ProductionContextReceived;

    /// <summary>Exposes service-forwarded events and production/playback contexts without changing the active production execution.</summary>
    public event Action<JsonElement>? ServiceDataReceived;

    /// <summary>
    /// True only while a production context identifies an active non-Idle execution; received event-log
    /// entries do not establish this state.
    /// </summary>
    public bool CanClassify => Volatile.Read(ref productionContext) is { ExecutionId: not null, MachineState: not MachineState.Idle };

    /// <summary>
    /// Validates the machine&apos;s control-device credentials and prepares an independent
    /// persistent client on the shared service TLS port.
    /// </summary>
    public ControlDeviceSession(string address, Guid machine, string key) : this(address, machine, key, false) { }

    /// <summary>Creates a global device-service connection whose machine is selected from received machineList messages.</summary>
    public ControlDeviceSession(string address, string key) : this(address, Guid.Empty, key, true) { }

    /// <summary>Initializes global device-service transport or the compatible machine-bound session.</summary>
    private ControlDeviceSession(string address, Guid machine, string key, bool global)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "tls" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
            throw new ArgumentException("Indique o endereço TCP/TLS do serviço, por exemplo tls://localhost:7443.");
        if ((!global && machine == Guid.Empty) || key.Length is < 32 or > 1024 || key.Any(char.IsWhiteSpace)) throw new ArgumentException(global?"Indique uma chave válida do Serviço de dispositivos.":"Indique o MachineId e a chave do dispositivo de controlo.");
        this.machine = machine; this.global = global; selectedMachine = machine;
        var endpoint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{uri.Host.ToLowerInvariant()}:{uri.Port}:{machine:D}")));
        // Keep legacy directory and override names readable so a naming change never abandons pending events.
        var home = Environment.GetEnvironmentVariable("CONTROLDEVICESIMULATOR_QUEUE_HOME") ?? Environment.GetEnvironmentVariable("QUALITYDEVICESIMULATOR_QUEUE_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MachiningMonitor", "QualityDeviceSimulator", "queues");
        var ca = Environment.GetEnvironmentVariable("MACHININGMONITOR_TLS_CA");
        // Claim the first free durable slot. Concurrent instances cannot share a
        // queue lease, and released slots remain available to recover pending events.
        for (var slot=0; ; slot++)
        {
        try
        {
        client = new(new DriverClientOptions {
            Host=uri.Host, Port=uri.Port > 0 ? uri.Port : 7443, MachineId=machine, GlobalDeviceService=global,
            QueueDirectory=global?Path.Combine(home,endpoint,"instance-"+slot):Path.Combine(home,endpoint), ApiKeyProvider=_=>ValueTask.FromResult(key), TrustedCaCertificatePath=ca,
            RevocationMode=string.IsNullOrWhiteSpace(ca)?System.Security.Cryptography.X509Certificates.X509RevocationMode.Online:System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
            DataHandler=(data,_)=> {
                var payload = data.Payload;
                if (global && payload.TryGetProperty("kind", out var kind) && kind.GetString() == "machineList")
                {
                    var directory = payload.GetProperty("machines").Deserialize<ControlDeviceMachine[]>(SocketProtocol.Json) ?? throw new JsonException("Missing machine directory.");
                    if (directory.Any(m => m.MachineId == Guid.Empty || m.MachineName is null) || directory.Select(m => m.MachineId).Distinct().Count() != directory.Length) throw new JsonException("Invalid machine directory.");
                    lock (gate)
                    {
                        machines = directory;
                        foreach (var id in contexts.Keys.Where(id => !directory.Any(m => m.MachineId == id)).ToArray()) contexts.Remove(id);
                        if (!directory.Any(m => m.MachineId == selectedMachine)) { selectedMachine = Guid.Empty; Volatile.Write(ref productionContext, null); }
                    }
                    MachinesChanged?.Invoke();
                }
                // Playback/analysis envelopes never establish a production execution.
                if (payload.TryGetProperty("context", out var value))
                {
                    var snapshot = AnalysisContextJson.Read(value);
                    bool selected;
                    lock (gate)
                    {
                        if (global ? machines.Any(m => m.MachineId == snapshot.MachineId) : snapshot.MachineId == machine) contexts[snapshot.MachineId] = snapshot;
                        selected = snapshot.MachineId == selectedMachine;
                        if (selected) Volatile.Write(ref productionContext, snapshot);
                    }
                    if (selected) ProductionContextReceived?.Invoke();
                }
                ServiceDataReceived?.Invoke(payload.Clone());
                return ValueTask.CompletedTask;
            }
        });
        break;
        }
        catch (DriverQueueIdentityException) when (global && slot<255) { }
        }
        client.StatusChanged += status => { if(status.State!=DriverConnectionState.Connected) { lock(gate) { contexts.Clear(); machines=[]; selectedMachine=global?Guid.Empty:machine; Volatile.Write(ref productionContext,null); } if(global)MachinesChanged?.Invoke(); } StatusChanged?.Invoke(status.State+(status.Error is null?"":": "+status.Error.Message)); };
    }

    /// <summary>
    /// Starts service connection supervision immediately, independently of CNC execution or outgoing events.
    /// </summary>
    public void Start()=>client.Start();

    /// <summary>
    /// Queues one quality classification for the current production execution and retains its pending
    /// identity until the service receipt arrives.
    /// </summary>
    /// <remarks>
    /// This quality operation uses the control device&apos;s key and session identity, but references the production
    /// execution supplied by the service. A timeout retains the same pending event for retry instead of
    /// inventing another classification.
    /// DriverSessionId is the shared transport field name: it carries this device&apos;s own stable session ID,
    /// not the production Driver&apos;s session ID. AllocateSequence supplies ordered numbers from the durable
    /// client queue; neither the sequence nor the event identity is regenerated while retrying a pending event.
    /// </remarks>
    public async Task<DriverReceipt> ClassifyAsync(QualityClassification value, string notes)
    {
        if(!Enum.IsDefined(value)) throw new ArgumentException("Classificação inválida.");
        if(pendingClassificationMessageId is null) {
            var current=Volatile.Read(ref productionContext);
            if(current is null || !CanClassify) throw new InvalidOperationException("Aguarde uma execução ativa na CNC.");
            var item=new MachiningEvent { EventId=Guid.NewGuid(),MachineId=current.MachineId,DriverSessionId=deviceSessionId,Sequence=client.AllocateSequence(deviceSessionId),OccurredAtUtc=DateTimeOffset.UtcNow,ExecutionId=current.ExecutionId,ContextId=current.ContextId,ProgramName=current.ProgramName,Occurrence=EventOccurrence.QualityClassificationChanged,Value=JsonSerializer.SerializeToElement(value),Notes=notes.Trim() };
            pendingClassificationMessageId=client.EnqueueEvent(item);
            pendingMachine=current.MachineId;
            pendingClassification=value;
        }
        // A timed-out event retains its original payload and target in the durable
        // queue. A later UI selection must not relabel that pending classification.
        if (SelectedMachineId != pendingMachine) throw new InvalidOperationException("Existe uma classificação pendente para outra máquina. Selecione essa máquina para confirmar o envio.");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var receipt=await client.WaitForDeliveryAsync(pendingClassificationMessageId.Value,deadline.Token);
        LastDeliveredClassification=pendingClassification;
        pendingClassificationMessageId=null;pendingClassification=null;
        return receipt;
    }

    /// <summary>
    /// Stops the control-device connection and releases its durable queue lease while preserving pending events.
    /// </summary>
    public void Dispose()=>client.DisposeAsync().AsTask().GetAwaiter().GetResult();
}
