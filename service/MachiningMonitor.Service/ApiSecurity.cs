// Module: ApiSecurity.cs
// Authenticates hashed API keys and enforces exact machine scopes and production HTTPS.

using System.Security.Cryptography;
using System.Text;

namespace MachiningMonitor.Service;

/// <summary>Authenticates per-application API keys and restricts access to configured machines.</summary>
public static class ApiSecurity
{
    public const string ClientItem = "MachiningMonitor.Client";

    /// <summary>Checks that client identities, key hashes, machine scopes, and quality sources form a valid startup configuration.</summary>
    public static bool IsValid(SecurityOptions options) => options.Clients.Length > 0 &&
        options.Clients.All(x => !string.IsNullOrWhiteSpace(x.Name) && x.Name.Length <= 128 &&
            x.KeySha256.Length == 64 && x.KeySha256.All(Uri.IsHexDigit) &&
            (x.CanConfigureRecording || x.MachineIds.Length > 0) && x.MachineIds.All(m => !string.IsNullOrWhiteSpace(m) && m.Length <= 128) &&
            x.QualitySources.All(s => Enum.IsDefined(s) && s != Contracts.QualityAssessmentSource.Unknown)) &&
        options.Clients.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() == options.Clients.Length &&
        options.Clients.Select(x => x.KeySha256.ToUpperInvariant()).Distinct().Count() == options.Clients.Length;

    /// <summary>Enforces HTTPS outside development, authenticates the API key, and attaches the matching client before continuing.</summary>
    public static async Task AuthenticateAsync(HttpContext context, RequestDelegate next, SecurityOptions options, bool development, WebAdministration? administration = null)
    {
        if (context.Request.Path == "/health/live" ||
            ((context.Request.IsHttps || development) && (context.Request.Path == "/recording" || context.Request.Path == "/api/recording/access/status" || context.Request.Path == "/api/recording/access/login")) ||
            (development && (context.Request.Path == "/docs" || context.Request.Path.StartsWithSegments("/openapi"))))
        { await next(context); return; }
        if (!context.Request.IsHttps && !development)
        {
            await Results.Problem(statusCode: 400, title: "HTTPS is required.").ExecuteAsync(context);
            return;
        }
        var key = context.Request.Headers["X-Api-Key"];
        ApiClient? client = null;
        if (key.Count == 1 && key[0] is { Length: >= 32 and <= 1024 } supplied)
        {
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
            foreach (var candidate in administration?.Clients() ?? options.Clients)
                if (CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(candidate.KeySha256))) client = candidate;
        }
        if (client is null && key.Count == 0 && context.Request.Path.StartsWithSegments("/api/recording"))
            client = administration?.SessionClient(context);
        if (client is null)
        {
            await Results.Problem(statusCode: 401, title: "A valid X-Api-Key is required.").ExecuteAsync(context);
            return;
        }
        context.Items[ClientItem] = client;
        await next(context);
    }

    /// <summary>Returns the client established by authentication middleware for the current request.</summary>
    public static ApiClient Client(HttpContext context) => (ApiClient)context.Items[ClientItem]!;

    /// <summary>Checks whether the client is authorized for the exact, case-sensitive machine identifier.</summary>
    public static bool CanAccess(ApiClient client, string machine) => client.MachineIds.Contains(machine, StringComparer.Ordinal);
}
