// Module: SocketChecks.cs
// Integration tests with a real service, TLS, a temporary CA, and ports/data isolated from the user's installation.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service.Persistence;

namespace MachiningMonitor.Checks;

/// <summary>
/// Contains authenticated Driver socket checks for machine scope, correlated replies and unsolicited
/// service delivery.
/// </summary>
internal static partial class Program
{

    /// <summary>Requests an ephemeral local port from the system for each test process.</summary>
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Verifies TLS security, HTTP/TCP compatibility, unsolicited delivery, and simulator behavior.</summary>
    private static async Task CheckSocketsAsync(string root, string dll)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var directory = Path.Combine(root, "tcp");
        Directory.CreateDirectory(directory);
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=MachiningMonitor isolated test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
        var caPath = Path.Combine(directory, "test-ca.cer");
        File.WriteAllBytes(caPath, ca.Export(X509ContentType.Cert));
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
        using var publicCertificate = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(16));
        using var certificate = publicCertificate.CopyWithPrivateKey(rsa);
        var pfx = Path.Combine(directory, "test-only.pfx");
        File.WriteAllBytes(pfx, certificate.Export(X509ContentType.Pfx));
        var httpPort = FreePort();
        var tcpPort = FreePort();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var otherKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var process = StartService(dll, Path.Combine(directory, "data"), httpPort, key, otherKey, "", tcpPort, pfx);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        try
        {
            await WaitForService(http, process);
            // Production reference client must reject our untrusted certificate. No trust store is changed by tests.
            using (var client = new DriverSocketClient("localhost", tcpPort, key, Context().MachineId, "test-cycle"))
            {
                try { await client.RequestAsync("ping", new { }, token); Check(false, "untrusted TLS certificate refused"); }
                catch (AuthenticationException) { Check(true, "reference Driver validates TLS certificate trust"); }
            }
            using (var client = new DriverSocketClient("localhost", tcpPort, key, Context().MachineId, "test-cycle", caPath))
            {
                Check((await client.RequestAsync("ping", new { }, token)).Type == "pong", "reference Driver connects with explicit trusted test CA");
                using var push = await http.PostAsJsonAsync($"/api/v6/drivers/{Context().MachineId}/send", new { simulator = true }, token);
                SocketMessage? received = null;
                for (var i = 0; i < 50 && received is null; i++) { client.TryReceive(out received); if (received is null) await Task.Delay(20, token); }
                Check(received?.Type == "data" && received.Payload.GetProperty("simulator").GetBoolean(), "reference client receives and acknowledges unsolicited data");
            }
            var previousCa = Environment.GetEnvironmentVariable("MACHININGMONITOR_TLS_CA");
            var previousQueue = Environment.GetEnvironmentVariable("DRIVERSIMULATOR_QUEUE_HOME");
            try
            {
                Environment.SetEnvironmentVariable("MACHININGMONITOR_TLS_CA", caPath);
                Environment.SetEnvironmentVariable("DRIVERSIMULATOR_QUEUE_HOME", Path.Combine(directory, "simulator-queues"));
                using var simulator = new DriverSimulator.SimulationSession($"tls://localhost:{tcpPort}", Context().MachineId, key, "SOCKET-SIM.NC");
                var receivedData = false;
                var serviceMessages = new ConcurrentQueue<DriverSimulator.SimulationNotification>();
                simulator.ServiceNotificationReceived += serviceMessages.Enqueue;
                simulator.SocketDataReceived += _ => receivedData = true;
                await simulator.StartAsync();
                Check(simulator.StartAccepted, "simulator sends context and start over TLS sockets");
                using var send = await http.PostAsJsonAsync($"/api/v6/drivers/{Context().MachineId}/send", new { test = "simulator" }, token);
                for (var i = 0; i < 50 && !receivedData; i++) { await simulator.NotificationsAsync(); if (!receivedData) await Task.Delay(20, token); }
                Check(receivedData, "simulator receives service data through socket event");
                await simulator.StopAsync();
                Check(simulator.EndAccepted, "simulator sends end over same TLS connection");
                // A status reply is a snapshot, not an unsolicited operation confirmation.
                await simulator.StatusAsync();
                await simulator.StatusAsync();
                Check(serviceMessages.All(n => n.Id > 0 && n.ExecutionId == simulator.ExecutionId), "TCP confirmations carry service notification IDs and execution scope rather than status snapshots");
                for (var attempt = 0; attempt < 50 && serviceMessages.Count == 0; attempt++)
                {
                    await simulator.NotificationsAsync();
                    if (serviceMessages.Count == 0) await Task.Delay(100, token);
                }
                Check(serviceMessages.Count > 0, "simulator receives recording operation confirmations pushed by the service over TLS");
                await simulator.NotificationsAsync();
                await simulator.NotificationsAsync();
                Check(serviceMessages.Select(n => n.Id).Distinct().Count() == serviceMessages.Count, "consumed TCP notifications are presented once per service ID");
                Check(DriverSimulator.SimulatorLog.ServiceConfirmation(simulator.TransportName, serviceMessages.First()).StartsWith("Serviço: ", StringComparison.Ordinal), "TCP confirmation identifies its service origin without transport metadata");
            }
            finally { Environment.SetEnvironmentVariable("MACHININGMONITOR_TLS_CA", previousCa); Environment.SetEnvironmentVariable("DRIVERSIMULATOR_QUEUE_HOME", previousQueue); }
            // Optionally exercises the published executable as well as the class used by the UI.
            var publishedSimulator = Environment.GetEnvironmentVariable("MACHININGMONITOR_TEST_SIMULATOR");
            if (!string.IsNullOrWhiteSpace(publishedSimulator))
            {
                var info = new System.Diagnostics.ProcessStartInfo(publishedSimulator) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "--console", $"tls://localhost:{tcpPort}", Context().MachineId.ToString(), "1", "PUBLISHED-TCP.NC" }) info.ArgumentList.Add(argument);
                info.Environment["MACHININGMONITOR_API_KEY"] = key;
                info.Environment["MACHININGMONITOR_TLS_CA"] = caPath;
                using var executable = System.Diagnostics.Process.Start(info)!;
                var stdout = executable.StandardOutput.ReadToEndAsync(token);
                var stderr = executable.StandardError.ReadToEndAsync(token);
                try { await executable.WaitForExitAsync(token); }
                finally { if (!executable.HasExited) executable.Kill(true); }
                var output = await stdout;
                var errors = await stderr;
                Check(executable.ExitCode == 0, "published simulator completes TCP lifecycle: " + errors);
                Check(output.Contains("TCP context and start durably accepted", StringComparison.Ordinal), "published simulator reports socket acceptance");
            }

            // Test client pinned only to the temporary certificate; never used by the simulator or service.
            async Task<(TcpClient Socket, SslStream Stream)> Connect(string credential, Guid? machine = null)
            {
                var socket = new TcpClient();
                await socket.ConnectAsync("localhost", tcpPort, token);
                // Test-only pin to the exact ephemeral certificate. Production client has no validation bypass.
                var stream = new SslStream(socket.GetStream(), false, (_, cert, _, _) => cert?.GetCertHashString() == certificate.Thumbprint);
                await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, token);
                await SocketProtocol.WriteAsync(stream, SocketMessage.Create("hello", Guid.NewGuid(), new { apiKey = credential, machineId = machine ?? Context().MachineId }), token);
                return (socket, stream);
            }

            var bad = await Connect(otherKey);
            using (bad.Socket) using (bad.Stream)
                Check((await SocketProtocol.ReadAsync(bad.Stream, token)).Type == "error", "wrong machine scope refused during authentication");
            var invalid = await Connect(new string('x', 64));
            using (invalid.Socket) using (invalid.Stream)
                Check((await SocketProtocol.ReadAsync(invalid.Stream, token)).Payload.GetProperty("code").GetInt32() == 401, "invalid key refused");

            var connected = await Connect(key);
            using (connected.Socket) using (connected.Stream)
            {
                var stream = connected.Stream;
                Check((await SocketProtocol.ReadAsync(stream, token)).Type == "welcome", "TLS handshake and Driver authentication");
                Check(stream.IsEncrypted && stream.IsAuthenticated, "encrypted authenticated socket");
                // Ignores unsolicited messages in this assertion and waits only for the correlated request's response.
                async Task<SocketMessage> Exchange(string type, object payload)
                {
                    var id = Guid.NewGuid();
                    await SocketProtocol.WriteAsync(stream, SocketMessage.Create(type, id, payload), token);
                    while (true)
                    {
                        var response = await SocketProtocol.ReadAsync(stream, token);
                        if (response.RequestId == id) return response;
                    }
                }
                var context = Context();
                var accepted = await Exchange("context", context);
                Check(accepted.Type == "receipt" && accepted.Payload.GetProperty("code").GetInt32() == 202, "TCP durable local acceptance while SQL unavailable");
                using var duplicate = await http.PostAsJsonAsync("/api/v6/contexts", context, MessageEnvelope.Json, token);
                Check(duplicate.StatusCode == HttpStatusCode.Accepted && (await duplicate.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("duplicate").GetBoolean(), "HTTP retry deduplicates TCP context");
                var repeated = await Exchange("context", context);
                Check(repeated.Payload.GetProperty("receipt").GetProperty("duplicate").GetBoolean(), "TCP retry deduplicates same context");
                context.ProgramName = "CHANGED.NC";
                Check((await Exchange("context", context)).Payload.GetProperty("code").GetInt32() == 409, "conflicting identity refused across transports");
                var forbidden = Context(40); forbidden.MachineId = Guid.NewGuid();
                Check((await Exchange("context", forbidden)).Payload.GetProperty("code").GetInt32() == 403, "connection cannot send for another machine");
                Check((await Exchange("context", new { })).Payload.GetProperty("code").GetInt32() == 400, "invalid contract refused");
                Check((await Exchange("unknown", new { })).Type == "error", "unknown protocol operation refused");
                Check((await Exchange("ping", new { })).Type == "pong", "bidirectional ping response");
                var start = new MachiningEvent { EventId = Guid.NewGuid(), MachineId = context.MachineId, DriverSessionId = context.DriverSessionId, Sequence = 2, ContextId = context.ContextId, ExecutionId = "test-cycle", OccurredAtUtc = DateTimeOffset.UtcNow, Occurrence = EventOccurrence.ExecutionStarted };
                Check((await Exchange("event", start)).Type == "receipt", "execution event accepted over TCP");
                // A subscription must receive an unsolicited lifecycle notification, without polling notifications.
                Check((await Exchange("subscribe", new { executionId = "test-cycle", after = 0 })).Type == "subscribed", "recording notification subscription");
                SocketMessage notification;
                do { notification = await SocketProtocol.ReadAsync(stream, token); } while (notification.Type != "notification");
                var notificationId = notification.Payload.GetProperty("notification").GetProperty("id").GetInt64();
                Check(notificationId > 0 && notification.Payload.GetProperty("machineId").GetGuid() == Context().MachineId, "service pushes scoped recording notification");
                var status = await Exchange("status", new { executionId = "test-cycle" });
                Check(status.Type == "status" && status.Payload.GetProperty("execution").ValueKind == JsonValueKind.Object, "recording state available over TCP");

                using var unauthorized = new HttpClient { BaseAddress = http.BaseAddress };
                unauthorized.DefaultRequestHeaders.Add("X-Api-Key", otherKey);
                using var denied = await unauthorized.PostAsJsonAsync($"/api/v6/drivers/{Context().MachineId}/send", new { test = true }, token);
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "unauthorized service-to-Driver send refused");
                using var sent = await http.PostAsJsonAsync($"/api/v6/drivers/{Context().MachineId}/send", new { test = "v66-bidirectional" }, token);
                Check(sent.StatusCode == HttpStatusCode.Accepted, "service accepts live data for connected Driver");
                SocketMessage data;
                do { data = await SocketProtocol.ReadAsync(stream, token); } while (data.Type != "data");
                Check(data.Payload.GetProperty("test").GetString() == "v66-bidirectional", "Driver receives service data on original connection");
                await SocketProtocol.WriteAsync(stream, SocketMessage.Create("dataAck", data.RequestId, new { received = true }), token);

                // Frames may be split across reads or concatenated in one TCP write.
                using var frames = new MemoryStream();
                var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid();
                await SocketProtocol.WriteAsync(frames, SocketMessage.Create("ping", firstId, new { }), token);
                await SocketProtocol.WriteAsync(frames, SocketMessage.Create("ping", secondId, new { }), token);
                var bytes = frames.ToArray();
                await stream.WriteAsync(bytes.AsMemory(0, 2), token);
                await stream.WriteAsync(bytes.AsMemory(2), token);
                var replies = new HashSet<Guid>();
                while (replies.Count < 2)
                {
                    var reply = await SocketProtocol.ReadAsync(stream, token);
                    if (reply.Type == "pong") replies.Add(reply.RequestId);
                }
                Check(replies.SetEquals([firstId, secondId]), "fragmented and concatenated frames correlated correctly");
                // Length is rejected before a body allocation/read.
                var header = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(header, SocketProtocol.MaximumFrameBytes + 1);
                await stream.WriteAsync(header, token);
                try { await SocketProtocol.ReadAsync(stream, token); Check(false, "oversized frame closes connection"); }
                catch (IOException) { Check(true, "oversized frame closes connection"); }
            }
            var reconnect = await Connect(key);
            using (reconnect.Socket) using (reconnect.Stream)
            {
                await SocketProtocol.ReadAsync(reconnect.Stream, token);
                await SocketProtocol.WriteAsync(reconnect.Stream, SocketMessage.Create("subscribe", Guid.NewGuid(), new { executionId = "test-cycle", after = 0 }), token);
                SocketMessage replay;
                do { replay = await SocketProtocol.ReadAsync(reconnect.Stream, token); } while (replay.Type != "notification");
                Check(replay.Payload.GetProperty("notification").GetProperty("id").GetInt64() > 0, "reconnection replays persisted notifications by cursor");
            }
        }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
        Console.WriteLine("TCP/TLS integration checks passed.");
    }
}
