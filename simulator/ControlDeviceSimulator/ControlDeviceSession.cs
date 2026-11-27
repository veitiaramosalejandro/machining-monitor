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
    public ControlDeviceSession(string address, Guid machine, string key)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "tls" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
            throw new ArgumentException("Indique o endereço TCP/TLS do serviço, por exemplo tls://localhost:7443.");
        if (machine == Guid.Empty || key.Length is < 32 or > 1024 || key.Any(char.IsWhiteSpace)) throw new ArgumentException("Indique o MachineId e a chave do dispositivo de controlo.");
        this.machine = machine;
        var endpoint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{uri.Host.ToLowerInvariant()}:{uri.Port}:{machine:D}")));
        // Keep legacy directory and override names readable so a naming change never abandons pending events.
        var home = Environment.GetEnvironmentVariable("CONTROLDEVICESIMULATOR_QUEUE_HOME") ?? Environment.GetEnvironmentVariable("QUALITYDEVICESIMULATOR_QUEUE_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MachiningMonitor", "QualityDeviceSimulator", "queues");
        var ca = Environment.GetEnvironmentVariable("MACHININGMONITOR_TLS_CA");
        client = new(new DriverClientOptions {
            Host=uri.Host, Port=uri.Port > 0 ? uri.Port : 7443, MachineId=machine,
            QueueDirectory=Path.Combine(home,endpoint), ApiKeyProvider=_=>ValueTask.FromResult(key), TrustedCaCertificatePath=ca,
            RevocationMode=string.IsNullOrWhiteSpace(ca)?System.Security.Cryptography.X509Certificates.X509RevocationMode.Online:System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
            DataHandler=(data,_)=> {
                ServiceDataReceived?.Invoke(data.Payload.Clone());
                // Analysis mirrors (including playback) are received but never replace the production execution snapshot.
                if(data.Payload.TryGetProperty("context",out var value)) {
                    var snapshot=AnalysisContextJson.Read(value);
                    if(snapshot.MachineId==machine) { Volatile.Write(ref productionContext,snapshot); ProductionContextReceived?.Invoke(); }
                }
                return ValueTask.CompletedTask;
            }
        });
        client.StatusChanged += status => { if(status.State!=DriverConnectionState.Connected) Volatile.Write(ref productionContext,null); StatusChanged?.Invoke(status.State+(status.Error is null?"":": "+status.Error.Message)); };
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
            var item=new MachiningEvent { EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=deviceSessionId,Sequence=client.AllocateSequence(deviceSessionId),OccurredAtUtc=DateTimeOffset.UtcNow,ExecutionId=current.ExecutionId,ContextId=current.ContextId,ProgramName=current.ProgramName,Occurrence=EventOccurrence.QualityClassificationChanged,Value=JsonSerializer.SerializeToElement(value),Notes=notes.Trim() };
            pendingClassificationMessageId=client.EnqueueEvent(item);
            pendingClassification=value;
        }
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
