// Module: DriverSocketServer.cs
// TLS server alongside HTTP. The Driver initiates the connection and the service reuses it to send data.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Recording;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Service;

/// <summary>Configuration independent of Kestrel; the certificate can be the same one used for HTTPS.</summary>
public sealed class DriverSocketOptions
{
    public bool Enabled { get; set; }
    public string ListenAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 7443;
    public int MaximumConnections { get; set; } = 100;
    public string CertificateThumbprint { get; set; } = "";
    public string CertificatePath { get; set; } = "";
    public string CertificatePassword { get; set; } = "";
}

/// <summary>Authenticates a single machine within a channel already protected by TLS.</summary>
public sealed record SocketHello(string ApiKey, Guid MachineId);

/// <summary>Subscribes to an execution starting after the last cursor consumed by the Driver.</summary>
public sealed record SocketSubscription(string ExecutionId, long After = 0);

/// <summary>Driver-initiated TLS sessions. Outgoing data is live; recording notifications can be replayed by cursor.</summary>
public sealed class DriverSocketServer(IOptions<DriverSocketOptions> settings, WebAdministration administration,
    IngestionService ingestion, RecordingJournal journal, ILogger<DriverSocketServer> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Connection> connections = new();
    private readonly ConcurrentDictionary<Guid, Task> tasks = new();

    /// <summary>Queues data on authorized active connections; this is not a durable delivery acknowledgment.</summary>
    public int Send(Guid machine, JsonElement data)
    {
        var delivered = 0;
        foreach (var connection in connections.Values.Where(c => c.Machine == machine))
            if (connection.CurrentClient() is not null && connection.Queue(SocketMessage.Create("data", Guid.NewGuid(), data))) delivered++;
        return delivered;
    }

    /// <summary>Starts the listener, limits concurrent clients, and tracks tasks to shut down without orphaned connections.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = settings.Value;
        if (!options.Enabled) return;
        if (!IPAddress.TryParse(options.ListenAddress, out var address) || options.Port is < 1 or > 65535 || options.MaximumConnections is < 1 or > 10000)
            throw new InvalidOperationException("Invalid DriverSocket address, port or connection limit.");
        using var certificate = LoadCertificate(options);
        if (!certificate.HasPrivateKey || certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow || certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow)
            throw new InvalidOperationException("DriverSocket requires a valid TLS certificate with a private key.");
        using var slots = new SemaphoreSlim(options.MaximumConnections);
        var listener = new TcpListener(address, options.Port);
        listener.Start();
        logger.LogInformation("Driver TLS socket listening on {Address}:{Port}", address, options.Port);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var socket = await listener.AcceptTcpClientAsync(stoppingToken);
                if (!await slots.WaitAsync(0, stoppingToken)) { socket.Dispose(); continue; }
                var id = Guid.NewGuid();
                var task = HandleAsync(socket, certificate, stoppingToken);
                tasks[id] = task;
                _ = task.ContinueWith(_ => { tasks.TryRemove(id, out var removed); slots.Release(); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { listener.Stop(); await Task.WhenAll(tasks.Values); }
    }

    /// <summary>Loads a PFX or selects the exact authorized certificate from LocalMachine/My.</summary>
    private static X509Certificate2 LoadCertificate(DriverSocketOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.CertificatePath))
            // Windows Schannel requires an imported key accessible to the TLS credential provider.
            // On other systems, loading the PFX avoids creating key files.
            return X509CertificateLoader.LoadPkcs12FromFile(Path.GetFullPath(options.CertificatePath, AppContext.BaseDirectory), options.CertificatePassword,
                OperatingSystem.IsWindows() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet);
        if (string.IsNullOrWhiteSpace(options.CertificateThumbprint)) throw new InvalidOperationException("Configure DriverSocket:CertificateThumbprint or CertificatePath.");
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        var matches = store.Certificates.Find(X509FindType.FindByThumbprint, options.CertificateThumbprint, validOnly: true);
        return matches.Count == 1 ? matches[0] : throw new InvalidOperationException("DriverSocket TLS certificate not found in LocalMachine/My.");
    }

    /// <summary>Authenticates TLS and the key, authorizes each request, and supports simultaneous reads and writes per client.</summary>
    private async Task HandleAsync(TcpClient socket, X509Certificate2 certificate, CancellationToken stoppingToken)
    {
        using (socket)
        using (var stream = new SslStream(socket.GetStream(), false))
        using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
        {
            Connection? connection = null;
            Task? writer = null, push = null;
            try
            {
                socket.NoDelay = true;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        ClientCertificateRequired = false, CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                    }, deadline.Token);
                    var frame = await SocketProtocol.ReadAsync(stream, deadline.Token);
                    if (frame.Type != "hello") throw new InvalidDataException("Authenticate first.");
                    var hello = frame.Payload.Deserialize<SocketHello>(SocketProtocol.Json) ?? throw new InvalidDataException("Missing hello.");
                    var client = Authenticate(hello.ApiKey, hello.MachineId);
                    if (client is null)
                    {
                        await SocketProtocol.WriteAsync(stream, SocketMessage.Create("error", frame.RequestId, new { code = 401, title = "Invalid credentials or machine scope." }), deadline.Token);
                        return;
                    }
                    connection = new Connection(hello.MachineId, hello.ApiKey, administration, lifetime);
                    await SocketProtocol.WriteAsync(stream, SocketMessage.Create("welcome", frame.RequestId, new { protocolVersion = 1, machineId = hello.MachineId, heartbeatSeconds = 15 }), deadline.Token);
                }
                connections[connection.Id] = connection;
                writer = connection.WriteAsync(stream, lifetime.Token);
                push = PushAsync(connection, lifetime.Token);
                while (!lifetime.IsCancellationRequested)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(60));
                    var frame = await SocketProtocol.ReadAsync(stream, timeout.Token);
                    var client = connection.CurrentClient();
                    if (client is null) break; // Revoked keys and machine permissions take effect on an open connection.
                    try
                    {
                        // Incoming data uses the shared HTTP ingestion component; queries use the connection's machine.
                        switch (frame.Type)
                        {
                            case "context":
                            case "event":
                                object contract = frame.Type == "context"
                                    ? frame.Payload.Deserialize<MachiningContext>(SocketProtocol.Json) ?? throw new JsonException()
                                    : frame.Payload.Deserialize<MachiningEvent>(SocketProtocol.Json) ?? throw new JsonException();
                                var machine = contract is MachiningContext context ? context.MachineId : ((MachiningEvent)contract).MachineId;
                                if (machine != connection.Machine) { connection.Error(frame.RequestId, 403, "Message machine differs from authenticated connection."); break; }
                                var result = await ingestion.ReceiveAsync(contract, client, lifetime.Token);
                                connection.Queue(SocketMessage.Create(result.Receipt is null ? "error" : "receipt", frame.RequestId, result));
                                break;
                            case "subscribe":
                                var subscription = frame.Payload.Deserialize<SocketSubscription>(SocketProtocol.Json) ?? throw new JsonException();
                                if (string.IsNullOrWhiteSpace(subscription.ExecutionId) || subscription.ExecutionId.Length > 256 || subscription.After < 0) throw new JsonException();
                                connection.Subscribe(subscription);
                                connection.Queue(SocketMessage.Create("subscribed", frame.RequestId, subscription));
                                break;
                            case "status":
                                var query = frame.Payload.Deserialize<SocketSubscription>(SocketProtocol.Json) ?? throw new JsonException();
                                if (string.IsNullOrWhiteSpace(query.ExecutionId) || query.ExecutionId.Length > 256) throw new JsonException();
                                connection.Queue(SocketMessage.Create("status", frame.RequestId, new { execution = journal.Find(connection.Machine, query.ExecutionId) }));
                                break;
                            case "ping": connection.Queue(SocketMessage.Create("pong", frame.RequestId, new { atUtc = DateTimeOffset.UtcNow })); break;
                            case "dataAck": logger.LogDebug("Driver acknowledged live data on connection {Connection}", connection.Id); break;
                            default: connection.Error(frame.RequestId, 400, "Unknown message type."); break;
                        }
                    }
                    catch (JsonException) { connection.Error(frame.RequestId, 400, "Invalid payload."); }
                }
            }
            catch (Exception error) when (error is IOException or SocketException or AuthenticationException or OperationCanceledException or JsonException or InvalidDataException)
            { logger.LogDebug("Driver TLS connection ended ({ErrorType})", error.GetType().Name); }
            catch (Exception error) { logger.LogError("Driver TLS connection failed ({ErrorType})", error.GetType().Name); }
            finally
            {
                if (connection is not null) connections.TryRemove(connection.Id, out _);
                lifetime.Cancel();
                // Observe both background tasks, including failures caused by a disconnected peer.
                foreach (var task in new[] { writer, push })
                    if (task is not null) try { await task; } catch (Exception) { /* connection has ended */ }
            }
        }
    }

    /// <summary>Compares hashes in constant time and requires authorization for the requested machine GUID.</summary>
    private ApiClient? Authenticate(string key, Guid machine)
    {
        if (key is null || key.Length is < 32 or > 1024 || machine == Guid.Empty) return null;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return administration.Clients().FirstOrDefault(c => ApiSecurity.CanAccess(c, machine) && CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(c.KeySha256)));
    }

    /// <summary>Publishes persisted notifications and heartbeats without waiting for Driver requests.</summary>
    private async Task PushAsync(Connection connection, CancellationToken token)
    {
        try
        {
            var tick = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(token))
            {
                if (connection.CurrentClient() is null) return;
                lock (connection.SubscriptionLock)
                {
                    if (connection.Subscription is { } subscription)
                        foreach (var item in journal.Notifications(connection.Machine, subscription.ExecutionId, subscription.After, 100))
                        {
                            if (!connection.Queue(SocketMessage.Create("notification", Guid.NewGuid(), new { machineId = connection.Machine, executionId = subscription.ExecutionId, notification = item }))) return;
                            connection.Subscription = subscription = subscription with { After = item.Id };
                        }
                }
                if (++tick % 15 == 0) connection.Queue(SocketMessage.Create("heartbeat", Guid.NewGuid(), new { atUtc = DateTimeOffset.UtcNow }));
            }
        }
        finally { connection.Cancel(); }
    }

    /// <summary>Private connection state: identity, subscription, and a bounded outgoing queue with a single writer.</summary>
    private sealed class Connection(Guid machine, string key, WebAdministration administration, CancellationTokenSource lifetime)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public Guid Machine { get; } = machine;
        private readonly byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        private readonly Channel<SocketMessage> outgoing = Channel.CreateBounded<SocketMessage>(new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        public object SubscriptionLock { get; } = new();
        public SocketSubscription? Subscription { get; set; }

        /// <summary>Atomically replaces the subscription so the publisher cannot mix executions or cursors.</summary>
        public void Subscribe(SocketSubscription subscription) { lock (SubscriptionLock) Subscription = subscription; }

        /// <summary>Checks current permissions, including key rotations and revocations performed by administration.</summary>
        public ApiClient? CurrentClient() => administration.Clients().FirstOrDefault(c => ApiSecurity.CanAccess(c, Machine) && CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(c.KeySha256)));

        /// <summary>An error in either half of the connection also terminates the other half.</summary>
        public void Cancel() => lifetime.Cancel();

        /// <summary>Rejects slow consumers instead of silently discarding receipts or notifications.</summary>
        public bool Queue(SocketMessage message)
        {
            if (lifetime.IsCancellationRequested) return false;
            if (outgoing.Writer.TryWrite(message)) return true;
            Cancel(); return false; // Disconnect slow consumers instead of growing an unbounded queue.
        }

        /// <summary>Returns a correlated error without exposing keys, payloads, or internal storage details.</summary>
        public void Error(Guid id, int code, string title) => Queue(SocketMessage.Create("error", id, new { code, title }));

        /// <summary>Single frame writer with a per-message deadline to release connections that have stopped reading.</summary>
        public async Task WriteAsync(Stream stream, CancellationToken token)
        {
            try
            {
                await foreach (var message in outgoing.Reader.ReadAllAsync(token))
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await SocketProtocol.WriteAsync(stream, message, timeout.Token);
                }
            }
            finally { Cancel(); }
        }
    }
}
