namespace DriverSimulator;

// Simulator entry point: no arguments or --gui opens the window; other arguments run the console simulation.
internal static class Program
{
    // Windows Forms requires STA. ConsoleSimulation implements the console path separately and does not use SimulationSession.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] != "--gui") return ConsoleSimulation.Run(args.Where(x => x != "--console").ToArray()).GetAwaiter().GetResult();
        ApplicationConfiguration.Initialize();
        Application.Run(new SimulatorForm());
        return 0;
    }
}
