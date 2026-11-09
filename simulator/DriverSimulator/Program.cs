namespace DriverSimulator;

// Entrada do simulador: sem argumentos ou com --gui abre a janela; com argumentos executa a simulacao de consola.
internal static class Program
{
    // Windows Forms requer STA. O modo consola tem uma implementacao propria em ConsoleSimulation, nao usa SimulationSession.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] != "--gui") return ConsoleSimulation.Run(args.Where(x => x != "--console").ToArray()).GetAwaiter().GetResult();
        ApplicationConfiguration.Initialize();
        Application.Run(new SimulatorForm());
        return 0;
    }
}
