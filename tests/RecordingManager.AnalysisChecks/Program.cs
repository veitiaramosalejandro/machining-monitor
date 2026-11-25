using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

var solution = Path.GetFullPath(args.Length == 0 ? "." : args[0]);
while (!File.Exists(Path.Combine(solution, "MachiningMonitor.slnx"))) solution = Directory.GetParent(solution)?.FullName ?? throw new Exception("Solução não encontrada.");
var manager = Path.Combine(solution, "MachiningMonitor.RecordingManager");
var certPath = Path.Combine(solution, "..", "validation", "localhost-test.pfx");
using var cert = X509CertificateLoader.LoadPkcs12FromFile(certPath, null);
var pin = cert.GetCertHashString(HashAlgorithmName.SHA256);
var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(server => server.ListenLocalhost(17443, listen => listen.UseHttps(cert)));
var captured = new ConcurrentQueue<JsonObject>(); var stopCount = 0;
var stub = builder.Build();
stub.MapPost("/api/analysis/playback", async (HttpContext http) =>
{
    if (http.Request.Headers["X-Api-Key"] != "recording-manager-test-only-key-32") return Results.Unauthorized();
    var packet = (await JsonNode.ParseAsync(http.Request.Body))!.AsObject(); captured.Enqueue(packet);
    // A transient failure must retry the exact pending packet, not advance the sequence.
    return captured.Count <= 2 ? Results.StatusCode(503) : Results.Ok(new { state = "analyzerAccepted" });
});
stub.MapPost("/api/analysis/playback/{machine:guid}/{session:guid}/stop", () => { Interlocked.Increment(ref stopCount); return Results.Ok(); });
await stub.StartAsync();
if (args.Contains("--serve"))
{
    Console.WriteLine("Mock Service: https://localhost:17443");
    Console.WriteLine("Mock certificate SHA-256: " + pin);
    Console.WriteLine("Mock API key: recording-manager-test-only-key-32");
    await stub.WaitForShutdownAsync();
    return;
}
var cookies = new CookieContainer();
using var handler = new HttpClientHandler { CookieContainer = cookies, ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
    errors == System.Net.Security.SslPolicyErrors.None || certificate?.GetCertHashString(HashAlgorithmName.SHA256) == pin };
using var client = new HttpClient(handler) { BaseAddress = new("https://localhost:7445"), Timeout = TimeSpan.FromSeconds(20) };
client.DefaultRequestHeaders.Add("X-RecordingManager", "1");
using var socketInvoker=new HttpMessageInvoker(handler,disposeHandler:false);
var checks = new List<string>();
void Check(bool value, string title) { if (!value) throw new Exception("FAIL: " + title); checks.Add("PASS: " + title); }
async Task<JsonNode> Post(string path, object payload)
{ using var response = await client.PostAsJsonAsync(path, payload); var text = await response.Content.ReadAsStringAsync(); if (!response.IsSuccessStatusCode) throw new Exception(path + " => " + text); return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!; }
Guid session = default;
ClientWebSocket? audio = null;
using var audioLifetime = new CancellationTokenSource();
Task? sendingAudio = null;
try
{
    await Post("/api/login", new { key = (await File.ReadAllTextAsync(Path.Combine(manager, "Data", "initial-access-key.txt"))).Trim() });
    var list = (await client.GetFromJsonAsync<JsonArray>("/api/libraries/recordings"))!;
    var entry = list.OfType<JsonObject>().First(e => e["name"]!.ToString().StartsWith("Validacao_Web_") && e["name"]!.ToString().EndsWith("_renomeada"));
    var root = "/api/libraries/recordings/" + entry["id"];
    var detail = (await client.GetFromJsonAsync<JsonObject>(root))!;
    var context = detail["contexts"]![0]!["context"]!.DeepClone();
    var machine = Guid.NewGuid();
    var opened = await Post(root + "/analysis", new { host = "localhost", port = 17443, machineId = machine,
        broadcastHost = "localhost", broadcastPort = 18555, certificateSha256 = pin, apiKey = "recording-manager-test-only-key-32", position = .1, paused = true, source = "external", offsetMs = 0 });
    session = Guid.Parse(opened["id"]!.ToString());
    audio = new ClientWebSocket();audio.Options.SetRequestHeader("Origin","https://localhost:7445");
    audio.Options.HttpVersion=args.Contains("--http1")?HttpVersion.Version11:HttpVersion.Version20;
    audio.Options.HttpVersionPolicy=HttpVersionPolicy.RequestVersionExact;
    await audio.ConnectAsync(new Uri($"wss://localhost:7445/api/analysis/{session}/audio"),socketInvoker,CancellationToken.None);
    sendingAudio=Task.Run(async()=>
    {
        var pcm=new byte[16384];long sample=0;
        try{while(!audioLifetime.IsCancellationRequested){for(var frame=0;frame<4096;frame++,sample++){System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(frame*4,2),(short)(Math.Sin(sample*2*Math.PI*440/48000)*10000));System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(frame*4+2,2),(short)(Math.Sin(sample*2*Math.PI*880/48000)*10000));}await audio.SendAsync(pcm.AsMemory(),WebSocketMessageType.Binary,true,audioLifetime.Token);await Task.Delay(85,audioLifetime.Token);}}
        catch(Exception error)when(error is OperationCanceledException or WebSocketException){}
    });
    await Post($"/api/analysis/{session}/position", new { position = .1, paused = false, speed = 1, context });
    var deadline = DateTime.UtcNow.AddSeconds(12);
    while (captured.Count < 4 && DateTime.UtcNow < deadline) await Task.Delay(200);
    var packets = captured.ToArray();
    Check(packets.Length >= 4, "Pedidos de análise chegam exclusivamente à API HTTPS do serviço simulado");
    Check(packets[0].ToJsonString() == packets[1].ToJsonString() && packets[1].ToJsonString() == packets[2].ToJsonString(), "503 conserva o pedido e a sequência durante as repetições");
    Check(packets.All(p => p["sessionId"]!.ToString() == session.ToString()), "Recuperação conserva a identidade da sessão");
    var audioStatus=(await client.GetFromJsonAsync<JsonObject>($"/api/analysis/{session}"))!;
    Check(audioStatus["audioBytesReceived"]!.GetValue<long>()>0,"Áudio processado chega ao gestor por WSS sem depender das confirmações da IA");
    Check(DateTimeOffset.Parse(packets[0]["expiresAtUtc"]!.ToString()) > DateTimeOffset.UtcNow.AddDays(2.99), "Credenciais têm validade finita de três dias");
    var user = packets[0]["username"]!.ToString(); var secret = packets[0]["token"]!.ToString();
    var rtsp = $"rtsp://{user}:{secret}@localhost:18555/audio";
    var probeStart = new ProcessStartInfo(Path.Combine(manager, "Tools", "FFmpeg", "ffprobe.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
    foreach (var arg in new[] { "-v", "error", "-rtsp_transport", "tcp", "-i", rtsp, "-show_entries", "stream=codec_name", "-of", "default=nw=1" }) probeStart.ArgumentList.Add(arg);
    using (var probe = Process.Start(probeStart)!)
    {
        var output = probe.StandardOutput.ReadToEndAsync(); var errors = probe.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await probe.WaitForExitAsync(timeout.Token); } catch { probe.Kill(true); throw; }
        Check(probe.ExitCode == 0 && (await output).Contains("aac"), "O áudio RTSP é acessível com a credencial temporária da sessão"); await errors;
    }
    var edited = context.DeepClone(); edited["Notes"] = "Edição ainda em pausa";
    await Post($"/api/analysis/{session}/position", new { position = 1.2, paused = true, speed = 1, context = edited });
    await Task.Delay(1600);
    var paused = captured.ToArray().Last();
    Check(paused["paused"]!.GetValue<bool>() && paused["context"]!["Notes"]!.ToString() != "Edição ainda em pausa", "Pausa manual conserva o último contexto confirmado até à retoma");
    await Post($"/api/analysis/{session}/position", new { position = 1.2, paused = false, speed = 1, context = edited });
    await Task.Delay(1600);
    Check(captured.ToArray().Last()["context"]!["Notes"]!.ToString() == "Edição ainda em pausa", "Retomar aplica o contexto editado sem esperar pela IA no navegador");
    Check(captured.All(p => p["username"]!.ToString() == user && p["token"]!.ToString() == secret), "Pausa, seek e retoma conservam as credenciais");
    await Post($"/api/analysis/{session}/stop", new { });
    await Post($"/api/analysis/{session}/stop", new { }); session = default;
    Check(stopCount == 1, "Desativação explícita é transmitida ao serviço");
    using var socket = new System.Net.Sockets.TcpClient();
    var connected = false; try { await socket.ConnectAsync("localhost", 18555); connected = true; } catch (System.Net.Sockets.SocketException) { }
    Check(!connected, "Desativar revoga o acesso e fecha a emissão RTSP");
    await File.WriteAllLinesAsync(Path.Combine(solution, "tests", "RecordingManager.Checks", "VALIDACAO_IA.txt"), checks);
    foreach (var check in checks) Console.WriteLine(check);
}
finally
{
    if (session != Guid.Empty) try { await Post($"/api/analysis/{session}/stop", new { }); } catch { }
    audioLifetime.Cancel();audio?.Abort();if(sendingAudio is not null)await sendingAudio;audio?.Dispose();
    await stub.StopAsync(); await stub.DisposeAsync();
}
