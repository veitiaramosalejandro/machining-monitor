using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Driver.Client;

namespace QualityDeviceSimulator;

/// <summary>Owns an independent device identity and durable quality-event outbox on the shared TLS port.</summary>
public sealed class ClassificationSession : IDisposable
{
    private readonly PersistentDriverClient client;
    private readonly Guid source = Guid.NewGuid();
    private readonly Guid machine;
    private MachiningContext? context;
    private Guid? pending;
    private QualityClassification? pendingClassification;
    public QualityClassification? LastDeliveredClassification { get; private set; }
    public event Action<string>? StatusChanged;
    public event Action? ContextReceived;
    public event Action<JsonElement>? ServiceDataReceived;
    public bool CanClassify => Volatile.Read(ref context) is { ExecutionId: not null, MachineState: not MachineState.Idle };

    public ClassificationSession(string address, Guid machine, string key)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "tls" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
            throw new ArgumentException("Indique o endereço TCP/TLS do serviço, por exemplo tls://localhost:7443.");
        if (machine == Guid.Empty || key.Length is < 32 or > 1024 || key.Any(char.IsWhiteSpace)) throw new ArgumentException("Indique o MachineId e a chave do dispositivo de classificação.");
        this.machine = machine;
        var endpoint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{uri.Host.ToLowerInvariant()}:{uri.Port}:{machine:D}")));
        var home = Environment.GetEnvironmentVariable("QUALITYDEVICESIMULATOR_QUEUE_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MachiningMonitor", "QualityDeviceSimulator", "queues");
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
                    if(snapshot.MachineId==machine) { Volatile.Write(ref context,snapshot); ContextReceived?.Invoke(); }
                }
                return ValueTask.CompletedTask;
            }
        });
        client.StatusChanged += status => { if(status.State!=DriverConnectionState.Connected) Volatile.Write(ref context,null); StatusChanged?.Invoke(status.State+(status.Error is null?"":": "+status.Error.Message)); };
    }
    public void Start()=>client.Start();
    public async Task<DriverReceipt> ClassifyAsync(QualityClassification value, string notes)
    {
        if(!Enum.IsDefined(value)) throw new ArgumentException("Classificação inválida.");
        if(pending is null) {
            var current=Volatile.Read(ref context);
            if(current is null || !CanClassify) throw new InvalidOperationException("Aguarde uma execução ativa na CNC.");
            var item=new MachiningEvent { EventId=Guid.NewGuid(),MachineId=machine,DriverSessionId=source,Sequence=client.AllocateSequence(source),OccurredAtUtc=DateTimeOffset.UtcNow,ExecutionId=current.ExecutionId,ContextId=current.ContextId,ProgramName=current.ProgramName,Occurrence=EventOccurrence.QualityClassificationChanged,Value=JsonSerializer.SerializeToElement(value),Notes=notes.Trim() };
            pending=client.EnqueueEvent(item);
            pendingClassification=value;
        }
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var receipt=await client.WaitForDeliveryAsync(pending.Value,deadline.Token);
        LastDeliveredClassification=pendingClassification;
        pending=null;pendingClassification=null;
        return receipt;
    }
    public void Dispose()=>client.DisposeAsync().AsTask().GetAwaiter().GetResult();
}
