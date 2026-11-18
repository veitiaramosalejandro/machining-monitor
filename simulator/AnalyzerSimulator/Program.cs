using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MachiningMonitor.Contracts;

namespace AnalyzerSimulator;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        string Option(string name, string fallback) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback; }
        if (args.Contains("--help")) { Console.WriteLine("AnalyzerSimulator [--listen 0.0.0.0] [--port 7444] [--ffmpeg path-to-ffmpeg.exe]"); return 0; }
        try
        {
            var address = IPAddress.Parse(Option("--listen", "0.0.0.0"));
            var port = int.Parse(Option("--port", AnalysisProtocol.DefaultPort.ToString()));
            var ffmpeg = AnalyzerTools.FindFFmpeg(Option("--ffmpeg", ""), AppContext.BaseDirectory, Environment.CurrentDirectory, Environment.GetEnvironmentVariable("PATH"));
            using var lifetime = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; lifetime.Cancel(); };
            await using var engine = new AnalysisEngine(ffmpeg, text => Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}"));
            var listener = new TcpListener(address, port);
            var clients = new List<Task>();
            listener.Start(); Console.WriteLine($"À escuta em {address}:{port}. Ctrl+C para terminar.");
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var socket = await listener.AcceptTcpClientAsync(lifetime.Token);
                    socket.NoDelay = true;
                    Console.WriteLine("Ligação TCP recebida de " + socket.Client.RemoteEndPoint);
                    clients.RemoveAll(t => t.IsCompleted);
                    clients.Add(Handle(socket, engine, lifetime.Token));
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

    private static async Task Handle(TcpClient socket, AnalysisEngine engine, CancellationToken token)
    {
        using (socket)
        {
            try
            {
                var stream = socket.GetStream();
                while (!token.IsCancellationRequested)
                {
                    var message = await SocketProtocol.ReadAsync(stream, token);
                    AnalysisAccepted result;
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
                    else throw new InvalidDataException("Unknown analyzer command.");
                    await SocketProtocol.WriteAsync(stream, SocketMessage.Create(AnalysisProtocol.Accepted, message.RequestId, result), token);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or InvalidDataException or JsonException or ArgumentException)
            {
                if (!token.IsCancellationRequested && e is not EndOfStreamException) Console.Error.WriteLine("Ligação: " + e.Message);
            }
        }
    }
}
