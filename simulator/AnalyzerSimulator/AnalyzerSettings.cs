using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnalyzerSimulator;

/// <summary>
/// Resolves listener, FFmpeg and certificate settings from the Analyzer configuration file and
/// command-line overrides.
/// </summary>
public sealed class AnalyzerSettings
{
    public string ListenAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 7444;
    public string FFmpegPath { get; set; } = "";
    public string CertificatePath { get; set; } = "";
    public string CertificateThumbprint { get; set; } = "";
    public string CertificateStore { get; set; } = "LocalMachine";

    /// <summary>
    /// Deserializes the editable Analyzer configuration before defaults and path resolution are applied.
    /// </summary>
    private sealed class FileSettings { public AnalyzerSettings Analyzer { get; set; } = new(); }
    public static string SettingsPath => Path.Combine(Environment.GetEnvironmentVariable("ANALYZERSIMULATOR_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MachiningMonitor", "AnalyzerSimulator"), "settings.json");

    /// <summary>
    /// Loads the selected configuration, applies explicit options and resolves executable/certificate
    /// paths for the chosen deployment.
    /// </summary>
    public static AnalyzerSettings Load(string[] args, string baseDirectory)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new HashSet<string>(["--config", "--listen", "--port", "--ffmpeg", "--certificate", "--certificate-thumbprint", "--certificate-store"]);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--no-pause" or "--help") continue;
            var name = args[i];
            if (!names.Contains(name) || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Opção inválida ou sem valor: " + name);
            if (!options.TryAdd(name, args[++i])) throw new ArgumentException("Opção repetida: " + name);
        }
        var explicitFile = options.TryGetValue("--config", out var selected);
        var path = explicitFile ? Path.GetFullPath(selected!) : SettingsPath;
        if (explicitFile && !File.Exists(path)) throw new FileNotFoundException("Ficheiro de configuração não encontrado.", path);
        if (!explicitFile && !File.Exists(path))
        {
            // Migrate the previously installed configuration once. Subsequent
            // application updates cannot replace the machine-specific file.
            var legacy = Path.Combine(baseDirectory, "appsettings.json");
            if (File.Exists(legacy))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(legacy, path, overwrite: false);
            }
        }
        var settings = new AnalyzerSettings();
        if (File.Exists(path))
        {
            try
            {
                var file = JsonSerializer.Deserialize<FileSettings>(File.ReadAllText(path), new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
                });
                settings = file?.Analyzer ?? throw new ArgumentException("A configuração deve conter a secção Analyzer.");
            }
            catch (JsonException e) { throw new ArgumentException($"Configuração inválida em {path}. Verifique os nomes dos campos, os tipos e a sintaxe JSON.", e); }
        }
        if (options.TryGetValue("--listen", out var listen)) settings.ListenAddress = listen;
        if (options.TryGetValue("--port", out var port)) settings.Port = int.TryParse(port, out var number) ? number : throw new ArgumentException("Porta inválida.");
        if (options.TryGetValue("--ffmpeg", out var ffmpeg)) settings.FFmpegPath = ffmpeg;
        if (options.ContainsKey("--certificate") && options.ContainsKey("--certificate-thumbprint")) throw new ArgumentException("Escolha apenas uma origem do certificado.");
        if (options.TryGetValue("--certificate", out var certificate)) { settings.CertificatePath = certificate; settings.CertificateThumbprint = ""; }
        if (options.TryGetValue("--certificate-thumbprint", out var thumbprint)) { settings.CertificateThumbprint = thumbprint; settings.CertificatePath = ""; }
        if (options.TryGetValue("--certificate-store", out var store)) settings.CertificateStore = store;
        if (!IPAddress.TryParse(settings.ListenAddress, out _) || settings.Port is < 1 or > 65535) throw new ArgumentException("Configure um endereço IP de escuta e uma porta entre 1 e 65535.");
        if (settings.CertificatePath is null || settings.CertificateThumbprint is null || settings.FFmpegPath is null || settings.CertificateStore is not ("LocalMachine" or "CurrentUser")) throw new ArgumentException("Configuração do certificado ou do FFmpeg inválida.");
        if (string.IsNullOrWhiteSpace(settings.CertificatePath) == string.IsNullOrWhiteSpace(settings.CertificateThumbprint)) throw new ArgumentException($"Configure apenas Analyzer.CertificateThumbprint ou Analyzer.CertificatePath em {path}, ou indique a opção de arranque correspondente.");
        var directory = Path.GetDirectoryName(path)!;
        if (settings.CertificatePath.Length > 0) settings.CertificatePath = Path.GetFullPath(settings.CertificatePath, directory);
        if (settings.FFmpegPath.Length > 0) settings.FFmpegPath = Path.GetFullPath(settings.FFmpegPath, directory);
        return settings;
    }
}
