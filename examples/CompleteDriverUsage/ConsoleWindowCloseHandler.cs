// Console-window closure is not delivered through Console.CancelKeyPress.
// This adapter belongs to the console example. A GUI Driver should await the same
// lifecycle shutdown from its own FormClosing/application-lifetime event instead.
using System.Runtime.InteropServices;

namespace CompleteDriverUsage;

internal sealed class ConsoleWindowCloseHandler : IDisposable
{
    private readonly CancellationTokenSource stopping;
    private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Handler callback;
    private readonly bool registered;
    private int windowClosing;
    public bool IsWindowClosing => Volatile.Read(ref windowClosing) != 0;

    public ConsoleWindowCloseHandler(CancellationTokenSource stopping)
    {
        this.stopping = stopping;
        callback = HandleSignal; // Retain the delegate while native code can invoke it.
        registered = OperatingSystem.IsWindows() && SetConsoleCtrlHandler(callback, true);
        if (OperatingSystem.IsWindows() && !registered)
            ExampleConsole.Log("Console-window close handler unavailable; use q or Ctrl+C for graceful shutdown.");
    }

    private bool HandleSignal(uint signal)
    {
        // CTRL_CLOSE_EVENT=2, CTRL_LOGOFF_EVENT=5, CTRL_SHUTDOWN_EVENT=6.
        // Ctrl+C/Break remain owned by Console.CancelKeyPress.
        if (signal is not (2 or 5 or 6)) return false;
        Interlocked.Exchange(ref windowClosing, 1);
        try
        {
            // Windows invokes this on a separate thread and terminates the process
            // when the handler returns or its short deadline expires. Cancel work,
            // let RunAsync's finally queue/confirm the end, and wait briefly here.
            // Never use async void for a native shutdown callback.
            stopping.Cancel();
            completed.Task.Wait(TimeSpan.FromSeconds(4));
        }
        catch (ObjectDisposedException) { }
        // Remote confirmation cannot be guaranteed offline. Queued end/status
        // events survive for replay. Forced termination/power loss bypass handlers.
        return true;
    }

    public void Complete() => completed.TrySetResult();
    public void Dispose()
    {
        Complete();
        if (registered) SetConsoleCtrlHandler(callback, false);
        GC.KeepAlive(callback);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool Handler(uint signal);
    [DllImport("Kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(Handler handler, [MarshalAs(UnmanagedType.Bool)] bool add);
}
