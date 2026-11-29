using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Security.AccessControl;

namespace DriverSimulator;
// Per-user Windows preferences in ProgramData; DPAPI CurrentUser protects the key, which cannot be transferred to another account.

/// <summary>
/// Persists the Driver simulator connection/program fields for the current Windows user, protecting the
/// saved device key.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SimulatorSettings
{
    public string ServiceUrl { get; set; } = "tls://localhost:7443";
    public string Machine { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string Program { get; set; } = "SIMULATION.NC";

    /// <summary>
    /// Work order entered for the next execution, stored separately from the CNC program name.
    /// </summary>
    public string Work { get; set; } = "";
    public string ProtectedKey { get; set; } = "";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MachiningMonitor.DriverSimulator.v1");
    public static string SettingsPath => Path.Combine(Environment.GetEnvironmentVariable("DRIVERSIMULATOR_HOME") ?? AppContext.GetData("DriverSimulator.SettingsDirectory") as string ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MachiningMonitor", "DriverSimulator", WindowsIdentity.GetCurrent().User!.Value), "settings.json");

    // Restore preferences; the UI handles read errors and asks for the key again when necessary.

    /// <summary>Restores saved simulator preferences or supplies defaults when no preferences have been saved.</summary>
    public static SimulatorSettings Load() => File.Exists(SettingsPath) ? ReadSettings(SettingsPath) : new();

    /// <summary>Lists independent machine profiles and migrates the last legacy settings without exposing keys.</summary>
    public static SimulatorSettings[] LoadProfiles()
    {
        var legacy=Load();
        if(Guid.TryParse(legacy.Machine,out var id)&&id!=Guid.Empty)WriteProfile(legacy,false);
        var directory=Path.Combine(Path.GetDirectoryName(SettingsPath)!,"profiles");
        if(!Directory.Exists(directory))return [];
        return Directory.GetFiles(directory,"*.json").Select(file=>ReadSettings(file)).Where(p=>p is not null).OrderBy(p=>p.MachineName).ThenBy(p=>p.Machine).ToArray();
    }

    /// <summary>Reads an immutable settings snapshot while permitting atomic replacement by another window.</summary>
    private static SimulatorSettings ReadSettings(string file)
    {
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        return JsonSerializer.Deserialize<SimulatorSettings>(stream)??new();
    }

    /// <summary>Computes a stable profile identity from the endpoint and machine GUID.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ProfileId => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        (Uri.TryCreate(ServiceUrl,UriKind.Absolute,out var uri)?uri.Host.ToLowerInvariant()+":"+(uri.Port>0?uri.Port:7443):ServiceUrl.Trim().ToLowerInvariant())+"|"+(Guid.TryParse(Machine,out var id)?id.ToString("D"):Machine))));

    /// <summary>Displays the saved machine name without including its protected key.</summary>
    public override string ToString()=>string.IsNullOrWhiteSpace(MachineName)?Machine:MachineName;

    /// <summary>Atomically writes one machine profile so concurrent windows cannot overwrite other machines.</summary>
    private static void WriteProfile(SimulatorSettings profile,bool replace)
    {
        if(!Guid.TryParse(profile.Machine,out var id)||id==Guid.Empty)return;
        var directory=Path.Combine(Path.GetDirectoryName(SettingsPath)!,"profiles");Directory.CreateDirectory(directory);
        var file=Path.Combine(directory,profile.ProfileId+".json");
        if(!replace&&File.Exists(file))return;
        var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(temporary,JsonSerializer.Serialize(profile,new JsonSerializerOptions{WriteIndented=true}));
        try{File.Move(temporary,file,replace);}
        catch(IOException)when(!replace&&File.Exists(file)){File.Delete(temporary);}
    }

    // Unprotect under the account that saved the key. Preferences are separate from durable pending-message storage.

    /// <summary>Decrypts the saved Driver key using the current Windows user&apos;s DPAPI identity.</summary>
    public string ReadKey() => ProtectedKey.Length == 0 ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey), Entropy, DataProtectionScope.CurrentUser));
    // Create a restricted ACL and replace JSON through a temporary file to avoid partially written settings.

    /// <summary>Protects the Driver key and writes simulator connection preferences outside the executable folder.</summary>
    public void Save(string key)
    {
        // Coordinate only preferences writes across processes. Each machine profile
        // has its own file, while settings.json remains the legacy last-used pointer.
        // An abandoned mutex means a previous process stopped, so recovery may continue.
        using var mutex=new Mutex(false,"Local\\MachiningMonitor.DriverSimulator.Settings."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SettingsPath))));
        try{mutex.WaitOne();}catch(AbandonedMutexException){ }
        try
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

        if(File.Exists(SettingsPath))WriteProfile(Load(),false);
        ProtectedKey = key.Length == 0 ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));
        WriteProfile(this,true);
        var temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, SettingsPath, true);
        }
        finally{mutex.ReleaseMutex();}
    }
}
