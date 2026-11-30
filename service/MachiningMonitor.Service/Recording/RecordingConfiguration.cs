using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace MachiningMonitor.Service.Recording;

/// <summary>
/// Configures service-wide recording tools, compatibility defaults and process startup/shutdown limits.
/// </summary>
public sealed class RecordingOptions
{

    /// <summary>Legacy audio buffer setting in milliseconds, retained for configuration compatibility; current capture uses RTSP rather than DirectShow.</summary>
    public int AudioBufferMilliseconds { get; set; } = 50;

    /// <summary>Uses the FFmpeg executables shipped in Tools/FFmpeg beside the application, independently of old paths.</summary>
    public bool UseBundledFFmpeg { get; set; } = true;

    /// <summary>Resolved capture executable; an external setting is honored only when UseBundledFFmpeg is false.</summary>
    public string FFmpegPath { get; set; } = "Tools/FFmpeg/ffmpeg.exe";

    /// <summary>Maximum time allowed for FFmpeg startup before the execution is reported as failed.</summary>
    public int StartupTimeoutSeconds { get; set; } = 30;

    /// <summary>Graceful FFmpeg shutdown budget before termination is required to finish the capture.</summary>
    public int StopTimeoutSeconds { get; set; } = 15;

    /// <summary>Oldest accepted program-start event; earlier media cannot be reconstructed after delayed delivery.</summary>
    public int MaximumStartAgeSeconds { get; set; } = 60;
}

// PascalCase fields deliberately match the complete MA configuration.

/// <summary>
/// Stores one machine capture, audio and Analyzer configuration together with its optimistic-concurrency
/// revision.
/// </summary>
public sealed class MachineRecordingConfiguration
{

    /// <summary>Readable machine name used for display and new recording folders; the permanent GUID remains the identity.</summary>
    public string MachineName { get; set; } = "";
    private bool legacyAnalyzerEnabled;
    private bool? realtimeEnabled;
    private bool? playbackEnabled;
    // Keep old configuration/import files readable. Explicit mode flags always
    // take precedence, independently of JSON property order.
    public bool AnalyzerEnabled { get => AnalyzerRealtimeEnabled || AnalyzerPlaybackEnabled; set => legacyAnalyzerEnabled = value; }
    public bool AnalyzerRealtimeEnabled { get => realtimeEnabled ?? legacyAnalyzerEnabled; set => realtimeEnabled = value; }
    public bool AnalyzerPlaybackEnabled { get => playbackEnabled ?? legacyAnalyzerEnabled; set => playbackEnabled = value; }

    /// <summary>Forwards live Driver events and current contexts to connected control devices; enabled for existing configurations.</summary>
    public bool ControlDeviceRealtimeEnabled { get; set; } = true;

    /// <summary>Forwards recording playback contexts to connected control devices independently of Analyzer enablement.</summary>
    public bool ControlDevicePlaybackEnabled { get; set; } = true;
    public string AnalyzerHost { get; set; } = "localhost";
    public int AnalyzerPort { get; set; } = 7444;
    public string AnalyzerCertificateSha256 { get; set; } = "";
    public string RecordedAudioProfile { get; set; } = "";

    /// <summary>Allows automatic recording for this machine; disabling it does not delete configuration or old recordings.</summary>
    public bool Enabled { get; set; }

    /// <summary>Optimistic-concurrency revision used to reject a save based on an outdated browser snapshot.</summary>
    public long Revision { get; set; }

    /// <summary>Base directory for new recording folders on the service computer; historical paths are retained separately.</summary>
    public string RecordingsDirectory { get; set; } = "recordings";

    /// <summary>Selected capture layout: AUDIO, VIDEO or VIDEO_AUDIO; source requirements follow this value.</summary>
    public string Mode { get; set; } = "VIDEO_AUDIO";

    /// <summary>Permits continuation with external audio after all selected cameras fail when combined capture is selected.</summary>
    public bool AllowAudioOnlyFallback { get; set; }

    /// <summary>Allows capture with any surviving selected source and takes precedence over the narrower audio-only fallback.</summary>
    public bool StopOnlyWhenAllDevicesUnavailable { get; set; } = true;

    /// <summary>Saved configuration-page language code, pt or en; it does not change protocol state values.</summary>
    public string Language { get; set; } = "pt";

    /// <summary>Selects an external RTSP audio source or a Windows local DirectShow input.</summary>
    public string AudioSourceType { get; set; } = "RTSP";

    /// <summary>DirectShow input identifier used by FFmpeg for local audio capture.</summary>
    public string AudioDevice { get; set; } = "";

    /// <summary>Readable local audio device label retained alongside the actual DirectShow input identifier.</summary>
    public string AudioDeviceName { get; set; } = "";

    /// <summary>RTSP audio endpoint stored separately from its username and protected password.</summary>
    public string AudioRtspUrl { get; set; } = "";

    /// <summary>Username applied to this RTSP audio endpoint when building the private capture URI.</summary>
    public string AudioRtspUsername { get; set; } = "";

    /// <summary>Audio source secret; encrypted on disk, decrypted only for internal capture and removed from public snapshots.</summary>
    public string? AudioRtspPassword { get; set; }

    /// <summary>Public indication that a source password is saved, without returning its plaintext to the browser.</summary>
    public bool HasAudioRtspPassword { get; set; }

    /// <summary>Additional gain applied to the selected RTSP audio source in decibels.</summary>
    public double AudioRtspGainDb { get; set; }

    /// <summary>Saved alternative RTSP audio endpoints; the selected endpoint supplies capture, not all profiles at once.</summary>
    public List<AudioProfile> AudioRtspProfiles { get; set; } = [];

    /// <summary>Additional gain applied to local DirectShow audio before writing the recording.</summary>
    public double LocalAudioGainDb { get; set; }

    /// <summary>Legacy volume retained only for compatibility; new configurations use the per-source RTSP gain.</summary>
    public double AudioVolumePercent { get; set; } = 100;

    /// <summary>DirectShow audio input buffer in milliseconds; larger values can tolerate scheduling jitter at the cost of latency.</summary>
    public int AudioBufferMilliseconds { get; set; } = 50;

    /// <summary>Target media segment length; segments belong to the same program execution and recording timeline.</summary>
    public double SegmentMinutes { get; set; } = 10;

    /// <summary>H.264 constant-rate-factor setting; a lower value generally increases visual quality and file size.</summary>
    public int VideoCrf { get; set; } = 18;

    /// <summary>FFmpeg H.264 encoding-speed preset used to balance CPU load against compression efficiency.</summary>
    public string VideoPreset { get; set; } = "ultrafast";

    /// <summary>Ordered camera configurations; selected cameras determine the initial primary video and surviving capture layout.</summary>
    public List<CameraConfiguration> Cameras { get; set; } = [];
    // All additional MA settings can be retained without silently dropping fields on import/export.
    // Desktop display/playback preferences do not start a desktop window in a Windows service.

    /// <summary>Additional preserved MA preferences; desktop playback settings do not open UI windows in a Windows service.</summary>
    public JsonObject Preferences { get; set; } = new();

    /// <summary>Checks source selection, output settings, finite numeric ranges and credentials before accepting a recording configuration.</summary>
    public void Validate()
    {
        if (AnalyzerPort is < 1 or > 65535 || string.IsNullOrWhiteSpace(AnalyzerHost) || AnalyzerHost.Any(char.IsControl) ||
            (AnalyzerCertificateSha256.Length > 0 && (AnalyzerCertificateSha256.Length != 64 || !AnalyzerCertificateSha256.All(Uri.IsHexDigit))))
            throw new ArgumentException("Destino do Analyzer inválido.");
        if (RecordedAudioProfile.Length > 0 && AudioRtspProfiles.Count(p => p.Name == RecordedAudioProfile) != 1)
            throw new ArgumentException("Selecione uma fonte única para o áudio externo gravado.");
        // Reject invalid combinations before saving or launching FFmpeg so a bad draft cannot replace the last usable configuration.
        if (MachineName is null || MachineName.Length > 128 || MachineName.Any(char.IsControl))
            throw new ArgumentException("Indique um nome de máquina válido.");
        if (Cameras is null || AudioRtspProfiles is null || Preferences is null)
            throw new ArgumentException("Configuração incompleta.");
        if (AudioDevice is null || AudioDeviceName is null || AudioRtspUrl is null || AudioRtspUsername is null)
            throw new ArgumentException("Campos de áudio inválidos.");
        if (Mode is not ("AUDIO" or "VIDEO" or "VIDEO_AUDIO"))
            throw new ArgumentException("Modo inválido.");
        if (Language is not ("pt" or "en"))
            throw new ArgumentException("Idioma inválido.");
        if (AudioSourceType != "RTSP")
            throw new ArgumentException("Apenas áudio por RTSP é suportado. Selecione uma fonte RTSP.");
        Number(SegmentMinutes, 0.000001, 1440, "Duração dos blocos");
        Number(AudioVolumePercent, 0, 1000, "Volume");
        Number(LocalAudioGainDb, -20, 40, "Ganho local");
        Number(AudioRtspGainDb, -20, 40, "Ganho RTSP");
        if (VideoCrf is < 0 or > 51 || VideoPreset is not ("ultrafast" or "superfast" or "veryfast" or "faster" or "fast" or "medium"))
            throw new ArgumentException("Codificação inválida.");
        if (AudioBufferMilliseconds is < 0 or > 2000)
            throw new ArgumentException("Buffer inválido.");
        if (string.IsNullOrWhiteSpace(RecordingsDirectory) || RecordingsDirectory.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ArgumentException("Pasta inválida.");
        if (Cameras.Count > 16 || AudioRtspProfiles.Count > 64)
            throw new ArgumentException("Demasiadas fontes.");
        foreach (var camera in Cameras)
        {
            if (camera is null)
                throw new ArgumentException("Câmara inválida.");
            if (camera.Name is null)
                throw new ArgumentException("Nome de câmara inválido.");
            Endpoint(camera.Url, camera.Username);
            if (camera.AudioSyncMs is < -5000 or > 5000)
                throw new ArgumentException("Desfasamento fora de -5000 a 5000 ms.");
        }

        foreach (var profile in AudioRtspProfiles)
        {
            if (profile is null)
                throw new ArgumentException("Perfil inválido.");
            if (profile.Name is null)
                throw new ArgumentException("Nome de fonte inválido.");
            Endpoint(profile.AudioRtspUrl, profile.AudioRtspUsername);
            Number(profile.GainDb, -20, 40, "Ganho do perfil");
        }

        if (Cameras.Select(x => (x.Url, x.Username)).Distinct().Count() != Cameras.Count)
            throw new ArgumentException("Câmara repetida.");
        if (!string.IsNullOrEmpty(AudioRtspUrl))
            Endpoint(AudioRtspUrl, AudioRtspUsername);
        if (AudioDevice.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ArgumentException("Dispositivo inválido.");
        // Imported DPAPI material belongs to the interactive Windows account, never to the service.
        if (ContainsCredentials(Preferences))
            throw new ArgumentException("Introduza as credenciais nos campos de palavra-passe; não nas preferências.");
    }

    /// <summary>Recursively rejects credential-like fields hidden inside additional imported configuration values.</summary>
    private static bool ContainsCredentials(JsonNode? node)
    {
        if (node is JsonObject properties)
        {
            foreach (var property in properties)
            {
                // MA stores this non-secret deletion policy alongside display preferences.
                var policy = property.Key.Equals("RequirePasswordForDeletion", StringComparison.OrdinalIgnoreCase) && property.Value is JsonValue value && value.TryGetValue<bool>(out _);
                if ((!policy && property.Key.Contains("Password", StringComparison.OrdinalIgnoreCase)) || ContainsCredentials(property.Value))
                    return true;
            }
        }
        else if (node is JsonArray array)
            return array.Any(ContainsCredentials);
        return false;
    }

    /// <summary>Rejects non-finite or out-of-range capture settings with a field-specific validation message.</summary>
    private static void Number(double value, double min, double max, string name)
    {
        if (!double.IsFinite(value) || value < min || value > max)
            throw new ArgumentException(name + ": valor inválido.");
    }

    /// <summary>Validates a source endpoint and username without allowing embedded URI credentials to bypass secret handling.</summary>
    public static void Endpoint(string url, string username)
    {
        if (string.IsNullOrWhiteSpace(url) || username is null || url.Any(char.IsWhiteSpace) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("rtsp" or "rtsps") || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) || username.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ArgumentException("URL RTSP inválido. Utilize os campos separados para as credenciais.");
    }
}

/// <summary>
/// Defines a camera source, access credentials, enablement and synchronization offset within a machine
/// recording.
/// </summary>
public sealed class CameraConfiguration
{

    /// <summary>Readable source label used in configuration and source-specific recording diagnostics.</summary>
    public string Name { get; set; } = "Câmara";

    /// <summary>Camera RTSP endpoint, with credentials kept in separate fields rather than embedded in this public value.</summary>
    public string Url { get; set; } = "";

    /// <summary>Selects this camera for capture without removing its saved endpoint or credentials.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Camera authentication username paired with the saved endpoint.</summary>
    public string Username { get; set; } = "";

    /// <summary>Camera secret, protected at rest and omitted from public configuration responses.</summary>
    public string? Password { get; set; }

    /// <summary>Indicates a saved camera password without disclosing its value.</summary>
    public bool HasPassword { get; set; }

    /// <summary>Camera alignment relative to external audio in milliseconds; positive values mean video arrives later.</summary>
    public int AudioSyncMs { get; set; }
}

/// <summary>
/// Describes a named RTSP audio source and its capture gain for recording or playback publication.
/// </summary>
public sealed class AudioProfile
{

    /// <summary>Readable source label used in configuration and source-specific recording diagnostics.</summary>
    public string Name { get; set; } = "Áudio";

    /// <summary>RTSP audio endpoint stored separately from its username and protected password.</summary>
    public string AudioRtspUrl { get; set; } = "";

    /// <summary>Username applied to this RTSP audio endpoint when building the private capture URI.</summary>
    public string AudioRtspUsername { get; set; } = "";

    /// <summary>Audio source secret; encrypted on disk, decrypted only for internal capture and removed from public snapshots.</summary>
    public string? AudioRtspPassword { get; set; }

    /// <summary>Indicates a saved profile password without disclosing its value.</summary>
    public bool HasPassword { get; set; }

    /// <summary>Additional gain applied when this saved RTSP audio profile is selected for capture.</summary>
    public double GainDb { get; set; }
}

/// <summary>
/// Persists revisioned machine settings and protects source credentials while separating public
/// snapshots from internal capture configuration.
/// </summary>
public sealed partial class RecordingConfigurationStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };
    private readonly string directory;
    private readonly IDataProtector protector;
    private readonly object gate = new();

    /// <summary>Locates the machine configuration store and creates the purpose-bound protector used for source passwords.</summary>
    public RecordingConfigurationStore(IOptions<IngestionOptions> options, IDataProtectionProvider protection)
    {
        directory = Path.Combine(Path.GetFullPath(options.Value.DataDirectory, AppContext.BaseDirectory), "recording-config");
        Directory.CreateDirectory(directory);
        protector = protection.CreateProtector("MachiningMonitor.Recording.v10");
    }

    /// <summary>Maps the canonical machine GUID to a fixed SHA-256 configuration filename, independently of the readable name.</summary>
    private string FileName(Guid machine) => Path.Combine(directory, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(machine.ToString("D")))) + ".json");

    /// <summary>Loads a machine configuration and either decrypts source passwords for internal capture or removes them for public use.</summary>
    public MachineRecordingConfiguration Read(Guid machine, bool reveal = false)
    {
        // The default path returns password-presence flags without plaintext; decryption failures must not silently erase saved secrets.
        lock (gate)
        {
            var path = FileName(machine);
            var config = File.Exists(path) ? JsonSerializer.Deserialize<MachineRecordingConfiguration>(File.ReadAllText(path), Json)! : new()
            {
                MachineName = machine.ToString("D")
            };
            if (config.AudioSourceType == "Local")
            {
                // Never silently replace a removed local input with a different saved RTSP source.
                config.Enabled = false;
                config.AudioSourceType = "RTSP";
                config.AudioRtspUrl = "";
                config.AudioRtspUsername = "";
                config.AudioRtspPassword = null;
                config.HasAudioRtspPassword = false;
            }
            Transform(config, value => reveal ? protector.Unprotect(value) : null);
            if (File.Exists(AnalyzerServicePath))
            {
                var global = ReadAnalyzerService();
                if (!global.RequiresSelection) ApplyAnalyzerDestination(config, global);
            }
            return config;
        }
    }

    /// <summary>Validates and atomically saves a configuration after revision checking and password preservation.</summary>
    public MachineRecordingConfiguration Save(Guid machine, MachineRecordingConfiguration config)
    {
        // A null password keeps the previous secret only for the same endpoint; an explicit empty value removes it.
        lock (gate)
        {
            if (machine == Guid.Empty || string.IsNullOrWhiteSpace(config.MachineName))
                throw new ArgumentException("Indique o GUID e o nome da máquina.");
            var old = Read(machine, true);
            config = JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(config, Json), Json)!;
            if (config.Revision != old.Revision)
                throw new ConfigurationConflictException();
            // Machine updates cannot change the service-wide destination.
            if (File.Exists(AnalyzerServicePath))
            {
                config.AnalyzerHost = old.AnalyzerHost; config.AnalyzerPort = old.AnalyzerPort;
                config.AnalyzerCertificateSha256 = old.AnalyzerCertificateSha256;
            }
            config.Validate();
            MergePasswords(config, old);
            config.Revision++;
            Transform(config, value => protector.Protect(value));
            AtomicFile.Write(FileName(machine), JsonSerializer.Serialize(config, Json));
            return Read(machine);
        }
    }

    /// <summary>Replaces portable settings without merging old secrets and restores the original file if grant persistence fails.</summary>
    public MachineRecordingConfiguration Import(Guid machine, MachineRecordingConfiguration config, long? expectedRevision, Action commitGrant)
    {
        lock (gate)
        {
            var path = FileName(machine);
            var original = File.Exists(path) ? File.ReadAllText(path) : null;
            var old = Read(machine);
            if (expectedRevision.HasValue && old.Revision != expectedRevision.Value)
                throw new ConfigurationConflictException();
            var imported = RecordingConfigurationTransfer.Prepare(RecordingConfigurationTransfer.Export(machine, config));
            imported.Revision = old.Revision + 1;
            AtomicFile.Write(path, JsonSerializer.Serialize(imported, Json));
            try
            {
                commitGrant();
            }
            catch
            {
                if (original is null)
                    File.Delete(path);
                else
                    AtomicFile.Write(path, original);
                throw;
            }

            return Read(machine);
        }
    }

    /// <summary>Copies protected source settings to a new identity, rolling back if administration persistence fails.</summary>
    public void ChangeIdentity(Guid source, Guid destination, Action commit, MachineRecordingConfiguration? draft = null)
    {
        lock (gate)
        {
            var target = FileName(destination);
            if (File.Exists(target)) throw new ArgumentException("Já existem dados de configuração para este MachineId.");
            var old = Read(source, true);
            var config = draft is null ? old : JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(draft, Json), Json)!;
            if (config.Revision != old.Revision) throw new ConfigurationConflictException();
            config.Validate();
            if (draft is not null) MergePasswords(config, old);
            config.Revision++;
            Transform(config, value => protector.Protect(value));
            AtomicFile.Write(target, JsonSerializer.Serialize(config, Json));
            var sourcePath = FileName(source);
            var original = File.Exists(sourcePath) ? File.ReadAllText(sourcePath) : null;
            try
            {
                // Release the former ID only after its settings and history have moved.
                if (original is not null) File.Delete(sourcePath);
                commit();
            }
            catch
            {
                if (original is not null) AtomicFile.Write(sourcePath, original);
                File.Delete(target);
                throw;
            }
        }
    }

    /// <summary>Combines a validated unsaved draft with retained endpoint passwords for a temporary availability check.</summary>
    public MachineRecordingConfiguration ForSourceCheck(Guid machine, MachineRecordingConfiguration draft, string? source = null)
    {
        var config = JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(draft, Json), Json)!;
        config.Validate();
        MergePasswords(config, Read(machine, true));
        // Only this detached snapshot is changed; the draft and saved settings remain intact.
        if (source is not (null or "live-audio" or "recorded-audio" or "cameras"))
            throw new ArgumentException("Tipo de fonte inválido.");
        if (source == "cameras") config.Mode = "VIDEO";
        if (source is "live-audio" or "recorded-audio") config.Mode = "AUDIO";
        if (source == "recorded-audio")
        {
            var profile = config.AudioRtspProfiles.FirstOrDefault(p => p.Name == config.RecordedAudioProfile);
            config.AudioRtspUrl = profile?.AudioRtspUrl ?? "";
            config.AudioRtspUsername = profile?.AudioRtspUsername ?? "";
            config.AudioRtspPassword = profile?.AudioRtspPassword;
        }
        return config;
    }

    /// <summary>Retains omitted secrets only when the source endpoint and username still match the previous configuration.</summary>
    private static void MergePasswords(MachineRecordingConfiguration config, MachineRecordingConfiguration old)
    {
        // null preserves an existing secret only for the same endpoint; empty explicitly removes it.
        config.AudioRtspPassword ??= config.AudioRtspUrl == old.AudioRtspUrl && config.AudioRtspUsername == old.AudioRtspUsername ? old.AudioRtspPassword : old.AudioRtspProfiles.FirstOrDefault(x => x.AudioRtspUrl == config.AudioRtspUrl && x.AudioRtspUsername == config.AudioRtspUsername)?.AudioRtspPassword;
        foreach (var camera in config.Cameras)
            camera.Password ??= old.Cameras.FirstOrDefault(x => x.Url == camera.Url && x.Username == camera.Username)?.Password;
        foreach (var profile in config.AudioRtspProfiles)
            profile.AudioRtspPassword ??= old.AudioRtspProfiles.FirstOrDefault(x => x.AudioRtspUrl == profile.AudioRtspUrl && x.AudioRtspUsername == profile.AudioRtspUsername)?.AudioRtspPassword ?? (profile.AudioRtspUrl == old.AudioRtspUrl && profile.AudioRtspUsername == old.AudioRtspUsername ? old.AudioRtspPassword : null);
    }

    /// <summary>Applies a password transformation to the main audio source, every camera and all saved audio profiles.</summary>
    private static void Transform(MachineRecordingConfiguration config, Func<string, string?> transform)
    {
        // Set presence flags before redacting values so the browser can show that a password is saved without receiving it.
        config.HasAudioRtspPassword = !string.IsNullOrEmpty(config.AudioRtspPassword);
        if (config.HasAudioRtspPassword)
            config.AudioRtspPassword = transform(config.AudioRtspPassword!);
        foreach (var camera in config.Cameras)
        {
            camera.HasPassword = !string.IsNullOrEmpty(camera.Password);
            if (camera.HasPassword)
                camera.Password = transform(camera.Password!);
        }

        foreach (var profile in config.AudioRtspProfiles)
        {
            profile.HasPassword = !string.IsNullOrEmpty(profile.AudioRtspPassword);
            if (profile.HasPassword)
                profile.AudioRtspPassword = transform(profile.AudioRtspPassword!);
        }
    }

    /// <summary>Creates an independent public configuration snapshot with all source passwords removed.</summary>
    public static MachineRecordingConfiguration Redacted(MachineRecordingConfiguration config)
    {
        var clone = JsonSerializer.Deserialize<MachineRecordingConfiguration>(JsonSerializer.Serialize(config, Json), Json)!;
        Transform(clone, _ => null);
        return clone;
    }
}

/// <summary>
/// Rejects a configuration write based on an obsolete revision instead of silently overwriting newer
/// settings.
/// </summary>
public sealed class ConfigurationConflictException : Exception;

/// <summary>
/// Publishes a complete file through temporary-file replacement so readers do not observe a partially
/// written configuration or artifact.
/// </summary>
internal static class AtomicFile
{

    /// <summary>Flushes new content to a unique temporary file before replacing the destination and cleaning up the staging file.</summary>
    public static void Write(string path, string content)
    {
        // A failed write must leave the previous metadata file readable; do not expose a partially written JSON document.
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(true);
            }

            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
