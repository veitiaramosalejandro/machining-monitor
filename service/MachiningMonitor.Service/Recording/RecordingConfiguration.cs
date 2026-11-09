using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Service.Recording;

public sealed class RecordingOptions
{
    public int AudioBufferMilliseconds { get; set; } = 50;
    public string FFmpegPath { get; set; } = "ffmpeg";
    public int StartupTimeoutSeconds { get; set; } = 30;
    public int StopTimeoutSeconds { get; set; } = 15;
    public int MaximumStartAgeSeconds { get; set; } = 60;
}

// PascalCase fields deliberately match the complete MA configuration.
public sealed class MachineRecordingConfiguration
{
    public string MachineName { get; set; } = "";
    public bool Enabled { get; set; }
    public long Revision { get; set; }
    public string RecordingsDirectory { get; set; } = "recordings";
    public string Mode { get; set; } = "VIDEO_AUDIO";
    public bool AllowAudioOnlyFallback { get; set; }
    public bool StopOnlyWhenAllDevicesUnavailable { get; set; } = true;
    public string Language { get; set; } = "pt";
    public string AudioSourceType { get; set; } = "RTSP";
    public string AudioDevice { get; set; } = "";
    public string AudioDeviceName { get; set; } = "";
    public string AudioRtspUrl { get; set; } = "";
    public string AudioRtspUsername { get; set; } = "";
    public string? AudioRtspPassword { get; set; }
    public bool HasAudioRtspPassword { get; set; }
    public double AudioRtspGainDb { get; set; }
    public List<AudioProfile> AudioRtspProfiles { get; set; } = [];
    public double LocalAudioGainDb { get; set; }
    public double AudioVolumePercent { get; set; } = 100;
    public int AudioBufferMilliseconds { get; set; } = 50;
    public double SegmentMinutes { get; set; } = 10;
    public int VideoCrf { get; set; } = 18;
    public string VideoPreset { get; set; } = "ultrafast";
    public List<CameraConfiguration> Cameras { get; set; } = [];
    // All additional MA settings can be retained without silently dropping fields on import/export.
    // Desktop display/playback preferences do not start a desktop window in a Windows service.
    public JsonObject Preferences { get; set; } = new();

    public void Validate()
    {
        if (MachineName is null || MachineName.Length > 128 || MachineName.Any(char.IsControl)) throw new ArgumentException("Indique um nome de máquina válido.");
        if (Cameras is null || AudioRtspProfiles is null || Preferences is null) throw new ArgumentException("Configuração incompleta.");
        if (AudioDevice is null || AudioDeviceName is null || AudioRtspUrl is null || AudioRtspUsername is null) throw new ArgumentException("Campos de áudio inválidos.");
        if (Mode is not ("AUDIO" or "VIDEO" or "VIDEO_AUDIO")) throw new ArgumentException("Modo inválido.");
        if (Language is not ("pt" or "en")) throw new ArgumentException("Idioma inválido.");
        if (AudioSourceType is not ("Local" or "RTSP")) throw new ArgumentException("Origem de áudio inválida.");
        Number(SegmentMinutes, 0.000001, 1440, "Duração dos blocos");
        Number(AudioVolumePercent, 0, 1000, "Volume");
        Number(LocalAudioGainDb, -20, 40, "Ganho local");
        Number(AudioRtspGainDb, -20, 40, "Ganho RTSP");
        if (VideoCrf is < 0 or > 51 || VideoPreset is not ("ultrafast" or "superfast" or "veryfast" or "faster" or "fast" or "medium")) throw new ArgumentException("Codificação inválida.");
        if (AudioBufferMilliseconds is < 0 or > 2000) throw new ArgumentException("Buffer inválido.");
        if (string.IsNullOrWhiteSpace(RecordingsDirectory) || RecordingsDirectory.IndexOfAny(['\r', '\n', '\0']) >= 0) throw new ArgumentException("Pasta inválida.");
        if (Cameras.Count > 16 || AudioRtspProfiles.Count > 64) throw new ArgumentException("Demasiadas fontes.");
        foreach (var camera in Cameras)
        {
            if (camera is null) throw new ArgumentException("Câmara inválida.");
            if (camera.Name is null) throw new ArgumentException("Nome de câmara inválido.");
            Endpoint(camera.Url, camera.Username);
            if (camera.AudioSyncMs is < -5000 or > 5000) throw new ArgumentException("Desfasamento fora de -5000 a 5000 ms.");
        }
        foreach (var profile in AudioRtspProfiles)
        {
            if (profile is null) throw new ArgumentException("Perfil inválido.");
            if (profile.Name is null) throw new ArgumentException("Nome de fonte inválido.");
            Endpoint(profile.AudioRtspUrl, profile.AudioRtspUsername);
            Number(profile.GainDb, -20, 40, "Ganho do perfil");
        }
        if (Cameras.Select(x => (x.Url, x.Username)).Distinct().Count() != Cameras.Count) throw new ArgumentException("Câmara repetida.");
        if (!string.IsNullOrEmpty(AudioRtspUrl)) Endpoint(AudioRtspUrl, AudioRtspUsername);
        if (AudioDevice.IndexOfAny(['\r', '\n', '\0']) >= 0) throw new ArgumentException("Dispositivo inválido.");
        // Imported DPAPI material belongs to the interactive Windows account, never to the service.
        if (ContainsCredentials(Preferences)) throw new ArgumentException("Introduza as credenciais nos campos de palavra-passe; não nas preferências.");
    }

    private static bool ContainsCredentials(JsonNode? node)
    {
        if (node is JsonObject properties)
        {
            foreach (var property in properties)
            {
                // MA stores this non-secret deletion policy alongside display preferences.
                var policy = property.Key.Equals("RequirePasswordForDeletion", StringComparison.OrdinalIgnoreCase)
                    && property.Value is JsonValue value && value.TryGetValue<bool>(out _);
                if ((!policy && property.Key.Contains("Password", StringComparison.OrdinalIgnoreCase)) || ContainsCredentials(property.Value)) return true;
            }
        }
        else if (node is JsonArray array) return array.Any(ContainsCredentials);
        return false;
    }

    private static void Number(double value, double min, double max, string name)
    {
        if (!double.IsFinite(value) || value < min || value > max) throw new ArgumentException(name + ": valor inválido.");
    }

    public static void Endpoint(string url, string username)
    {
        if (string.IsNullOrWhiteSpace(url) || username is null || url.Any(char.IsWhiteSpace) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("rtsp" or "rtsps") || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) || username.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ArgumentException("URL RTSP inválido. Utilize os campos separados para as credenciais.");
    }
}

public sealed class CameraConfiguration
{
    public string Name { get; set; } = "Câmara";
    public string Url { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Username { get; set; } = "";
    public string? Password { get; set; }
    public bool HasPassword { get; set; }
    public int AudioSyncMs { get; set; }
}

public sealed class AudioProfile
{
    public string Name { get; set; } = "Áudio";
    public string AudioRtspUrl { get; set; } = "";
    public string AudioRtspUsername { get; set; } = "";
    public string? AudioRtspPassword { get; set; }
    public bool HasPassword { get; set; }
    public double GainDb { get; set; }
}

public sealed class RecordingConfigurationStore
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string directory;
    private readonly IDataProtector protector;
    private readonly object gate = new();

    public RecordingConfigurationStore(IOptions<IngestionOptions> options, IDataProtectionProvider protection)
    {
        directory = Path.Combine(Path.GetFullPath(options.Value.DataDirectory, AppContext.BaseDirectory), "recording-config");
        Directory.CreateDirectory(directory);
        protector = protection.CreateProtector("MachiningMonitor.Recording.v10");
    }

    private string FileName(Guid machine) => Path.Combine(directory, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(machine.ToString("D")))) + ".json");

    public MachineRecordingConfiguration Read(Guid machine, bool reveal = false)
    {
        lock (gate)
        {
            var path = FileName(machine);
            var config = File.Exists(path) ? JsonSerializer.Deserialize<MachineRecordingConfiguration>(File.ReadAllText(path), Json)! : new() { MachineName = machine.ToString("D") };
            Transform(config, value => reveal ? protector.Unprotect(value) : null);
            return config;
        }
    }

    public MachineRecordingConfiguration Save(Guid machine, MachineRecordingConfiguration config)
    {
        lock (gate)
        {
            if (machine == Guid.Empty || string.IsNullOrWhiteSpace(config.MachineName)) throw new ArgumentException("Indique o GUID e o nome da máquina.");
            var old = Read(machine, true);
            config = JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(config, Json), Json)!;
            if (config.Revision != old.Revision) throw new ConfigurationConflictException();
            config.Validate();
            MergePasswords(config, old);
            config.Revision++;
            Transform(config, value => protector.Protect(value));
            AtomicFile.Write(FileName(machine), JsonSerializer.Serialize(config, Json));
            return Read(machine);
        }
    }

    public MachineRecordingConfiguration ForSourceCheck(Guid machine, MachineRecordingConfiguration draft)
    {
        var config = JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(draft, Json), Json)!;
        config.Validate();
        MergePasswords(config, Read(machine, true));
        return config;
    }

    private static void MergePasswords(MachineRecordingConfiguration config, MachineRecordingConfiguration old)
    {
            // null preserves an existing secret only for the same endpoint; empty explicitly removes it.
            config.AudioRtspPassword ??= config.AudioRtspUrl == old.AudioRtspUrl && config.AudioRtspUsername == old.AudioRtspUsername ? old.AudioRtspPassword :
                old.AudioRtspProfiles.FirstOrDefault(x => x.AudioRtspUrl == config.AudioRtspUrl && x.AudioRtspUsername == config.AudioRtspUsername)?.AudioRtspPassword;
            foreach (var camera in config.Cameras)
                camera.Password ??= old.Cameras.FirstOrDefault(x => x.Url == camera.Url && x.Username == camera.Username)?.Password;
            foreach (var profile in config.AudioRtspProfiles)
                profile.AudioRtspPassword ??= old.AudioRtspProfiles.FirstOrDefault(x => x.AudioRtspUrl == profile.AudioRtspUrl && x.AudioRtspUsername == profile.AudioRtspUsername)?.AudioRtspPassword ??
                    (profile.AudioRtspUrl == old.AudioRtspUrl && profile.AudioRtspUsername == old.AudioRtspUsername ? old.AudioRtspPassword : null);
    }

    private static void Transform(MachineRecordingConfiguration config, Func<string, string?> transform)
    {
        config.HasAudioRtspPassword = !string.IsNullOrEmpty(config.AudioRtspPassword);
        if (config.HasAudioRtspPassword) config.AudioRtspPassword = transform(config.AudioRtspPassword!);
        foreach (var camera in config.Cameras)
        {
            camera.HasPassword = !string.IsNullOrEmpty(camera.Password);
            if (camera.HasPassword) camera.Password = transform(camera.Password!);
        }
        foreach (var profile in config.AudioRtspProfiles)
        {
            profile.HasPassword = !string.IsNullOrEmpty(profile.AudioRtspPassword);
            if (profile.HasPassword) profile.AudioRtspPassword = transform(profile.AudioRtspPassword!);
        }
    }

    public static MachineRecordingConfiguration Redacted(MachineRecordingConfiguration config)
    {
        var clone = JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(config, Json), Json)!;
        Transform(clone, _ => null);
        return clone;
    }
}

public sealed class ConfigurationConflictException : Exception;

internal static class AtomicFile
{
    public static void Write(string path, string content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream)) { writer.Write(content); writer.Flush(); stream.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
