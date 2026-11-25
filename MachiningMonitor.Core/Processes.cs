using System.Diagnostics;

namespace MachiningMonitor.Core;

/// <summary>Runs redirected media and compatibility processes with bounded cancellation cleanup.</summary>
public static class Processes
{

    /// <summary>Executes the requested operation and returns its captured result after checking process completion.</summary>
    public static async Task<string> Run(string executable, IEnumerable<string> arguments, CancellationToken token,
        string? input = null, string? workingDirectory = null, string? cancellationFile = null)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = input is not null };
        if (workingDirectory is not null) start.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar o processamento.");
        ProcessOwner.Track(process);
        using var cancel = token.Register(() => {
            try { if (cancellationFile is not null) File.WriteAllText(cancellationFile, "cancel"); else if (!process.HasExited) process.Kill(true); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        });
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null) { await process.StandardInput.WriteAsync(input.AsMemory(), token); process.StandardInput.Close(); }
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            var exited = process.WaitForExitAsync();
            if (await Task.WhenAny(exited, Task.Delay(3000)) != exited && !process.HasExited)
                process.Kill(true);
            await process.WaitForExitAsync();
            throw;
        }
        var result = await output; var diagnostic = await error;
        if (process.ExitCode != 0) throw new IOException(diagnostic.Length == 0 ? result : diagnostic);
        return result;
    }
}
