using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Service;

/// <summary>Exercises a real single TLS connection without a machine-bound simulator.</summary>
internal sealed class DeviceServicePeer : IAsyncDisposable
{
    private readonly TcpClient socket = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim writer = new(1);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<SocketMessage>> pending = new();
    private SslStream stream = null!;
    private Task reader = Task.CompletedTask;
    public ConcurrentQueue<JsonElement> Data { get; } = new();

    /// <summary>Opens a real TLS session authenticated by the global key without selecting a machine.</summary>
    public async Task Connect(int port, string key, X509Certificate2 certificate)
    {
        await socket.ConnectAsync("localhost", port);
        stream = new SslStream(socket.GetStream(), false, (_, remote, _, _) => remote?.GetCertHashString() == certificate.GetCertHashString());
        await stream.AuthenticateAsClientAsync("localhost");
        await SocketProtocol.WriteAsync(stream, SocketMessage.Create("hello", Guid.NewGuid(), new SocketHello(key, Guid.Empty)), lifetime.Token);
        var welcome = await SocketProtocol.ReadAsync(stream, lifetime.Token);
        if (welcome.Type != "welcome") throw new InvalidOperationException("Global hello rejected.");
        reader = Read();
    }

    /// <summary>Sends a correlated request and waits for its response with a bounded deadline.</summary>
    public async Task<SocketMessage> Call(string type, object payload)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<SocketMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        try { await Write(SocketMessage.Create(type, id, payload)); return await completion.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { pending.TryRemove(id, out _); }
    }

    /// <summary>Serializes writes from test requests and automatic probe responses.</summary>
    private async Task Write(SocketMessage message)
    {
        await writer.WaitAsync(lifetime.Token);
        try { await SocketProtocol.WriteAsync(stream, message, lifetime.Token); }
        finally { writer.Release(); }
    }

    /// <summary>Collects delivered data and responds to service probes independently of test requests.</summary>
    private async Task Read()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var frame = await SocketProtocol.ReadAsync(stream, lifetime.Token);
                if (frame.Type == "ping") await Write(SocketMessage.Create("pong", frame.RequestId, new { }));
                else if (frame.Type == "data") Data.Enqueue(frame.Payload.Clone());
                else if (pending.TryGetValue(frame.RequestId, out var completion)) completion.TrySetResult(frame);
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or System.Net.Sockets.SocketException) { }
    }

    /// <summary>Stops the test session and observes its reader before releasing resources.</summary>
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();socket.Dispose();
        await reader;
        stream?.Dispose();writer.Dispose();lifetime.Dispose();
    }
}
