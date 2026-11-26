namespace DriverSimulator;
// Simulator entry point: no arguments or --gui opens the window; other arguments run the console simulation.

/// <summary>
/// Selects the Driver simulator desktop UI or its console execution mode at application startup.
/// </summary>
internal static class Program
{
    // Windows Forms requires STA. ConsoleSimulation implements the console path separately and does not use SimulationSession.

    /// <summary>Starts the simulator in command-line mode when arguments are supplied, otherwise opens the Windows Forms UI.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] != "--gui")
            return ConsoleSimulation.Run(args.Where(x => x != "--console").ToArray()).GetAwaiter().GetResult();
        ApplicationConfiguration.Initialize();
        Application.Run(new SimulatorForm());
        return 0;
    }
}
