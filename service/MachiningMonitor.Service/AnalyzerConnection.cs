using System.Text.Json;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service;

// One authenticated channel per machine/configuration. Framing and request/ack pairs
// are serialized; idle prepare/ping never starts audio or renews an analysis lease.

/// <summary>
/// Serializes requests on one service-owned TLS channel and reannounces analysis sessions after
/// reconnection.
/// </summary>
internal sealed class AnalyzerConnection(string host, int port, string pin, Func<AnalysisMachine[]>? directory=null) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly HashSet<Guid> announced = [];
    private TcpClient? socket;
    private SslStream? stream;
    private bool directorySupported;
    private string? directorySnapshot;

    /// <summary>
    /// Connects and validates the Analyzer, announces an unannounced session and requires a correlated
    /// acknowledgment within the transport deadline.
    /// </summary>
    /// <remarks>
    /// The return value reports whether this call announced a session on the channel, not physical media
    /// completion. A failed exchange resets transport state so the coordinator can retry with the same
    /// session identity.
    /// </remarks>
    public async Task<bool> Send(string type, object payload, CancellationToken token, AnalysisStart? start = null, bool requireAudio = true)
    {
        await gate.WaitAsync(token);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            if (stream is null)
            {
                socket = new TcpClient { NoDelay = true };
                var addresses = await Dns.GetHostAddressesAsync(host, deadline.Token);
                // localhost commonly resolves to ::1 first while the Analyzer listens on IPv4.
                // Prefer matching IPv4 endpoints without changing the TLS identity (host).
                await socket.ConnectAsync(addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray(), port, deadline.Token);
                stream = new SslStream(socket.GetStream(), false, (_, cert, _, errors) =>
                {
                    if (pin.Length == 0) return errors == SslPolicyErrors.None;
                    if (cert is null || (errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return false;
                    using var certificate = new X509Certificate2(cert);
                    return certificate.NotBefore.ToUniversalTime() <= DateTime.UtcNow && certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow &&
                        CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.RawData), Convert.FromHexString(pin));
                });
                await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, deadline.Token);
            }
            // Negotiate the optional inventory command before using it; older
            // Analyzer implementations continue receiving their existing protocol.
            if(directory is not null&&directorySnapshot is null)
            {
                var ready=await Exchange("analysis.ping",new{},deadline.Token);
                directorySupported=ready.TryGetProperty("capabilities",out var capabilities)&&capabilities.ValueKind==JsonValueKind.Array&&capabilities.EnumerateArray().Any(c=>c.GetString()=="machineList");
                directorySnapshot="";
            }
            if(directorySupported&&directory is not null)
            {
                var machines=directory();var snapshot=JsonSerializer.Serialize(machines,SocketProtocol.Json);
                if(snapshot!=directorySnapshot){await Exchange("analysis.machineList",new{machines},deadline.Token);directorySnapshot=snapshot;}
            }
            var started = false;
            if (start is not null && !announced.Contains(start.SessionId))
            {
                await Exchange(AnalysisProtocol.Start, start, deadline.Token);
                announced.Add(start.SessionId);
                started = true;
            }
            if (type != AnalysisProtocol.Start || start is null)
                await Exchange(type, payload, deadline.Token, start?.WaitForAudio == true && requireAudio);
            if (type == AnalysisProtocol.Stop && payload is AnalysisStop stop) announced.Remove(stop.SessionId);
            return started;
        }
        catch { Reset(); throw; }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Sends one framed command and validates its acknowledgment, rejecting unavailable audio when
    /// playback requires readiness.
    /// </summary>
    private async Task<JsonElement> Exchange(string type, object payload, CancellationToken token, bool requireAudio = false)
    {
        var id = Guid.NewGuid();
        await SocketProtocol.WriteAsync(stream!, SocketMessage.Create(type, id, payload), token);
        var reply = await SocketProtocol.ReadAsync(stream!, token);
        if (reply.Type != AnalysisProtocol.Accepted || reply.RequestId != id) throw new IOException("Analyzer did not acknowledge the command.");
        if (requireAudio && (type is "analysis.data" or "analysis.heartbeat") && reply.Payload.Deserialize<AnalysisAccepted>(SocketProtocol.Json)?.State == "audioReconnecting")
            throw new IOException("Audio is interrupted; playback must resynchronize.");
        return reply.Payload.Clone();
    }

    /// <summary>
    /// Closes transport resources and forgets announcements so reconnecting reestablishes each analysis
    /// session.
    /// </summary>
    private void Reset() { stream?.Dispose(); socket?.Dispose(); stream = null; socket = null; announced.Clear();directorySnapshot=null;directorySupported=false; }

    /// <summary>
    /// Closes the Analyzer channel without fabricating an execution-end command.
    /// </summary>
    public void Dispose() => Reset();
}
