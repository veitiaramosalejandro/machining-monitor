using System.Text.Json;

namespace MachiningMonitor.Service.Recording;

/// <summary>Identifies one TLS analysis destination, independent of machine delivery switches.</summary>
public sealed record AnalyzerDestination(string Host, int Port, string CertificateSha256);

/// <summary>Stores the revisioned global Analyzer destination and any unresolved legacy migration choices.</summary>
public sealed class AnalyzerServiceConfiguration
{
    /// <summary>Shared analysis server hostname or IP address.</summary>
    public string Host { get; set; } = "localhost";
    /// <summary>Shared TLS port.</summary>
    public int Port { get; set; } = 7444;
    /// <summary>Optional pinned certificate digest.</summary>
    public string CertificateSha256 { get; set; } = "";
    /// <summary>Optimistic-concurrency version.</summary>
    public long Revision { get; set; }
    /// <summary>Requires an explicit choice when legacy destinations disagree.</summary>
    public bool RequiresSelection { get; set; }
    /// <summary>Distinct legacy destinations for migration.</summary>
    public AnalyzerDestination[] MigrationCandidates { get; set; } = [];

    /// <summary>Validates only destination fields; machine delivery modes remain separate.</summary>
    public void Validate()
    {
        Host = (Host??"").Trim(); CertificateSha256 = (CertificateSha256??"").Trim();
        if (string.IsNullOrWhiteSpace(Host) || Host.Length > 253 || Host.Any(char.IsWhiteSpace) || Host.Any(char.IsControl) || Host.Contains('/') || Host.Contains((char)92) || Port is < 1 or > 65535 ||
            (CertificateSha256.Length != 0 && (CertificateSha256.Length != 64 || !CertificateSha256.All(Uri.IsHexDigit))))
            throw new ArgumentException("Indique um dispositivo, uma porta TLS e um SHA-256 válidos para o módulo de análise.");
    }
}

/// <summary>Persists global Analyzer settings beside the machine store without rewriting legacy source files.</summary>
public sealed partial class RecordingConfigurationStore
{
    private string AnalyzerServicePath => Path.Combine(directory, "analyzer-service.json");

    /// <summary>Migrates one common legacy destination, or asks for an explicit choice when machines disagree.</summary>
    public AnalyzerServiceConfiguration ReadAnalyzerService()
    {
        lock (gate)
        {
            if (File.Exists(AnalyzerServicePath)) return JsonSerializer.Deserialize<AnalyzerServiceConfiguration>(File.ReadAllText(AnalyzerServicePath), Json)!;
            var candidates = Directory.GetFiles(directory, "*.json")
                .Where(path => Path.GetFileNameWithoutExtension(path) is { Length: 64 } hash && hash.All(Uri.IsHexDigit))
                .Select(path => JsonSerializer.Deserialize<MachineRecordingConfiguration>(File.ReadAllText(path), Json)!)
                .Where(c => c.AnalyzerRealtimeEnabled || c.AnalyzerPlaybackEnabled || c.AnalyzerHost != "localhost" || c.AnalyzerPort != 7444 || c.AnalyzerCertificateSha256.Length > 0)
                .Select(c => new AnalyzerDestination(c.AnalyzerHost.Trim().ToLowerInvariant(), c.AnalyzerPort, c.AnalyzerCertificateSha256.Trim().ToUpperInvariant()))
                .Distinct().OrderBy(c => c.Host).ThenBy(c => c.Port).ToArray();
            var settings = new AnalyzerServiceConfiguration();
            if (candidates.Length == 1) { settings.Host = candidates[0].Host; settings.Port = candidates[0].Port; settings.CertificateSha256 = candidates[0].CertificateSha256; }
            if (candidates.Length > 1) { settings.RequiresSelection = true; settings.MigrationCandidates = candidates; }
            AtomicFile.Write(AnalyzerServicePath, JsonSerializer.Serialize(settings, Json));
            return settings;
        }
    }

    /// <summary>Requires resolution of conflicting destinations before starting any new analysis session.</summary>
    public MachineRecordingConfiguration ApplyAnalyzerService(MachineRecordingConfiguration configuration)
    {
        var global = ReadAnalyzerService();
        if (global.RequiresSelection) throw new InvalidOperationException("Escolha o destino global do módulo de análise na aba Serviço: as configurações anteriores das máquinas são diferentes.");
        ApplyAnalyzerDestination(configuration, global);
        return configuration;
    }

    /// <summary>Copies global destination fields into a detached machine snapshot for legacy consumers.</summary>
    private static void ApplyAnalyzerDestination(MachineRecordingConfiguration configuration, AnalyzerServiceConfiguration global)
    {
        configuration.AnalyzerHost = global.Host; configuration.AnalyzerPort = global.Port;
        configuration.AnalyzerCertificateSha256 = global.CertificateSha256;
    }

    /// <summary>Atomically updates the common destination without changing machine modes or source credentials.</summary>
    public AnalyzerServiceConfiguration SaveAnalyzerService(AnalyzerServiceConfiguration settings)
    {
        lock (gate)
        {
            var old = ReadAnalyzerService();
            if (settings.Revision != old.Revision) throw new ConfigurationConflictException();
            settings = JsonSerializer.Deserialize<AnalyzerServiceConfiguration>(JsonSerializer.Serialize(settings, Json), Json)!;
            settings.Validate(); settings.RequiresSelection = false; settings.MigrationCandidates = []; settings.Revision++;
            AtomicFile.Write(AnalyzerServicePath, JsonSerializer.Serialize(settings, Json));
            return settings;
        }
    }
}
