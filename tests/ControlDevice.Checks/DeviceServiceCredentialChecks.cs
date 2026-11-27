using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MachiningMonitor.Service;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

/// <summary>Checks migration, persistence and revocation of the global service credential.</summary>
internal static class DeviceServiceCredentialChecks
{

    /// <summary>Upgrades two legacy machine keys and verifies protected persistence and global revocation.</summary>
    public static void Run(string root)
    {
        var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "key-ring")));
        var first = Guid.NewGuid();var second = Guid.NewGuid();
        var firstKey = new string('A',64);var secondKey = new string('B',64);
        string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        string Protect(Guid machine,string key) => protection.CreateProtector("MachiningMonitor.QualityKeys.v1",machine.ToString("D")).Protect(key);
        var machines = new[]{new WebAdministration.Machine(first,"owner","first-driver",Hash(new string('C',64)),null,Hash(firstKey),Protect(first,firstKey)),new WebAdministration.Machine(second,"owner","second-driver",Hash(new string('D',64)),null,Hash(secondKey),Protect(second,secondKey))};
        var file = Path.Combine(root,"web-administration.json");
        File.WriteAllText(file,JsonSerializer.Serialize(new{Machines=machines}));
        var options=Options.Create(new SecurityOptions());
        var administration=new WebAdministration(options,protection);
        var grant=administration.Clients().Single(c=>c.DeviceRole=="Quality");
        if(grant.KeySha256!=Hash(firstKey)||!grant.MachineIds.Order().SequenceEqual(new[]{first,second}.Order()))throw new Exception("Legacy migration lost the shared key or machine scopes.");
        if(File.ReadAllText(file).Contains(firstKey,StringComparison.Ordinal))throw new Exception("Global key was persisted in plaintext.");
        var restarted=new WebAdministration(options,protection);
        if(restarted.Clients().Single(c=>c.DeviceRole=="Quality").KeySha256!=grant.KeySha256)throw new Exception("Restart changed the global key.");
        var http=new DefaultHttpContext();http.Items[ApiSecurity.ClientItem]=new ApiClient{Name="owner",CanConfigureRecording=true,MachineIds=[first,second]};
        restarted.ReplaceDeviceServiceKey(http,new WebAdministration.RotateKey(true));
        var rotated=restarted.Clients();
        if(rotated.Any(c=>c.KeySha256==Hash(firstKey)||c.KeySha256==Hash(secondKey))||rotated.Count(c=>c.DeviceRole=="Quality")!=1)throw new Exception("Rotation retained a legacy credential.");
        if(rotated.Count(c=>c.DeviceRole=="Driver")!=2)throw new Exception("Rotation modified Driver credentials.");
        Console.WriteLine("PASS: two legacy machine keys migrate to one protected global key; restart preserves it; rotation revokes legacy keys and preserves Drivers.");
    }
}
