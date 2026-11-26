using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AnalyzerSimulator;
using MachiningMonitor.Contracts;

/// <summary>
/// Exercises Analyzer configuration defaults, explicit overrides and certificate selection using
/// isolated temporary files.
/// </summary>
internal static class SettingsChecks
{

    /// <summary>
    /// Checks Analyzer settings resolution and certificate configuration against the supplied test
    /// certificate without modifying user configuration.
    /// </summary>
    public static async Task Run(X509Certificate2 certificate)
    {
        var folder=Path.Combine(Path.GetTempPath(),"analyzer96-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var count=0;
        void Check(bool ok,string label){if(!ok)throw new Exception(label);count++;Console.WriteLine("PASS "+label);}
        void Reject(Action action,string label){bool rejected=false;try{action();}catch(ArgumentException){rejected=true;}Check(rejected,label);}
        void Save(object value)=>File.WriteAllText(Path.Combine(folder,"appsettings.json"),JsonSerializer.Serialize(new{Analyzer=value}));
        try
        {
            Save(new{CertificateThumbprint=certificate.Thumbprint,CertificateStore="CurrentUser",Port=17446});
            var settings=AnalyzerSettings.Load([],folder);
            Check(settings.Port==17446&&settings.CertificateThumbprint==certificate.Thumbprint,"no-argument settings load from executable directory");
            var changed=AnalyzerSettings.Load(["--port","17447","--certificate","override.pfx"],folder);
            Check(changed.Port==17447&&changed.CertificateThumbprint==""&&changed.CertificatePath==Path.Combine(folder,"override.pfx"),"CLI overrides values and switches certificate source");
            Check(AnalyzerSettings.Load(["--config",Path.Combine(folder,"appsettings.json")],"unrelated").Port==17446,"explicit configuration file");
            Reject(()=>AnalyzerSettings.Load(["--port"],folder),"missing CLI value");
            Reject(()=>AnalyzerSettings.Load(["--unknown","x"],folder),"unknown CLI option");
            Reject(()=>AnalyzerSettings.Load(["--port","5","--port","6"],folder),"duplicate CLI option");
            Save(new{CertificateThumbprint=certificate.Thumbprint,Port=0});Reject(()=>AnalyzerSettings.Load([],folder),"invalid configured port");
            Save(new{CertificateThumbprint=certificate.Thumbprint,CertificatePath="test.pfx"});Reject(()=>AnalyzerSettings.Load([],folder),"ambiguous configured certificate");
            Save(new{CertificateThumbprint=certificate.Thumbprint,Password="must-not-be-saved"});Reject(()=>AnalyzerSettings.Load([],folder),"plaintext password field rejected");
            File.WriteAllText(Path.Combine(folder,"appsettings.json"),"{");Reject(()=>AnalyzerSettings.Load([],folder),"invalid JSON");
            Save(new{CertificateThumbprint=""});Reject(()=>AnalyzerSettings.Load([],folder),"unconfigured certificate gives actionable failure");
            var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
            File.WriteAllText(Path.Combine(folder,"ffmpeg-fixture.exe"),"unused; stop-only protocol test");
            Save(new{CertificateThumbprint=certificate.Thumbprint,CertificateStore="CurrentUser",ListenAddress="127.0.0.1",Port=port,FFmpegPath="ffmpeg-fixture.exe"});
            var bin=Path.GetDirectoryName(typeof(AnalyzerSettings).Assembly.Location)!;
            foreach(var file in new[]{"AnalyzerSimulator.dll","AnalyzerSimulator.deps.json","AnalyzerSimulator.runtimeconfig.json","MachiningMonitor.Contracts.dll"})File.Copy(Path.Combine(bin,file),Path.Combine(folder,file));
            using var process=new Process{StartInfo=new("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetTempPath()}};
            process.StartInfo.ArgumentList.Add(Path.Combine(folder,"AnalyzerSimulator.dll")); // No application parameters.
            process.Start();var errors=process.StandardError.ReadToEndAsync();var output=process.StandardOutput.ReadToEndAsync();
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var client=new TcpClient();
                while(true){try{await client.ConnectAsync(IPAddress.Loopback,port,timeout.Token);break;}catch(SocketException){if(process.HasExited)throw new Exception("Analyzer failed: "+await errors);await Task.Delay(100,timeout.Token);}}
                using var tls=new SslStream(client.GetStream(),false,(_,cert,_,policy)=>cert?.GetCertHashString()==certificate.Thumbprint&&(policy&SslPolicyErrors.RemoteCertificateNameMismatch)==0);
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="localhost"},timeout.Token);
                var id=Guid.NewGuid();await SocketProtocol.WriteAsync(tls,SocketMessage.Create(AnalysisProtocol.Stop,id,new AnalysisStop(Guid.NewGuid())),timeout.Token);
                var reply=await SocketProtocol.ReadAsync(tls,timeout.Token);
                Check(reply.Type==AnalysisProtocol.Accepted&&reply.RequestId==id,"real Analyzer starts with no parameters from another working directory and serves TLS command");
            }
            finally{if(!process.HasExited){process.Kill(true);await process.WaitForExitAsync();}await errors;await output;}
            Console.WriteLine($"PASS: {count} settings checks.");
        }
        finally{Directory.Delete(folder,true);}
    }
}
