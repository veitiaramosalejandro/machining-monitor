// Module: DriverSocketClient.cs
// Reference client: the Driver opens TLS, reads continuously, and correlates responses without blocking notifications.
using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Threading.Channels;

namespace MachiningMonitor.Contracts;

/// <summary>Reference Driver client. TLS uses system trust and host-name validation; caller retains immutable retry payloads.</summary>
public sealed class DriverSocketClient(string host, int port, string apiKey, Guid machine, string execution, string? trustedCaPath = null) : IDisposable
{
    // Serializes requests and reconnections; the reader can also write heartbeat responses.
    private readonly SemaphoreSlim requests = new(1);
    private readonly SemaphoreSlim writes = new(1);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<SocketMessage>> pending = new();
    // The bounded queue prevents unlimited growth if the consumer stops processing incoming data.
    private readonly Channel<SocketMessage> incoming = Channel.CreateBounded<SocketMessage>(1024);
    private TcpClient? socket;
    private SslStream? stream;
    private CancellationTokenSource? lifetime;
    private Task? reader;
    private long cursor;
    private bool disposed;

    /// <summary>Records only the cursor already processed by the Driver, used to resume the subscription after reconnection.</summary>
    public void SetNotificationCursor(long value) => Interlocked.Exchange(ref cursor, value);

    /// <summary>Dequeues incoming data or a notification without blocking the simulator UI loop.</summary>
    public bool TryReceive(out SocketMessage? message) => incoming.Reader.TryRead(out message);

    /// <summary>Opens or reconnects TLS as needed, authenticates, resumes the subscription, and awaits a correlated response.</summary>
    public async Task<SocketMessage> RequestAsync(string type, object payload, CancellationToken token = default)
    {
        await requests.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (stream is null || reader?.IsCompleted != false)
            {
                Disconnect();
                if (reader is not null) try { await reader; } catch (Exception) { }
                lifetime?.Dispose();
                lifetime = new CancellationTokenSource();
                socket = new TcpClient { NoDelay = true };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await socket.ConnectAsync(host, port, timeout.Token);
                stream = new SslStream(socket.GetStream(), false);
                // The optional CA restricts trust to this client; it does not install certificates in Windows.
                // SslStream still validates the DNS name and certificate chain. Never use a permissive callback.
                using var customRoot = string.IsNullOrWhiteSpace(trustedCaPath) ? null : System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(trustedCaPath);
                var tlsOptions = new SslClientAuthenticationOptions
                {
                    TargetHost = host, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.Online
                };
                if (customRoot is not null)
                {
                    tlsOptions.CertificateChainPolicy = new System.Security.Cryptography.X509Certificates.X509ChainPolicy
                    {
                        TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust,
                        RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
                    };
                    tlsOptions.CertificateChainPolicy.CustomTrustStore.Add(customRoot);
                }
                await stream.AuthenticateAsClientAsync(tlsOptions, timeout.Token);
                var helloId = Guid.NewGuid();
                await SocketProtocol.WriteAsync(stream, SocketMessage.Create("hello", helloId, new { apiKey, machineId = machine }), timeout.Token);
                var welcome = await SocketProtocol.ReadAsync(stream, timeout.Token);
                if (welcome.Type != "welcome" || welcome.RequestId != helloId) throw new IOException("TLS Driver authentication refused.");
                var currentStream = stream;
                var currentLifetime = lifetime;
                reader = ReadAsync(currentStream, currentLifetime);
                await ExchangeAsync("subscribe", new { executionId = execution, after = Interlocked.Read(ref cursor) }, timeout.Token);
            }
            return await ExchangeAsync(type, payload, token);
        }
        catch { Disconnect(); throw; }
        finally { requests.Release(); }
    }

    /// <summary>Registers the request before writing to avoid missing fast responses and limits the wait to ten seconds.</summary>
    private async Task<SocketMessage> ExchangeAsync(string type, object payload, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<SocketMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime!.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await WriteAsync(stream!, SocketMessage.Create(type, id, payload), timeout.Token);
            var response = await completion.Task.WaitAsync(timeout.Token);
            if (response.Type == "error")
                throw new IOException("Socket request refused: " + response.Payload.GetRawText());
            return response;
        }
        finally { pending.TryRemove(id, out _); }
    }

    /// <summary>Prevents heartbeat bytes from interleaving with an application request.</summary>
    private async Task WriteAsync(Stream target, SocketMessage message, CancellationToken token)
    {
        await writes.WaitAsync(token);
        try { await SocketProtocol.WriteAsync(target, message, token); }
        finally { writes.Release(); }
    }

    /// <summary>Dispatches responses, receives unsolicited data, and answers heartbeats on the same connection.</summary>
    private async Task ReadAsync(SslStream target, CancellationTokenSource owner)
    {
        try
        {
            while (!owner.IsCancellationRequested)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                var message = await SocketProtocol.ReadAsync(target, timeout.Token);
                if (pending.TryGetValue(message.RequestId, out var completion)) completion.TrySetResult(message);
                else if (message.Type == "heartbeat")
                    await WriteAsync(target, SocketMessage.Create("ping", Guid.NewGuid(), new { }), timeout.Token);
                else if (message.Type is "notification" or "data")
                {
                    if (!incoming.Writer.TryWrite(message)) throw new IOException("Driver incoming queue full; reconnect and replay notifications.");
                    if (message.Type == "data") await WriteAsync(target, SocketMessage.Create("dataAck", message.RequestId, new { received = true }), timeout.Token);
                }
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or JsonException or InvalidDataException)
        { foreach (var item in pending.Values) item.TrySetException(new IOException("Driver socket disconnected.", error)); }
        finally { owner.Cancel(); }
    }

    /// <summary>Interrupts pending reads and writes; the next request creates a new connection.</summary>
    private void Disconnect() { lifetime?.Cancel(); socket?.Dispose(); stream = null; }

    /// <summary>Closes the connection without generating program-end events or acknowledging unprocessed messages.</summary>
    public void Dispose() { disposed = true; Disconnect(); }
}
