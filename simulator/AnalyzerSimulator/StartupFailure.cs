using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AnalyzerSimulator;

/// <summary>
/// Retains actionable Analyzer startup diagnostics and determines whether the application owns its
/// console window.
/// </summary>
internal static class StartupFailure
{

    /// <summary>
    /// Retrieves the native list of processes attached to the current Windows console.
    /// </summary>
    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList([Out] uint[] processes, uint count);

    /// <summary>
    /// Determines whether keeping the current console open would affect only this application.
    /// </summary>
    public static bool HasOwnConsole()
    {
        if (!OperatingSystem.IsWindows() || Debugger.IsAttached || Console.IsInputRedirected || Console.IsOutputRedirected) return false;
        try { return GetConsoleProcessList(new uint[2], 2) == 1; }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Attempts to persist the startup exception and returns its diagnostic path, allowing startup
    /// reporting to continue if saving fails.
    /// </summary>
    public static string? Save(Exception error)
    {
        var text = $"{DateTimeOffset.Now:o}{Environment.NewLine}Application: {AppContext.BaseDirectory}{Environment.NewLine}Working directory: {Environment.CurrentDirectory}{Environment.NewLine}{error}{Environment.NewLine}";
        foreach (var path in new[] {
            Path.Combine(AppContext.BaseDirectory, "AnalyzerSimulator-erro.log"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MachiningMonitor", "AnalyzerSimulator", "AnalyzerSimulator-erro.log"),
            Path.Combine(Path.GetTempPath(), "AnalyzerSimulator-erro.log") })
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.AppendAllText(path, text, new System.Text.UTF8Encoding(false)); return path; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { }
        }
        return null;
    }
}
