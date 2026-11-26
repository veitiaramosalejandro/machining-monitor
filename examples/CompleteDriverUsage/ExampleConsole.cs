// Console-only configuration. The real Driver supplies its own configuration/CNC data.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MachiningMonitor.Driver.Client;

namespace CompleteDriverUsage;

/// <summary>
/// Holds the validated connection, durable queue, scenario paths and execution options used by the
/// teaching runner.
/// </summary>
internal sealed record ExampleSettings(Uri Address, Guid MachineId, string MachineName, string DriverKey,
    string QueueDirectory, string? CaPath, string ContextFile, string EventsFile,
    bool WaitForKeyAtEnd, bool RecoverOnly, bool Abort);

/// <summary>
/// Defines the editable settings.json shape; relative paths follow that file and the visible key is
/// local configuration.
/// </summary>
/// <remarks>
/// These files belong to the teaching console, not the reusable Driver SDK. Real Drivers can supply
/// existing CNC/application settings instead of adopting this JSON configuration layer.
/// </remarks>
internal sealed class ConnectionParameters
{

    /// <summary>
    /// Service endpoint in tls://host:port form; the configured application connects before starting
    /// playback.
    /// </summary>
    public string ServiceAddress { get; set; } = "tls://localhost:7443";

    /// <summary>
    /// Permanent machine GUID shared with the service registration and used to replace the context
    /// template machine identity.
    /// </summary>
    public Guid MachineId { get; set; }

    /// <summary>
    /// Readable machine name supplied to the initial context without changing its permanent GUID.
    /// </summary>
    public string MachineName { get; set; } = "Example CNC";

    /// <summary>
    /// Visible plain-text Driver key in this editable example file; it is distinct from the
    /// classification-device and web login credentials.
    /// </summary>
    public string DriverKey { get; set; } = "";

    /// <summary>
    /// Complete initial-context template path, resolved relative to the selected settings.json
    /// directory.
    /// </summary>
    public string ContextFile { get; set; } = "context.json";

    /// <summary>
    /// Timed event-sequence path, resolved relative to the selected settings.json directory.
    /// </summary>
    public string EventsFile { get; set; } = "events.json";

    /// <summary>
    /// Optional explicit durable queue path; null keeps the stable per-user endpoint/machine directory.
    /// </summary>
    public string? QueueDirectory { get; set; }

    /// <summary>
    /// Optional private-CA certificate path relative to settings.json; null uses normal system trust.
    /// </summary>
    public string? CaCertificateFile { get; set; }

    /// <summary>
    /// Keeps the console open after the final end/status receipts have arrived; the key press does not
    /// control when execution ends.
    /// </summary>
    public bool WaitForKeyAtEnd { get; set; } = true;
}

/// <summary>
/// Keeps parameter files, console input and display separate from the Driver integration operations in
/// Program.
/// </summary>
internal static class ExampleConsole
{
    internal static JsonSerializerOptions FileJson { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>
    /// Writes a timestamped message without allowing detached console output to interrupt final event
    /// persistence or delivery.
    /// </summary>
    public static void Log(string message)
    {
        // Console output can disappear during a native window-close signal. It must
        // never prevent persistence/delivery of the final lifecycle events.
        try { Console.WriteLine($"[{DateTime.Now:dd/MM/yyyy HH:mm:ss}] {message}"); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    // Templates are embedded as well as copied next to the EXE. This lets a relocated
    // example recreate missing DEFAULT parameter files without overwriting user edits.

    /// <summary>
    /// Creates a missing default JSON file from its embedded template without overwriting an existing
    /// developer-edited copy.
    /// </summary>
    public static void EnsureTemplate(string file, string template)
    {
        if (File.Exists(file)) return;
        using var source = typeof(Program).Assembly.GetManifestResourceStream("CompleteDriverUsage." + template)
            ?? throw new IOException("Missing packaged example template: " + template);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        source.CopyTo(target);
    }

    /// <summary>
    /// Loads and validates connection parameters, resolves file paths, applies explicit overrides and
    /// saves the next startup defaults.
    /// </summary>
    public static ExampleSettings ReadSettings(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--demo" or "--no-wait" or "--abort" or "--recover-only") { flags.Add(arg); continue; }
            if (!arg.StartsWith("--", StringComparison.Ordinal)) { positional.Add(arg); continue; }
            if (arg is not ("--settings" or "--service" or "--machine" or "--name" or "--queue" or "--ca" or "--context" or "--events") || ++i >= args.Length)
                throw new ArgumentException("Invalid or incomplete option: " + arg + ". Use --help.");
            options[arg] = args[i];
        }
        if (positional.Count > 3) throw new ArgumentException("Use --help for supported arguments.");
        var settingsFile = Path.GetFullPath(options.GetValueOrDefault("--settings")
            ?? Environment.GetEnvironmentVariable("MACHININGMONITOR_SETTINGS_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "settings.json"));
        var directory = Path.GetDirectoryName(settingsFile)!;
        EnsureTemplate(settingsFile, "settings.json");
        EnsureTemplate(Path.Combine(directory, "context.json"), "context.json");
        EnsureTemplate(Path.Combine(directory, "events.json"), "events.json");
        ConnectionParameters parameters;
        try { parameters = JsonSerializer.Deserialize<ConnectionParameters>(File.ReadAllText(settingsFile), FileJson)
                ?? throw new JsonException("Expected a settings object."); }
        catch (JsonException error) { throw new ArgumentException("Invalid connection settings in " + settingsFile + ": " + error.Message); }

        string? Override(string flag, string environment) => options.GetValueOrDefault(flag) ?? Environment.GetEnvironmentVariable(environment);
        parameters.ServiceAddress = Override("--service", "MACHININGMONITOR_SERVICE_URL")
            ?? (positional.Count > 0 ? "tls://" + positional[0] + ":7443" : parameters.ServiceAddress);
        var machine = Override("--machine", "MACHININGMONITOR_MACHINE_ID") ?? positional.ElementAtOrDefault(1) ?? parameters.MachineId.ToString();
        parameters.MachineName = Override("--name", "MACHININGMONITOR_MACHINE_NAME") ?? parameters.MachineName;
        parameters.DriverKey = Environment.GetEnvironmentVariable("MACHININGMONITOR_API_KEY") ?? parameters.DriverKey;
        parameters.QueueDirectory = Override("--queue", "MACHININGMONITOR_QUEUE_HOME") ?? positional.ElementAtOrDefault(2) ?? parameters.QueueDirectory;
        parameters.CaCertificateFile = Override("--ca", "MACHININGMONITOR_TLS_CA") ?? parameters.CaCertificateFile;
        parameters.ContextFile = options.GetValueOrDefault("--context") ?? parameters.ContextFile;
        parameters.EventsFile = options.GetValueOrDefault("--events") ?? parameters.EventsFile;

        // Configured launches run immediately, without asking the same questions again.
        // On first interactive use only, allow entering missing identity/key; the key
        // is visible and saved as plain text for this editable teaching application.
        if (!Console.IsInputRedirected && !flags.Contains("--demo") &&
            (!Guid.TryParse(machine, out var configured) || configured == Guid.Empty || string.IsNullOrWhiteSpace(parameters.DriverKey)))
        {
            Console.WriteLine("Edit the JSON files beside the executable, or enter the missing connection settings here.");
            parameters.ServiceAddress = Read("Service address", parameters.ServiceAddress);
            machine = Read("MachineId (GUID)", machine);
            parameters.MachineName = Read("Machine name", parameters.MachineName);
            parameters.DriverKey = Read("Machine Driver key (visible)", parameters.DriverKey);
        }
        if (!Uri.TryCreate(parameters.ServiceAddress, UriKind.Absolute, out var address) || address.Scheme != "tls" ||
            address.UserInfo.Length != 0 || address.AbsolutePath != "/" || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException("Use a service address such as tls://server-name:7443.");
        if (address.Port <= 0) address = new UriBuilder(address) { Port = 7443 }.Uri;
        if (!Guid.TryParse(machine, out var machineId) || machineId == Guid.Empty) throw new ArgumentException("Configure a non-empty machine GUID in settings.json.");
        var key = parameters.DriverKey;
        if (key is null || key.Length is < 32 or > 1024 || key.Any(char.IsWhiteSpace)) throw new ArgumentException("Provide the machine Driver key (32-1024 non-whitespace characters) in settings.json.");
        string Resolve(string file) => Path.GetFullPath(file, directory);
        var ca = string.IsNullOrWhiteSpace(parameters.CaCertificateFile) ? null : Resolve(parameters.CaCertificateFile);
        if (ca is not null && !File.Exists(ca)) throw new ArgumentException("The configured CA certificate file does not exist: " + ca);
        if (string.IsNullOrWhiteSpace(parameters.ContextFile) || string.IsNullOrWhiteSpace(parameters.EventsFile))
            throw new ArgumentException("Configure contextFile and eventsFile in settings.json.");
        var endpoint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.Host.ToLowerInvariant() + ":" + address.Port + ":" + machineId)))[..16];
        // Unlike editable parameters, the durable outbox retains its stable per-user
        // location so rebuilding/moving the example cannot silently lose pending events.
        var queue = string.IsNullOrWhiteSpace(parameters.QueueDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MachiningMonitor", "CompleteDriverUsage", endpoint)
            : Resolve(parameters.QueueDirectory);
        parameters.ServiceAddress = address.ToString(); parameters.MachineId = machineId;
        var temporary = settingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(parameters, FileJson) + Environment.NewLine); File.Move(temporary, settingsFile, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new(address, machineId, parameters.MachineName, key, queue, ca, Resolve(parameters.ContextFile), Resolve(parameters.EventsFile),
            parameters.WaitForKeyAtEnd && !flags.Contains("--demo") && !flags.Contains("--no-wait"), flags.Contains("--recover-only"), flags.Contains("--abort"));
    }

    /// <summary>
    /// Reads a visible setup value, retaining the displayed default when the operator submits an empty
    /// line.
    /// </summary>
    private static string Read(string label, string current)
    {
        Console.Write(label + (string.IsNullOrEmpty(current) ? "" : $" [{current}]") + ": ");
        var value = Console.ReadLine(); return string.IsNullOrWhiteSpace(value) ? current : value.Trim();
    }

    /// <summary>
    /// Waits for authenticated connection within a bounded deadline and surfaces paused
    /// credential/certificate failures immediately.
    /// </summary>
    public static async Task WaitForConnectionAsync(PersistentDriverClient client, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while (client.Status.State != DriverConnectionState.Connected)
            {
                if (client.Status.State == DriverConnectionState.Paused && client.Status.Error is { } error) throw error;
                await Task.Delay(100, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("The service connection was not established within 30 seconds. Check the endpoint, TLS certificate and Driver key."); }
    }

    /// <summary>
    /// Waits for the final console key after execution completion has already been accepted by the
    /// service.
    /// </summary>
    public static async Task WaitForExitAsync(CancellationToken token)
    {
        Console.WriteLine("Sequence finished. Press any key to close.");
        if (Console.IsInputRedirected) { await Console.In.ReadLineAsync(token); return; }
        while (!Console.KeyAvailable) await Task.Delay(50, token);
        Console.ReadKey(intercept: true);
    }

    // One monitor owns console input during playback. q or Ctrl+C requests the SAME
    // lifecycle shutdown; no concurrent ReadLine calls compete with the final key wait.

    /// <summary>
    /// Monitors interactive playback for q and cancels the work token without competing with the final
    /// key wait.
    /// </summary>
    public static async Task WatchQuitAsync(CancellationTokenSource stopping, CancellationToken monitorToken)
    {
        if (Console.IsInputRedirected) return;
        try
        {
            while (!monitorToken.IsCancellationRequested)
            {
                if (Console.KeyAvailable && Console.ReadKey(intercept: true).Key == ConsoleKey.Q) { stopping.Cancel(); return; }
                await Task.Delay(50, monitorToken);
            }
        }
        catch (OperationCanceledException) when (monitorToken.IsCancellationRequested) { }
    }

    /// <summary>
    /// Explains the JSON-driven workflow, connection overrides, queue recovery and final key-wait
    /// options.
    /// </summary>
    public static void PrintHelp()
    {
        Console.WriteLine("CompleteDriverUsage: edit settings.json, context.json and events.json beside the executable.");
        Console.WriteLine("Configured startup connects and plays enabled events automatically. delaySeconds is the delay BEFORE each event.");
        Console.WriteLine("After the final three lifecycle events, press any key to close. q / Ctrl+C completes an active execution early.");
        Console.WriteLine("Options: --settings FILE --context FILE --events FILE --service tls://HOST:7443 --machine GUID --name NAME --queue DIRECTORY --ca FILE");
        Console.WriteLine("--no-wait (or legacy --demo) closes without the final key wait; JSON event delays are preserved.");
        Console.WriteLine("--abort chooses an aborted final boundary; --recover-only reconnects the queue without creating a new execution.");
        Console.WriteLine("Connection environment variables and legacy HOST MACHINE_GUID QUEUE_DIRECTORY arguments remain supported.");
    }
}
