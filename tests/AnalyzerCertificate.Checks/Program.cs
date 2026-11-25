using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AnalyzerSimulator;

int assertions=0;
void Check(bool value,string label){if(!value)throw new Exception(label);assertions++;Console.WriteLine("PASS "+label);}
void Reject(Action action,string label){bool rejected=false;try{action();}catch(ArgumentException){rejected=true;}Check(rejected,label);}
Reject(()=>AnalyzerCertificate.Load("","invalid","CurrentUser",null),"invalid thumbprint");
Reject(()=>AnalyzerCertificate.Load("test.pfx",new string('A',40),"CurrentUser",null),"mutually exclusive certificate sources");
Reject(()=>AnalyzerCertificate.Load("",new string('0',40),"Other",null),"invalid store");
Reject(()=>AnalyzerCertificate.Load("",new string('0',40),"CurrentUser",null),"missing certificate");
Reject(()=>AnalyzerCertificate.Load("","","LocalMachine",null),"missing selection");
if(args.Length==0)throw new ArgumentException("Pass the thumbprint of an isolated non-exportable CurrentUser test certificate.");
using var loaded=AnalyzerCertificate.Load("",args[0].ToLowerInvariant().Insert(10," "),"CurrentUser",null);
Check(loaded.HasPrivateKey,"non-exportable Windows private key available without PFX");
using(var key=loaded.GetRSAPrivateKey())Check(key!.SignData([1,2,3],HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1).Length>0,"private key can sign");
var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
var server=Task.Run(async()=>{using var socket=await listener.AcceptTcpClientAsync(timeout.Token);using var tls=new SslStream(socket.GetStream());await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=loaded},timeout.Token);await tls.WriteAsync(new byte[]{95},timeout.Token);});
try{
 using var client=new TcpClient();await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,timeout.Token);
 using var tls=new SslStream(client.GetStream(),false,(_,cert,_,errors)=>cert is not null && cert.GetCertHashString()==loaded.Thumbprint && (errors&SslPolicyErrors.RemoteCertificateNameMismatch)==0);
 await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="localhost"},timeout.Token);
 var bytes=new byte[1];await tls.ReadExactlyAsync(bytes,timeout.Token);Check(bytes[0]==95,"real TLS handshake using Windows store certificate");await server;
}finally{listener.Stop();}
// Retain the PFX route and reject expired or public-only material.
using var rsa=RSA.Create(2048);
var request=new CertificateRequest("CN=localhost",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
var folder=Path.Combine(Path.GetTempPath(),"analyzer95-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
try{
 var pfx=Path.Combine(folder,"test.pfx");File.WriteAllBytes(pfx,certificate.Export(X509ContentType.Pfx,"test"));
 using var fromFile=AnalyzerCertificate.Load(pfx,"","LocalMachine","test");Check(fromFile.HasPrivateKey,"PFX compatibility");
 using var expired=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2),DateTimeOffset.UtcNow.AddDays(-1));
 File.WriteAllBytes(pfx,expired.Export(X509ContentType.Pfx,"test"));Reject(()=>AnalyzerCertificate.Load(pfx,"","LocalMachine","test"),"expired certificate");
}finally{Directory.Delete(folder,true);}
Console.WriteLine($"PASS: {assertions} certificate checks.");
await SettingsChecks.Run(loaded);
