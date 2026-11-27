using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Security.AccessControl;

namespace ControlDeviceSimulator;
// Per-user Windows preferences in ProgramData; DPAPI CurrentUser protects the key, which cannot be transferred to another account.

/// <summary>
/// Persists per-user control-device connection fields and protects the saved device key with the
/// Windows user identity.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class ControlDeviceSettings
{
    public string ServiceUrl { get; set; } = "tls://localhost:7443";
    public string Machine { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string Program { get; set; } = "SIMULATION.NC";
    public string ProtectedKey { get; set; } = "";

    // Keep the original storage location and DPAPI entropy so a project rename does not lose saved connection data.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MachiningMonitor.QualityDeviceSimulator.v1");
    public static string SettingsPath => Path.Combine(Environment.GetEnvironmentVariable("CONTROLDEVICESIMULATOR_HOME") ?? Environment.GetEnvironmentVariable("QUALITYDEVICESIMULATOR_HOME") ?? AppContext.GetData("ControlDeviceSimulator.SettingsDirectory") as string ?? AppContext.GetData("QualityDeviceSimulator.SettingsDirectory") as string ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MachiningMonitor", "QualityDeviceSimulator", WindowsIdentity.GetCurrent().User!.Value), "settings.json");

    // Restore preferences; the UI handles read errors and asks for the key again when necessary.

    /// <summary>Restores saved simulator preferences or supplies defaults when no preferences have been saved.</summary>
    public static ControlDeviceSettings Load() => File.Exists(SettingsPath) ? JsonSerializer.Deserialize<ControlDeviceSettings>(File.ReadAllText(SettingsPath)) ?? new() : new();
    // Unprotect under the account that saved the key. Preferences are separate from durable pending-message storage.

    /// <summary>Decrypts the saved device key using the current Windows user&apos;s DPAPI identity.</summary>
    public string ReadKey() => ProtectedKey.Length == 0 ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey), Entropy, DataProtectionScope.CurrentUser));
    // Create a restricted ACL and replace JSON through a temporary file to avoid partially written settings.

    /// <summary>Protects the device key and writes simulator connection preferences outside the executable folder.</summary>
    public void Save(string key)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(SettingsPath)!);
        if (!directory.Exists)
        {
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            foreach (var sid in new[]
            {
                WindowsIdentity.GetCurrent().User!,
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
            }

            )
                acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            FileSystemAclExtensions.Create(directory, acl);
        }

        ProtectedKey = key.Length == 0 ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));
        var temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, SettingsPath, true);
    }
}
