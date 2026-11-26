using MachiningMonitor.Contracts;

namespace DriverSimulator;

/// <summary>
/// Runs a bounded sample CNC execution through the same persistent Driver transport used by the desktop
/// simulator.
/// </summary>
internal static class ConsoleSimulation
{

    /// <summary>Runs a sample execution over the same persistent TCP/TLS client as the desktop UI.</summary>
    public static async Task<int> Run(string[] args)
    {
        var address = args.ElementAtOrDefault(0) ?? "tls://localhost:7443";
        if (!Guid.TryParse(args.ElementAtOrDefault(1), out var machine) || machine == Guid.Empty)
        {
            Console.Error.WriteLine("Provide the machine GUID as the second argument.");
            return 1;
        }
        var holdSeconds = 20;
        if (args.Length > 2 && (!int.TryParse(args[2], out holdSeconds) || holdSeconds is < 1 or > 3600))
        {
            Console.Error.WriteLine("The optional third argument is the execution duration in seconds (1-3600).");
            return 1;
        }
        var program = args.ElementAtOrDefault(3)?.Trim() ?? "SIMULATION.NC";
        var key = Environment.GetEnvironmentVariable("MACHININGMONITOR_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            Console.Error.WriteLine("Set MACHININGMONITOR_API_KEY before running the simulator.");
            return 1;
        }
        try
        {
            using var simulation = new SimulationSession(address, machine, key, program, args.ElementAtOrDefault(4) ?? "");
            simulation.SocketDataReceived += data => Console.WriteLine("TCP service data: " + data);
            await simulation.SendOccurrenceAsync(EventOccurrence.ExecutionStarted, "");
            Console.WriteLine("ExecutionStarted accepted. Waiting for service notifications/data.");
            for (var second = 0; second < holdSeconds; second++)
            {
                await simulation.StatusAsync();
                foreach (var item in await simulation.NotificationsAsync())
                    Console.WriteLine(SimulatorLog.ServiceConfirmation(simulation.TransportName, item));
                await Task.Delay(1000);
            }
            await simulation.SendOccurrenceAsync(EventOccurrence.ExecutionCompleted, "");
            Console.WriteLine("ExecutionCompleted accepted.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
