using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MachiningMonitor.Service.Recording;

/// <summary>Portable machine-scoped recording settings, excluding host credentials and historical recordings.</summary>
public sealed record RecordingConfigurationFile(string Format, int FormatVersion, Guid MachineId, DateTimeOffset ExportedAtUtc, JsonObject Configuration);

/// <summary>Confirms replacement and supplies the destination revision when importing an existing machine.</summary>
public sealed record RecordingConfigurationImport(RecordingConfigurationFile File, bool ConfirmReplace, long? ExpectedRevision);

/// <summary>Validates portable recording files and removes secrets before export or import.</summary>
public static class RecordingConfigurationTransfer
{
    public const string Format = "MachiningMonitor.RecordingConfiguration";
    private static readonly JsonSerializerOptions Json = new(RecordingConfigurationStore.Json)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>Creates an independent saved-settings snapshot without passwords, key material or a source revision.</summary>
    public static RecordingConfigurationFile Export(Guid machine, MachineRecordingConfiguration configuration)
    {
        var node = JsonSerializer.SerializeToNode(RecordingConfigurationStore.Redacted(configuration), Json)!.AsObject();
        Sanitize(node);
        node["revision"] = 0;
        return new(Format, 1, machine, DateTimeOffset.UtcNow, node);
    }

    /// <summary>Checks a portable file and returns destination settings with recording disabled and source secrets cleared.</summary>
    public static MachineRecordingConfiguration Prepare(RecordingConfigurationFile file)
    {
        if (file is null || file.Format != Format || file.FormatVersion != 1 || file.MachineId == Guid.Empty || file.Configuration is null)
            throw new ArgumentException("O ficheiro não é uma exportação de configuração compatível.");
        // Work on a copy; never retain ciphertext supplied by an edited import file.
        var node = file.Configuration.DeepClone().AsObject();
        Sanitize(node);
        var config = node.Deserialize<MachineRecordingConfiguration>(Json) ?? throw new ArgumentException("Configuração em falta.");
        config.MachineName = config.MachineName?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(config.MachineName))
            throw new ArgumentException("Indique o nome da máquina.");
        config.Enabled = false;
        config.Revision = 0;
        config.HasAudioRtspPassword = false;
        foreach (var camera in config.Cameras ?? [])
            if (camera is not null)
                camera.HasPassword = false;
        foreach (var profile in config.AudioRtspProfiles ?? [])
            if (profile is not null)
                profile.HasPassword = false;
        config.Validate();
        return config;
    }

    /// <summary>Recursively removes secret-bearing properties and embedded URI authentication while preserving ordinary preferences.</summary>
    private static void Sanitize(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var item in obj.ToArray())
            {
                var policy = item.Key.Equals("RequirePasswordForDeletion", StringComparison.OrdinalIgnoreCase) && item.Value is JsonValue flag && flag.TryGetValue<bool>(out _);
                if (!policy && Sensitive(item.Key))
                {
                    obj.Remove(item.Key);
                    continue;
                }

                if (item.Value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "rtsp" or "rtsps" or "http" or "https")
                {
                    var builder = new UriBuilder(uri)
                    {
                        UserName = "",
                        Password = ""
                    };
                    builder.Query = string.Join("&", uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Where(part => !Sensitive(Uri.UnescapeDataString(part.Split('=')[0]))));
                    obj[item.Key] = builder.Uri.AbsoluteUri;
                }
                else
                    Sanitize(item.Value);
            }
        }
        else if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                if (array[index] is JsonValue scalar && scalar.TryGetValue<string>(out var text))
                {
                    var wrapper = new JsonObject
                    {
                        ["value"] = text
                    };
                    Sanitize(wrapper);
                    array[index] = wrapper["value"]?.DeepClone();
                }
                else
                    Sanitize(array[index]);
            }
        }
    }

    /// <summary>Recognizes names that may contain credentials or encryption material.</summary>
    private static bool Sensitive(string name)
    {
        // Normalize separators too, so edited preferences cannot bypass redaction with api_key or driver-key.
        var compact = new string (name.Where(char.IsLetterOrDigit).ToArray());
        return compact.Equals("auth", StringComparison.OrdinalIgnoreCase) || compact.Equals("key", StringComparison.OrdinalIgnoreCase) || new[]
        {
            "password",
            "secret",
            "token",
            "credential",
            "apikey",
            "accesskey",
            "driverkey",
            "keysha",
            "keyhash",
            "privatekey",
            "protectedkey",
            "encryptionkey",
            "connectionstring",
            "authorization",
            "signature"
        }.Any(part => compact.Contains(part, StringComparison.OrdinalIgnoreCase));
    }
}
