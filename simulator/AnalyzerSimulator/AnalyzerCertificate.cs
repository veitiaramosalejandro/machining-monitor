using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AnalyzerSimulator;

/// <summary>
/// Resolves and validates the TLS server certificate used by the Analyzer listener.
/// </summary>
public static class AnalyzerCertificate
{

    /// <summary>
    /// Loads the configured certificate file or Windows-store selection and validates that it can serve
    /// TLS.
    /// </summary>
    public static X509Certificate2 Load(string path, string thumbprint, string location, string? password)
    {
        if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(thumbprint))
            throw new ArgumentException("Escolha --certificate ou --certificate-thumbprint, não ambos.");
        if (string.IsNullOrEmpty(thumbprint))
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("Indique --certificate ou --certificate-thumbprint.");
            var file = X509CertificateLoader.LoadPkcs12FromFile(path, password);
            try { Validate(file); return file; } catch { file.Dispose(); throw; }
        }
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("O repositório de certificados requer Windows.");
        var normalized = new string(thumbprint.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (normalized.Length != 40 || !normalized.All(Uri.IsHexDigit)) throw new ArgumentException("A impressão digital deve conter 40 caracteres hexadecimais (Thumbprint do Windows).");
        var storeLocation = location switch
        {
            "LocalMachine" => StoreLocation.LocalMachine,
            "CurrentUser" => StoreLocation.CurrentUser,
            _ => throw new ArgumentException("Use --certificate-store LocalMachine ou CurrentUser.")
        };
        using var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var matches = store.Certificates.Find(X509FindType.FindByThumbprint, normalized, validOnly: false);
        try
        {
            if (matches.Count != 1) throw new ArgumentException("Certificado não encontrado de forma única em " + location + "\\My. Confirme a impressão digital e a conta Windows.");
            Validate(matches[0]);
            return new X509Certificate2(matches[0]);
        }
        finally { foreach (var certificate in matches) certificate.Dispose(); }
    }

    /// <summary>
    /// Requires a currently valid server certificate with an accessible private key before accepting
    /// Analyzer connections.
    /// </summary>
    private static void Validate(X509Certificate2 certificate)
    {
        if (certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow || certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
            throw new ArgumentException("O certificado está expirado ou ainda não é válido.");
        if (!certificate.HasPrivateKey) throw new ArgumentException("O certificado não tem chave privada.");
        var usage = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        if (usage is not null && !usage.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value is "1.3.6.1.5.5.7.3.1" or "2.5.29.37.0"))
            throw new ArgumentException("O certificado não permite autenticação de servidor TLS.");
        try
        {
            var probe = RandomNumberGenerator.GetBytes(32);
            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa is not null) { rsa.SignData(probe, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1); return; }
            using var ecdsa = certificate.GetECDsaPrivateKey();
            if (ecdsa is not null) { ecdsa.SignData(probe, HashAlgorithmName.SHA256); return; }
            throw new ArgumentException("Use um certificado TLS RSA ou ECDSA.");
        }
        catch (Exception error) when (error is CryptographicException or UnauthorizedAccessException)
        { throw new ArgumentException("Sem acesso à chave privada. Autorize a conta Windows do Analyzer em Gerir Chaves Privadas no certificado.", error); }
    }
}
