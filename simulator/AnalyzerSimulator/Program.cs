using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace AnalyzerSimulator;

/// <summary>
/// Hosts the Analyzer TLS listener and dispatches control/context frames to independent analysis
/// sessions.
/// </summary>
internal static class Program
{

    /// <summary>
    /// Loads tools and TLS identity, starts the listener and coordinates cancellation and startup
    /// diagnostics.
    /// </summary>
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        if (args.Contains("--help")) { Console.WriteLine("AnalyzerSimulator [--config settings.json] [--listen 0.0.0.0] [--port 7444] [--ffmpeg path-to-ffmpeg.exe] [--certificate analyzer.pfx | --certificate-thumbprint THUMBPRINT] [--certificate-store LocalMachine|CurrentUser]"); Console.WriteLine("Configuração padrão: " + AnalyzerSettings.SettingsPath); return 0; }
        try
        {
            var settings = AnalyzerSettings.Load(args, AppContext.BaseDirectory);
            var address = IPAddress.Parse(settings.ListenAddress);
            var port = settings.Port;
            var ffmpeg = AnalyzerTools.FindFFmpeg(settings.FFmpegPath, AppContext.BaseDirectory, Environment.CurrentDirectory, Environment.GetEnvironmentVariable("PATH"));
            using var certificate = AnalyzerCertificate.Load(settings.CertificatePath, settings.CertificateThumbprint,
                settings.CertificateStore, Environment.GetEnvironmentVariable("ANALYZER_CERTIFICATE_PASSWORD"));
            using var lifetime = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; lifetime.Cancel(); };
            var configIndex=Array.IndexOf(args,"--config");
            var cacheDirectory=Path.GetDirectoryName(configIndex>=0?Path.GetFullPath(args[configIndex+1]):AnalyzerSettings.SettingsPath)!;
            var display=new AnalyzerDisplay(Path.Combine(cacheDirectory,"machines-"+port+".json"));
            display.DirectoryChanged+=display.ShowMenu;display.ShowMenu();
            await using var engine = new AnalysisEngine(ffmpeg, text => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}"),display);
            var listener = new TcpListener(address, port);
            var clients = new List<Task>();
            listener.Start(); Console.WriteLine($"À escuta em {address}:{port}. Ctrl+C para terminar.");
            _=display.ReadConsole(lifetime.Token);
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var socket = await listener.AcceptTcpClientAsync(lifetime.Token);
                    socket.NoDelay = true;
                    Console.WriteLine("Ligação TCP recebida de " + socket.Client.RemoteEndPoint);
                    clients.RemoveAll(t => t.IsCompleted);
                    clients.Add(Handle(socket, engine, certificate, lifetime.Token,display));
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            finally { listener.Stop(); lifetime.Cancel(); await Task.WhenAll(clients); }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Erro ao iniciar o AnalyzerSimulator: " + e.Message);
            var log = StartupFailure.Save(e);
            if (log is not null) Console.Error.WriteLine("Registo do erro: " + log);
            if (!args.Contains("--no-pause") && StartupFailure.HasOwnConsole())
            {
                Console.Error.WriteLine("Prima uma tecla para fechar esta janela.");
                try { Console.ReadKey(true); } catch (InvalidOperationException) { }
            }
            return 1;
        }
    }

    /// <summary>
    /// Authenticates one TLS peer and dispatches correlated start, data, heartbeat and stop frames to
    /// the shared analysis engine.
    /// </summary>
    private static async Task Handle(TcpClient socket, AnalysisEngine engine, X509Certificate2 certificate, CancellationToken token,AnalyzerDisplay display)
    {
        using (socket)
        {
            try
            {
                using var stream = new SslStream(socket.GetStream());
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
                handshake.CancelAfter(TimeSpan.FromSeconds(10));
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, handshake.Token);
                while (!token.IsCancellationRequested)
                {
                    var message = await SocketProtocol.ReadAsync(stream, token);
                    if(message.Type=="analysis.ping")
                    {
                        await SocketProtocol.WriteAsync(stream,SocketMessage.Create(AnalysisProtocol.Accepted,message.RequestId,new{sessionId=Guid.Empty,state="ready",capabilities=new[]{"machineList"}}),token);continue;
                    }
                    AnalysisAccepted result;
                    if(message.Type=="analysis.machineList")
                    {
                        display.UpdateMachines(message.Payload.GetProperty("machines").Deserialize<AnalysisMachine[]>(SocketProtocol.Json)??throw new JsonException());
                        result=new(Guid.Empty,"machineListAccepted");
                    }
                    else
                    if (message.Type == AnalysisProtocol.Start)
                    {
                        var start = message.Payload.Deserialize<AnalysisStart>(SocketProtocol.Json) ?? throw new InvalidDataException("Missing start payload.");
                        result = await engine.StartAsync(start);
                    }
                    else if (message.Type == AnalysisProtocol.Stop)
                    {
                        var stop = message.Payload.Deserialize<AnalysisStop>(SocketProtocol.Json) ?? throw new InvalidDataException("Missing stop payload.");
                        result = await engine.StopAsync(stop.SessionId);
                    }
                    else if (message.Type == "analysis.data")
                        result = await engine.DataAsync(message.Payload.Deserialize<AnalysisData>(SocketProtocol.Json) ?? throw new InvalidDataException("Missing data."));
                    else if (message.Type == "analysis.heartbeat")
                        result = await engine.HeartbeatAsync(message.Payload.Deserialize<AnalysisStop>(SocketProtocol.Json)!.SessionId);
                    else throw new InvalidDataException("Unknown analyzer command.");
                    await SocketProtocol.WriteAsync(stream, SocketMessage.Create(AnalysisProtocol.Accepted, message.RequestId, result), token);
                }
            }
            catch (Exception e) when (e is System.Security.Authentication.AuthenticationException or IOException or OperationCanceledException or SocketException or InvalidDataException or JsonException or ArgumentException)
            {
                if (!token.IsCancellationRequested && e is not EndOfStreamException) Console.Error.WriteLine("Ligação: " + e.Message);
            }
        }
    }
}
