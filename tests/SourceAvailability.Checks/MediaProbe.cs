using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MachiningMonitor.Service;
using MachiningMonitor.Service.Recording;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// Checks real media-source availability and optional manager audio authorization using isolated probe
/// processes.
/// </summary>
static class MediaProbe
{

    /// <summary>
    /// Runs the supplied media server and FFmpeg probe fixtures and verifies reachable sources and
    /// optional authenticated playback access.
    /// </summary>
    public static async Task Check(string serverPath, string ffmpeg, string? managerAuthScript = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var folder = Path.Combine(AppContext.BaseDirectory, "media-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var yaml = Path.Combine(folder, "mediamtx.yml");
        await File.WriteAllTextAsync(yaml, $"""
logLevel: error
rtspAddress: 127.0.0.1:{port}
rtspTransports: [tcp]
rtspAuthMethods: [basic]
rtmp: false
hls: false
webrtc: false
srt: false
api: false
authMethod: internal
authInternalUsers:
  - user: any
    ips: ['127.0.0.1']
    permissions:
      - action: publish
        path: audio
  - user: recorded
    pass: test-password
    permissions:
      - action: read
        path: audio
paths:
  audio:
    source: publisher
""");
        Process Start(string executable, params string[] arguments)
        {
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            var process = Process.Start(info)!;
            process.BeginErrorReadLine(); process.BeginOutputReadLine();
            return process;
        }
        Process? authHost = null;
        if (managerAuthScript is not null)
        {
            var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            authHost = Start(powershell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", managerAuthScript, "-Folder", folder);
            var ready = Path.Combine(folder, "auth.json");
            for (var i = 0; i < 100 && !File.Exists(ready); i++)
            {
                if (authHost.HasExited) throw new Exception("Manager auth host exited.");
                await Task.Delay(100);
            }
            using var auth = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(ready));
            var text = (await File.ReadAllTextAsync(yaml)).Replace("\r\n", "\n");
            var begin = text.IndexOf("authMethod: internal", StringComparison.Ordinal);
            var end = text.IndexOf("paths:", begin, StringComparison.Ordinal);
            text = text[..begin] + "authMethod: http\nauthHTTPAddress: " + auth.RootElement.GetProperty("AuthUrl").GetString() + "\nauthHTTPExclude: []\napi: true\napiAddress: 127.0.0.1:" + auth.RootElement.GetProperty("ApiPort").GetInt32() + "\n" + text[end..];
            text = text.Replace("api: false\n", "");
            await File.WriteAllTextAsync(yaml, text);
        }
        using var server = Start(serverPath, yaml);
        Process? publisher = null;
        try
        {
            for (var i = 0; i < 30; i++)
            {
                if (server.HasExited) throw new Exception("RTSP test server exited.");
                try { using var socket = new TcpClient(); await socket.ConnectAsync(IPAddress.Loopback, port); break; }
                catch (SocketException) { await Task.Delay(100); }
            }
            var url = $"rtsp://127.0.0.1:{port}/audio";
            publisher = Start(ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-c:a", "aac", "-f", "rtsp", "-rtsp_transport", "tcp", url);
            var config = new MachineRecordingConfiguration { Mode = "AUDIO", AudioRtspUrl = url, AudioRtspUsername = "recorded", AudioRtspPassword = "test-password" };
            var coordinator = new AnalysisCoordinator(null!, null!, null!, NullLogger<AnalysisCoordinator>.Instance);
            if (coordinator.ApplyPlaybackSourceCredentials(Guid.NewGuid(), config)) throw new Exception("Unexpected analysis session.");
            var result = await RecordingSources.Check(ffmpeg, config, 50, CancellationToken.None);
            if (result is not [{ Available: true }]) throw new Exception("Broadcast without analysis was not detected.");
            config.AudioRtspPassword = "wrong-password";
            result = await RecordingSources.Check(ffmpeg, config, 50, CancellationToken.None);
            if (result is not [{ Available: false }]) throw new Exception("Invalid password was accepted.");
            if (managerAuthScript is not null)
            {
                config.AudioRtspUsername = "session_test"; config.AudioRtspPassword = new string('a', 43);
                result = await RecordingSources.Check(ffmpeg, config, 50, CancellationToken.None);
                if (result is not [{ Available: true }]) throw new Exception("Temporary token was not accepted.");
                async Task Command(string action, string password = "")
                {
                    var id = Guid.NewGuid().ToString("N");
                    await File.WriteAllTextAsync(Path.Combine(folder, "command.json"), System.Text.Json.JsonSerializer.Serialize(new { Action = action, Password = password, Id = id }));
                    for (var i = 0; i < 100; i++)
                    {
                        var ack = Path.Combine(folder, "ack");
                        if (File.Exists(ack) && await File.ReadAllTextAsync(ack) == id) return;
                        await Task.Delay(50);
                    }
                    throw new Exception("Auth command timeout.");
                }
                await Command("revoke");
                result = await RecordingSources.Check(ffmpeg, config, 50, CancellationToken.None);
                if (result is not [{ Available: false }]) throw new Exception("Revoked token was accepted.");
                config.AudioRtspUsername = "recorded"; config.AudioRtspPassword = "test-password";
                result = await RecordingSources.Check(ffmpeg, config, 50, CancellationToken.None);
                if (result is not [{ Available: true }]) throw new Exception("Revocation also disabled configured access.");
                const string replacement = "new@password#%&/123";
                await Command("password", replacement);
                result = await RecordingSources.Check(ffmpeg, config, 50, CancellationToken.None);
                if (result is not [{ Available: false }]) throw new Exception("Old configured password was accepted.");
                config.AudioRtspPassword = replacement;
                result = await RecordingSources.Check(ffmpeg, config, 50, CancellationToken.None);
                if (result is not [{ Available: true }]) throw new Exception("New configured password was not accepted.");
                Console.WriteLine("PASS: real Manager HTTP auth + MediaMTX + service FFmpeg probe: configured password with active token, temporary token, revocation, configured access after revocation, password change and URL escaping.");
            }
            else Console.WriteLine("PASS: real RTSP broadcast without analysis decoded successfully; incorrect password rejected.");
        }
        finally
        {
            if (publisher is not null) { if (!publisher.HasExited) publisher.Kill(true); publisher.Dispose(); }
            if (!server.HasExited) server.Kill(true);
            if (authHost is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "stop"), "");
                if (!authHost.WaitForExit(2000)) authHost.Kill(true);
                authHost.Dispose();
            }
        }
    }
}
