// Module: TlsSession.cs
// One authenticated full-duplex connection with a single reader, serialized writers, and correlated typed responses.
using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Driver.Client;

/// <summary>
/// Owns one authenticated TLS connection, correlated request waits and unsolicited-frame reception;
/// durable message state belongs to DriverStore.
/// </summary>
internal sealed class TlsSession : IAsyncDisposable
{
    private readonly DriverClientOptions options;
    private readonly TcpClient socket;
    private readonly SslStream stream;
    private readonly CancellationTokenSource lifetime;
    private readonly SemaphoreSlim writes = new(1);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<SocketMessage>> pending = new();
    private Task reader = Task.CompletedTask;
    private DriverClientException? failure;
    public bool HasEnded => reader.IsCompleted;
    public DriverClientException Failure => Volatile.Read(ref failure) ?? new DriverTransportException();

    /// <summary>Retains only connection resources; credentials are fetched for authentication and never attached to durable state.</summary>
    private TlsSession(DriverClientOptions options, TcpClient socket, SslStream stream, CancellationToken token)
    { this.options = options; this.socket = socket; this.stream = stream; lifetime = CancellationTokenSource.CreateLinkedTokenSource(token); }

    /// <summary>Performs TCP, certificate validation, and machine-key authentication before starting the continuous reader.</summary>
    public static async Task<TlsSession> ConnectAsync(DriverClientOptions options, Action<SocketMessage> receive, CancellationToken token)
    {
        var socket = new TcpClient { NoDelay = true };
        TlsSession? result = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(options.ConnectTimeout);
        try
        {
            await socket.ConnectAsync(options.Host, options.Port, timeout.Token).ConfigureAwait(false);
            var stream = new SslStream(socket.GetStream(), false);
            result = new TlsSession(options, socket, stream, token);
            using var root = LoadRoot(options.TrustedCaCertificatePath);
            var tls = new SslClientAuthenticationOptions
            {
                TargetHost = options.Host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = options.RevocationMode
            };
            if (root is not null)
            {
                // Custom roots affect only this connection; host-name and chain validation remain enabled.
                tls.CertificateChainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = options.RevocationMode };
                tls.CertificateChainPolicy.CustomTrustStore.Add(root);
            }
            await stream.AuthenticateAsClientAsync(tls, timeout.Token).ConfigureAwait(false);
            var key = await options.ApiKeyProvider(timeout.Token).ConfigureAwait(false);
            if (key is null || key.Length is < 32 or > 1024 || key.Any(char.IsWhiteSpace)) throw new DriverServiceException(401, Guid.Empty);
            var hello = SocketMessage.Create("hello", Guid.NewGuid(), options.ReceiveCurrentContext
                ? (object)new { apiKey = key, machineId = options.MachineId, receiveContexts = true }
                : new { apiKey = key, machineId = options.MachineId });
            await SocketProtocol.WriteAsync(stream, hello, timeout.Token).ConfigureAwait(false);
            var welcome = await SocketProtocol.ReadAsync(stream, timeout.Token).ConfigureAwait(false);
            if (welcome.RequestId != hello.RequestId) throw new DriverProtocolException("The authentication response has an unexpected request ID.");
            ThrowIfRejected(welcome);
            if (welcome.Type != "welcome" || welcome.Payload.GetProperty("protocolVersion").GetInt32() != 1 || welcome.Payload.GetProperty("machineId").GetGuid() != options.MachineId)
                throw new DriverProtocolException("The service welcome is invalid.");
            result.reader = result.ReadAsync(receive);
            return result;
        }
        catch (Exception error)
        {
            if (result is not null) await result.DisposeAsync().ConfigureAwait(false); else socket.Dispose();
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            throw ConvertFailure(error);
        }
    }

    /// <summary>Classifies inaccessible or invalid custom trust material as a configuration failure, not an endless network retry.</summary>
    private static X509Certificate2? LoadRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return X509CertificateLoader.LoadCertificateFromFile(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException) { throw new DriverCertificateException(error); }
    }

    /// <summary>Exposes stable exception types without relying on localized socket or service error text.</summary>
    internal static DriverClientException ConvertFailure(Exception error) => error switch
    {
        DriverClientException typed => typed,
        AuthenticationException or CryptographicException => new DriverCertificateException(error),
        OperationCanceledException or TimeoutException => new DriverTimeoutException(error),
        InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException => new DriverProtocolException(inner: error),
        IOException or SocketException or ObjectDisposedException => new DriverTransportException(inner: error),
        _ => new DriverProtocolException("The connection could not complete its operation.", error)
    };

    /// <summary>Decodes structured service failures; raw remote prose is never used to classify a rejection.</summary>
    private static void ThrowIfRejected(SocketMessage message)
    {
        if (message.Type != "error") return;
        var payload = message.Payload;
        var code = payload.GetProperty("code").GetInt32();
        if (code is < 400 or > 599) throw new DriverProtocolException("The service error code is invalid.");
        var title = payload.TryGetProperty("title", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var errors = payload.TryGetProperty("errors", out value) && value.ValueKind == JsonValueKind.Object ? value.Deserialize<Dictionary<string, string[]>>(SocketProtocol.Json) : null;
        throw new DriverServiceException(code, message.RequestId, title, errors);
    }

    /// <summary>Registers before sending, bounds each wait, and preserves service error fields in a typed exception.</summary>
    public async Task<SocketMessage> RequestAsync(string type, object payload, CancellationToken token)
    {
        if (HasEnded) throw Failure;
        var message = SocketMessage.Create(type, Guid.NewGuid(), payload);
        var completion = new TaskCompletionSource<SocketMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[message.RequestId] = completion;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        timeout.CancelAfter(options.RequestTimeout);
        try
        {
            if (HasEnded) throw Failure;
            await WriteAsync(message, timeout.Token).ConfigureAwait(false);
            var reply = await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            ThrowIfRejected(reply);
            return reply;
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested)
            {
                // Cancellation can interrupt a frame write; close this connection before any later request reuses it.
                Volatile.Write(ref failure, new DriverTransportException()); lifetime.Cancel(); socket.Dispose();
                throw new OperationCanceledException(token);
            }
            if (lifetime.IsCancellationRequested) throw Failure;
            var typed = ConvertFailure(error);
            if (typed is not DriverServiceException)
            {
                // A timed-out write may have emitted only part of a frame; never reuse an uncertain byte stream.
                Volatile.Write(ref failure, typed); lifetime.Cancel(); socket.Dispose();
            }
            throw typed;
        }
        finally { pending.TryRemove(message.RequestId, out _); }
    }

    /// <summary>Prevents application messages and automatic heartbeat responses from interleaving frame bytes.</summary>
    private async Task WriteAsync(SocketMessage message, CancellationToken token)
    {
        await writes.WaitAsync(token).ConfigureAwait(false);
        try { await SocketProtocol.WriteAsync(stream, message, token).ConfigureAwait(false); }
        finally { writes.Release(); }
    }

    /// <summary>Receives push messages while requests are in flight; durable notification storage runs before exposure to the application.</summary>
    private async Task ReadAsync(Action<SocketMessage> receive)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                var message = await SocketProtocol.ReadAsync(stream, timeout.Token).ConfigureAwait(false);
                if (pending.TryGetValue(message.RequestId, out var completion)) completion.TrySetResult(message);
                else if (message.Type == "ping") await WriteAsync(SocketMessage.Create("pong", message.RequestId, new { atUtc = DateTimeOffset.UtcNow }), timeout.Token).ConfigureAwait(false);
                else if (message.Type == "heartbeat") await WriteAsync(SocketMessage.Create("ping", Guid.NewGuid(), new { }), timeout.Token).ConfigureAwait(false);
                else if (message.Type is "notification" or "data")
                {
                    receive(message);
                    if (message.Type == "data") await WriteAsync(SocketMessage.Create("dataAck", message.RequestId, new { received = true }), timeout.Token).ConfigureAwait(false);
                }
                // Responses arriving after a caller timeout are harmless; the outbox will retry the same immutable contract.
                else if (message.Type is not ("pong" or "receipt" or "status" or "subscribed" or "error")) throw new DriverProtocolException("The service sent an unknown message type.");
            }
        }
        catch (Exception error) { Volatile.Write(ref failure, ConvertFailure(error)); }
        finally
        {
            lifetime.Cancel();
            foreach (var completion in pending.Values) completion.TrySetException(Failure);
        }
    }

    /// <summary>Stops the reader and fails in-flight requests before releasing TLS resources.</summary>
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); socket.Dispose();
        await reader.ConfigureAwait(false);
        stream.Dispose(); lifetime.Dispose();
        // The semaphore is not disposed while a cancelled external status request might still release it.
    }
}
