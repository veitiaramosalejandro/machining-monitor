namespace DriverSimulator;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] != "--gui") return ConsoleSimulation.Run(args.Where(x => x != "--console").ToArray()).GetAwaiter().GetResult();
        ApplicationConfiguration.Initialize();
        Application.Run(new SimulatorForm());
        return 0;
    }
}
