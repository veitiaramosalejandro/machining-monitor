// Module: PersistentClientChecks.cs
// Exercises durable recovery, autonomous reconnects, typed failures, high-level operations, and unsolicited callbacks over real TLS.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Driver.Client;

namespace MachiningMonitor.Checks;

/// <summary>
/// Contains executable checks for the persistent Driver client, queue recovery and correlated TLS
/// delivery.
/// </summary>
internal static partial class Program
{

    /// <summary>Runs bounded real-network scenarios using an isolated certificate authority and durable queue directories.</summary>
    private static async Task CheckPersistentClientAsync(string root)
    {
        var directory = Path.Combine(root, "persistent-client"); Directory.CreateDirectory(directory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = timeout.Token;
        await using var peer = new ClientTestPeer(directory);
        var machine = Context().MachineId;
        var key = new string('k', 64);
        DriverClientOptions Options(string name, int capacity = 100, Func<CancellationToken, ValueTask<string>>? provider = null,
            Func<OperationNotification, CancellationToken, ValueTask>? handler = null, Func<DriverLiveData, CancellationToken, ValueTask>? dataHandler = null, bool trust = true) => new()
        {
            Host = "127.0.0.1", Port = peer.Port, MachineId = machine, QueueDirectory = Path.Combine(directory, name),
            ApiKeyProvider = provider ?? (_ => ValueTask.FromResult(key)), TrustedCaCertificatePath = trust ? peer.CaPath : null,
            RevocationMode = X509RevocationMode.NoCheck, MaximumPendingMessages = capacity,
            MinimumRetryDelay = TimeSpan.FromMilliseconds(100), MaximumRetryDelay = TimeSpan.FromMilliseconds(300),
            KeepAliveInterval = TimeSpan.FromMilliseconds(300), RequestTimeout = TimeSpan.FromSeconds(2), ConnectTimeout = TimeSpan.FromSeconds(2),
            NotificationHandler = handler, DataHandler = dataHandler
        };
        async Task Until(Func<bool> condition)
        {
            while (!condition()) { token.ThrowIfCancellationRequested(); await Task.Delay(30, token); }
        }

        var first = Context(1); var second = Context(2);
        await using (var offline = new PersistentDriverClient(Options("main", 2)))
        {
            Check(offline.EnqueueContext(first) == first.ContextId, "enqueue returns only after local commit while server is offline");
            Check(offline.EnqueueContext(first) == first.ContextId, "local immutable retry is idempotent");
            offline.EnqueueContext(second);
            try { offline.EnqueueContext(Context(3)); Check(false, "bounded queue rejects excess events"); } catch (DriverQueueFullException) { Check(true, "bounded queue rejects excess events"); }
            var conflict = Context(1); try { offline.EnqueueContext(conflict); Check(false, "source-sequence conflict rejected locally"); } catch (DriverMessageIdentityException) { Check(true, "source-sequence conflict rejected locally"); }
            try { await using var duplicate = new PersistentDriverClient(Options("main")); Check(false, "single process owns queue lease"); } catch (DriverQueueIdentityException) { Check(true, "single process owns queue lease"); }
        }
        await peer.StartAsync();
        await using (var client = new PersistentDriverClient(Options("main")))
        {
            var observedFailures = new ConcurrentQueue<DriverClientException>();
            client.StatusChanged += state => { if (state.Error is { } error) observedFailures.Enqueue(error); };
            Check(client.GetDelivery(first.ContextId)?.State == DeliveryState.Pending, "unconfirmed rows survive client disposal and reopen");
            client.Subscribe("test-cycle"); client.Start();
            await client.WaitForDeliveryAsync(first.ContextId, token); await client.WaitForDeliveryAsync(second.ContextId, token);
            Check(peer.Contracts.Take(2).Select(c => c.Id).SequenceEqual([first.ContextId, second.ContextId]), "recovered contracts retain original enqueue order");
            Check(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(peer.Contracts.First().Payload), JsonSerializer.SerializeToElement(first, SocketProtocol.Json)), "recovered payload retains original IDs and UTC timestamps");
            var authenticated = peer.Authentications;
            await peer.StopAsync();
            await Until(() => client.Status.State == DriverConnectionState.Reconnecting);
            await peer.StartAsync();
            await Until(() => peer.Authentications > authenticated && client.Status.State == DriverConnectionState.Connected);
            Check(true, "automatic reconnect occurs without submitting a new Driver request");

            peer.DropAfterAcceptOnce = true;
            var uncertain = Context(3); client.EnqueueContext(uncertain);
            var replayed = await client.WaitForDeliveryAsync(uncertain.ContextId, token);
            Check(replayed.Duplicate && client.GetDelivery(uncertain.ContextId)!.Attempts >= 2, "lost service receipt retries the same message and accepts its duplicate receipt");
            Check(peer.Contracts.Where(c => c.Id == uncertain.ContextId).Select(c => c.Payload).Distinct().Count() == 1, "network retry never regenerates IDs, sequence, timestamp, or content");

            peer.SuppressReceiptOnce = true;
            var timedOut = Context(5); client.EnqueueContext(timedOut);
            await client.WaitForDeliveryAsync(timedOut.ContextId, token);
            Check(observedFailures.Any(e => e is DriverTimeoutException), "request timeout is exposed as a typed retryable failure and delivery resumes automatically");

            peer.TransientFailures = 2;
            var transient = Context(4); client.EnqueueContext(transient); await client.WaitForDeliveryAsync(transient.ContextId, token);
            Check(client.GetDelivery(transient.ContextId)!.Attempts >= 3, "503 service failures are retried automatically");
            Check(observedFailures.Any(e => e is DriverServiceException { Code: 503, IsRetryable: true }), "transient service error retains structured code and retry policy");
            foreach (var code in new[] { 400, 403, 409 })
            {
                peer.RejectionCode = code;
                var rejected = Context(10 + code); var behind = Context(20 + code);
                client.EnqueueContext(rejected); client.EnqueueContext(behind);
                try { await client.WaitForDeliveryAsync(rejected.ContextId, token); Check(false, "permanent rejection reported"); }
                catch (DriverDeliveryBlockedException error) { Check(error.Code == code && !error.IsRetryable, "typed permanent rejection retains its service code"); }
                Check(client.GetDelivery(rejected.ContextId)?.Rejection?.Errors?.ContainsKey("test") == true, "structured service validation errors remain inspectable in durable delivery state");
                Check(client.GetDelivery(behind.ContextId)!.Attempts == 0, "later events cannot overtake a blocked contract");
                var attempts = client.GetDelivery(rejected.ContextId)!.Attempts; await Task.Delay(350, token);
                Check(client.GetDelivery(rejected.ContextId)!.Attempts == attempts, "permanent rejection does not create a retry storm");
                peer.RejectionCode = 0; client.RetryBlockedMessage(rejected.ContextId);
                await client.WaitForDeliveryAsync(rejected.ContextId, token); await client.WaitForDeliveryAsync(behind.ContextId, token);
            }
            peer.WrongReceiptOnce = true;
            var wrong = Context(900); client.EnqueueContext(wrong);
            await Until(() => client.Status.State == DriverConnectionState.Paused);
            Check(client.Status.Error is DriverProtocolException && client.GetDelivery(wrong.ContextId)!.State == DeliveryState.Pending, "mismatched receipt pauses safely without deleting the event");
            client.Resume(); await client.WaitForDeliveryAsync(wrong.ContextId, token);

            await peer.NotifyAsync("test-cycle", 101, "recording", token);
            await Until(() => client.ReadNotifications("test-cycle").Count == 1);
            await peer.NotifyAsync("test-cycle", 101, "recording", token); await Task.Delay(150, token);
            Check(client.ReadNotifications("test-cycle").Count == 1, "replayed notification ID is durably deduplicated");
            // No acknowledgment: reopening must still expose this confirmation.
        }
        await using (var reopened = new PersistentDriverClient(Options("main")))
        {
            Check(reopened.ReadNotifications("test-cycle").Single().Id == 101, "unread confirmation survives a Driver restart");
            reopened.AcknowledgeNotification("test-cycle", 101); reopened.Start();
            await Until(() => peer.Subscriptions.Any(s => s.Execution == "test-cycle" && s.After == 101));
            Check(true, "reconnect resumes the persisted application-acknowledged cursor");
            reopened.Subscribe("next-cycle");
            await Until(() => peer.Subscriptions.Any(s => s.Execution == "next-cycle"));
            await peer.NotifyAsync("next-cycle", 102, "completed", token);
            await Until(() => reopened.ReadNotifications("next-cycle").Count == 1);
            Check(reopened.ReadNotifications("next-cycle")[0].ExecutionId == "next-cycle", "new execution subscription replaces the old connection subscription");
        }

        var credential = new string('x', 64);
        await using (var rejected = new PersistentDriverClient(Options("auth", provider: _ => ValueTask.FromResult(credential))))
        {
            var item = Context(1); rejected.EnqueueContext(item); rejected.Start();
            await Until(() => rejected.Status.State == DriverConnectionState.Paused);
            Check(rejected.Status.Error is DriverServiceException { Code: 401, IsRetryable: false }, "authentication failure exposes typed 401 and pauses automatic retries");
            credential = key; rejected.Resume(); await rejected.WaitForDeliveryAsync(item.ContextId, token);
            Check(true, "credential provider is re-read after explicit resume");
        }
        await using (var untrusted = new PersistentDriverClient(Options("certificate", trust: false)))
        {
            untrusted.Start(); await Until(() => untrusted.Status.State == DriverConnectionState.Paused);
            Check(untrusted.Status.Error is DriverCertificateException { IsRetryable: false }, "untrusted certificate produces a typed non-retryable TLS failure");
        }

        var callbacks = 0; var failHandler = true; var callbackIds = new ConcurrentQueue<long>(); var receivedData = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var automatic = new PersistentDriverClient(Options("callbacks", handler: (notification, _) =>
        {
            Interlocked.Increment(ref callbacks);
            if (Volatile.Read(ref failHandler)) throw new InvalidOperationException("Test application failure.");
            callbackIds.Enqueue(notification.Id); return ValueTask.CompletedTask;
        }, dataHandler: (data, _) => { receivedData.TrySetResult(data.Payload.GetProperty("test").GetBoolean()); return ValueTask.CompletedTask; })))
        {
            automatic.Subscribe("callback-cycle"); automatic.Start();
            await Until(() => peer.Subscriptions.Any(s => s.Execution == "callback-cycle"));
            await peer.NotifyAsync("callback-cycle", 201, "recording", token);
            await Until(() => automatic.NotificationProcessingError is DriverNotificationHandlerException);
            Check(callbacks >= 1 && callbackIds.IsEmpty, "failed callback does not acknowledge or discard its durable confirmation");
            Volatile.Write(ref failHandler, false); await Until(() => callbackIds.Count == 1);
            await peer.NotifyAsync("callback-cycle", 201, "recording", token); await Task.Delay(250, token);
            Check(callbackIds.Count == 1, "successful callback acknowledgment suppresses replayed service IDs");
            await peer.SendDataAsync(token);
            Check(await receivedData.Task.WaitAsync(token), "unsolicited service data reaches application callback without an application request");
        }
        await using (var operations = new PersistentDriverClient(Options("operations")))
        {
            var context = Context(1); context.ExecutionId = "high-level";
            var start = operations.StartRecording(context);
            Check(operations.StartRecording(context) == start, "high-level start is idempotent before connection");
            var end = operations.StopRecording(context.ExecutionId, DateTimeOffset.UtcNow);
            Check(operations.StopRecording(context.ExecutionId, DateTimeOffset.UtcNow.AddSeconds(5)) == end, "repeated high-level stop retains its original identity and timestamp");
            try { operations.AbortRecording(context.ExecutionId, DateTimeOffset.UtcNow); Check(false, "end cannot become abort"); } catch (DriverMessageIdentityException) { Check(true, "a queued normal completion cannot become an abort"); }
            operations.Start(); await operations.WaitForDeliveryAsync(end, token);
            var messages = peer.Contracts.Where(c => c.Execution == "high-level").ToArray();
            Check(messages.Select(c => c.Kind).SequenceEqual(["context", "event", "event"]), "high-level API sends context, start, and end in source order");
            Check(messages.Select(c => JsonDocument.Parse(c.Payload).RootElement.GetProperty("sequence").GetInt64()).SequenceEqual([1L, 2L, 3L]), "high-level API allocates persistent source sequences");
            operations.PurgeDeliveredBefore(DateTimeOffset.UtcNow.AddDays(1));
            Check(operations.AllocateSequence(context.DriverSessionId) == 4, "source sequence high-water mark survives receipt retention operations");
        }
        await using (var atomic = new PersistentDriverClient(Options("atomic", 1)))
        {
            var context = Context(1); context.ExecutionId = "atomic";
            try { atomic.StartRecording(context); Check(false, "compound start observes capacity"); } catch (DriverQueueFullException) { Check(true, "compound start observes capacity"); }
            Check(atomic.GetDelivery(context.ContextId) is null, "failed compound start rolls back context and generated event atomically");
        }
        await using (var restored = new PersistentDriverClient(Options("operations")))
        {
            var operation = restored.GetRecordingOperation("high-level");
            Check(operation?.EndMessageId is { } end && restored.GetDelivery(end)?.State == DeliveryState.Delivered, "high-level operation and delivery identities remain discoverable after restart");
        }
        await using (var cancelled = new PersistentDriverClient(Options("cancelled")))
        {
            var context = Context(1); cancelled.EnqueueContext(context);
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            try { await cancelled.WaitForDeliveryAsync(context.ContextId, cancel.Token); Check(false, "delivery wait cancels"); } catch (OperationCanceledException) { Check(true, "delivery wait cancels"); }
            Check(cancelled.GetDelivery(context.ContextId)?.State == DeliveryState.Pending, "cancelling a caller wait never removes its durable event");
        }
        try
        {
            await using var wrongMachine = new PersistentDriverClient(new DriverClientOptions { Host = "localhost", MachineId = Guid.NewGuid(), QueueDirectory = Path.Combine(directory, "main"), ApiKeyProvider = _ => ValueTask.FromResult(key) });
            Check(false, "queue cannot be reused for another machine");
        }
        catch (DriverQueueIdentityException) { Check(true, "queue cannot be reused for another machine"); }

        // Abruptly terminate a separate queue producer after its commit, without running Dispose or a graceful shutdown.
        var crashDirectory = Path.Combine(directory, "crash");
        var crashInfo = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { typeof(Program).Assembly.Location, "--client-crash-fixture", crashDirectory }) crashInfo.ArgumentList.Add(arg);
        using (var child = Process.Start(crashInfo)!) { await child.WaitForExitAsync(token); Check(child.ExitCode != 0, "crash fixture terminated without graceful queue disposal"); }
        var crashedContract = JsonSerializer.Deserialize<MachiningContext>(File.ReadAllText(Path.Combine(crashDirectory, "contract.json")), SocketProtocol.Json)!;
        await using (var recovered = new PersistentDriverClient(Options("crash")))
        {
            Check(recovered.GetDelivery(crashedContract.ContextId)?.State == DeliveryState.Pending, "committed queue survives abrupt producer termination");
            recovered.Start(); await recovered.WaitForDeliveryAsync(crashedContract.ContextId, token);
            Check(true, "next Driver process automatically delivers the crash-recovered contract");
        }
        foreach (var file in Directory.GetFiles(directory, "driver.db", SearchOption.AllDirectories))
            Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(key, StringComparison.Ordinal), "API key is absent from durable database files");
        Console.WriteLine("Reusable persistent Driver client checks passed.");
    }

    /// <summary>Child-process crash fixture: commit a contract, publish its test identity, and terminate without disposal.</summary>
    private static void PersistentClientCrashFixture(string directory)
    {
        var context = Context(1);
        var client = new PersistentDriverClient(new DriverClientOptions { Host = "localhost", MachineId = context.MachineId, QueueDirectory = directory, ApiKeyProvider = _ => ValueTask.FromResult(new string('k', 64)) });
        client.EnqueueContext(context);
        File.WriteAllText(Path.Combine(directory, "contract.json"), JsonSerializer.Serialize(context, SocketProtocol.Json));
        Process.GetCurrentProcess().Kill();
    }

    /// <summary>Controllable TLS peer implementing protocol v1 and injecting response loss, permanent errors, and malformed receipts.</summary>
    private sealed class ClientTestPeer : IAsyncDisposable
    {
        private readonly X509Certificate2 certificate;
        private readonly ConcurrentDictionary<Guid, PeerConnection> connections = new();
        private readonly ConcurrentDictionary<Guid, Task> tasks = new();
        private readonly ConcurrentDictionary<Guid, byte> accepted = new();
        private TcpListener? listener; private CancellationTokenSource? lifetime; private Task? acceptLoop;
        private int authentications;
        public int Port { get; } = FreePort();
        public string CaPath { get; }
        public int Authentications => Volatile.Read(ref authentications);
        public ConcurrentQueue<(Guid Id, string Kind, string Execution, string Payload)> Contracts { get; } = new();
        public ConcurrentQueue<(string Execution, long After)> Subscriptions { get; } = new();
        public volatile int RejectionCode;
        public int TransientFailures;
        public volatile bool DropAfterAcceptOnce, WrongReceiptOnce, SuppressReceiptOnce;

        /// <summary>Creates a temporary authority and server certificate without changing Windows certificate trust.</summary>
        public ClientTestPeer(string directory)
        {
            using var caKey = RSA.Create(2048); var caRequest = new CertificateRequest("CN=Driver client isolated CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true)); caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
            CaPath = Path.Combine(directory, "ca.cer"); File.WriteAllBytes(CaPath, ca.Export(X509ContentType.Cert));
            using var key = RSA.Create(2048); var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("localhost"); san.AddIpAddress(IPAddress.Loopback); request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true)); request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
            using var publicPart = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(16));
            using var privatePart = publicPart.CopyWithPrivateKey(key);
            certificate = X509CertificateLoader.LoadPkcs12(privatePart.Export(X509ContentType.Pfx), null);
        }

        /// <summary>Starts or restarts the same endpoint while retaining simulated service deduplication state.</summary>
        public Task StartAsync()
        {
            lifetime = new CancellationTokenSource(); listener = new TcpListener(IPAddress.Loopback, Port); listener.Start();
            acceptLoop = AcceptAsync(lifetime.Token); return Task.CompletedTask;
        }

        /// <summary>Accepts clients and tracks each handler so test shutdown cannot leave orphaned TLS tasks.</summary>
        private async Task AcceptAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var socket = await listener!.AcceptTcpClientAsync(token); var id = Guid.NewGuid();
                    tasks[id] = HandleAsync(id, socket, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        /// <summary>Implements the protocol without production side effects and injects controlled service failures.</summary>
        private async Task HandleAsync(Guid id, TcpClient socket, CancellationToken token)
        {
            using (socket) using (var stream = new SslStream(socket.GetStream(), false))
            {
                var connection = new PeerConnection(stream);
                try
                {
                    await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, token);
                    var hello = await SocketProtocol.ReadAsync(stream, token);
                    if (hello.Payload.GetProperty("apiKey").GetString() != new string('k', 64)) { await connection.Send(SocketMessage.Create("error", hello.RequestId, new { code = 401 }), token); return; }
                    await connection.Send(SocketMessage.Create("welcome", hello.RequestId, new { protocolVersion = 1, machineId = hello.Payload.GetProperty("machineId").GetGuid() }), token);
                    connections[id] = connection; Interlocked.Increment(ref authentications);
                    while (!token.IsCancellationRequested)
                    {
                        var message = await SocketProtocol.ReadAsync(stream, token);
                        if (message.Type == "subscribe")
                        {
                            connection.Execution = message.Payload.GetProperty("executionId").GetString()!;
                            Subscriptions.Enqueue((connection.Execution, message.Payload.GetProperty("after").GetInt64()));
                            await connection.Send(SocketMessage.Create("subscribed", message.RequestId, message.Payload), token);
                        }
                        else if (message.Type == "ping") await connection.Send(SocketMessage.Create("pong", message.RequestId, new { }), token);
                        else if (message.Type is "context" or "event")
                        {
                            var messageId = message.Payload.GetProperty(message.Type == "context" ? "contextId" : "eventId").GetGuid();
                            Contracts.Enqueue((messageId, message.Type, message.Payload.GetProperty("executionId").GetString() ?? "", message.Payload.GetRawText()));
                            var code = RejectionCode;
                            if (Volatile.Read(ref TransientFailures) > 0) { Interlocked.Decrement(ref TransientFailures); code = 503; }
                            if (code != 0) { await connection.Send(SocketMessage.Create("error", message.RequestId, new { code, title = "Injected service failure", errors = new Dictionary<string, string[]> { ["test"] = ["Rejected for testing"] } }), token); continue; }
                            var duplicate = !accepted.TryAdd(messageId, 0);
                            if (DropAfterAcceptOnce) { DropAfterAcceptOnce = false; return; }
                            if (SuppressReceiptOnce) { SuppressReceiptOnce = false; continue; }
                            var receiptId = WrongReceiptOnce ? Guid.NewGuid() : messageId; WrongReceiptOnce = false;
                            await connection.Send(SocketMessage.Create("receipt", message.RequestId, new { code = 202, receipt = new DriverReceipt(receiptId, "pending", duplicate, DateTimeOffset.UtcNow) }), token);
                        }
                    }
                }
                catch (Exception error) when (error is IOException or AuthenticationException or OperationCanceledException or SocketException) { }
                finally { connections.TryRemove(id, out _); }
            }
        }

        /// <summary>Sends recording confirmations independently of application requests.</summary>
        public async Task NotifyAsync(string execution, long id, string state, CancellationToken token)
        {
            foreach (var connection in connections.Values.Where(c => c.Execution == execution))
                await connection.Send(SocketMessage.Create("notification", Guid.NewGuid(), new { machineId = Context().MachineId, executionId = execution, notification = new { id, atUtc = DateTimeOffset.UnixEpoch.AddSeconds(id), state, detail = (string?)null } }), token);
        }

        /// <summary>Sends a generic unsolicited live message for callback verification.</summary>
        public async Task SendDataAsync(CancellationToken token)
        {
            foreach (var connection in connections.Values) await connection.Send(SocketMessage.Create("data", Guid.NewGuid(), new { test = true }), token);
        }

        /// <summary>Stops the endpoint and all active handlers while keeping its durable simulation state in memory.</summary>
        public async Task StopAsync()
        {
            if (lifetime is null) return;
            lifetime.Cancel(); listener?.Stop(); if (acceptLoop is not null) await acceptLoop;
            await Task.WhenAll(tasks.Values); tasks.Clear(); lifetime.Dispose(); lifetime = null;
        }

        /// <summary>Releases the endpoint and temporary certificate after every client has been disposed.</summary>
        public async ValueTask DisposeAsync() { await StopAsync(); certificate.Dispose(); }

        /// <summary>
        /// Represents one controlled TLS peer connection used to inject acknowledgments, interruptions
        /// and unsolicited service data.
        /// </summary>
        private sealed class PeerConnection(SslStream stream)
        {
            private readonly SemaphoreSlim writes = new(1);
            public string? Execution;

            /// <summary>Serializes scripted replies and server-initiated messages on the same TLS stream.</summary>
            public async Task Send(SocketMessage message, CancellationToken token)
            {
                await writes.WaitAsync(token); try { await SocketProtocol.WriteAsync(stream, message, token); } finally { writes.Release(); }
            }
        }
    }
}
