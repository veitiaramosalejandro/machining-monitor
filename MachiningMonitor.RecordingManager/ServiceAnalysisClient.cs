using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MachiningMonitor.RecordingManager;

// No Analyzer socket/protocol implementation is part of RecordingManager.
// Every analysis command uses the existing v138 Service HTTPS API.

/// <summary>Sends playback commands exclusively to the Service HTTPS API.</summary>
internal sealed class ServiceAnalysisClient : IDisposable
{
    private readonly HttpClient client;

    /// <summary>Sends playback commands exclusively to the Service HTTPS API.</summary>
    public ServiceAnalysisClient(string host, int port, string pin, string key)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        if (pin.Length > 0) handler.ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
            cert is not null && (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0 &&
            cert.NotBefore.ToUniversalTime() <= DateTime.UtcNow && cert.NotAfter.ToUniversalTime() > DateTime.UtcNow &&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.RawData), Convert.FromHexString(pin));
        client = new HttpClient(handler) { BaseAddress = new UriBuilder("https", host, port).Uri, Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
    }

    /// <summary>Submits the shared playback request to the existing Service endpoint.</summary>
    public Task Playback(PlaybackAnalysisRequest request, CancellationToken token) => Post("/api/analysis/playback", request, token);

    /// <summary>Stops the identified analysis session and revokes its manager-owned audio resources.</summary>
    public Task Stop(Guid machine, Guid session, CancellationToken token) => Post($"/api/analysis/playback/{machine}/{session}/stop", new { }, token);

    /// <summary>Posts an authenticated HTTPS command and requires a successful Service response.</summary>
    private async Task Post(string path, object body, CancellationToken token)
    {
        using var response = await client.PostAsJsonAsync(path, body, token);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("O serviço não confirmou o pedido de análise.", null, response.StatusCode);
    }

    /// <summary>Releases the resources owned by this instance.</summary>
    public void Dispose() => client.Dispose();
}
