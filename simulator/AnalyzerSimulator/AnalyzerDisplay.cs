using MachiningMonitor.Contracts;

namespace AnalyzerSimulator;

/// <summary>Starts with an empty directory and lists only machines advertised by the connected service.</summary>
public sealed class AnalyzerDisplay
{
    private readonly object gate=new();
    private AnalysisMachine[] machines=[];
    private Guid? selected;

    /// <summary>Notifies the console when machine choices change.</summary>
    public event Action? DirectoryChanged;

    /// <summary>Returns the selected identity, or null when all machines are visible.</summary>
    public Guid? SelectedMachine { get { lock(gate)return selected; } }

    /// <summary>Returns a detached snapshot of the current startup choices.</summary>
    public AnalysisMachine[] Machines { get { lock(gate)return machines.ToArray(); } }

    /// <summary>Replaces the advertised inventory without stopping or changing any analysis session.</summary>
    public void UpdateMachines(AnalysisMachine[] directory)
    {
        if(directory.Any(m=>m.MachineId==Guid.Empty||m.MachineName is null)||directory.Select(m=>m.MachineId).Distinct().Count()!=directory.Length)throw new ArgumentException("Invalid Analyzer machine directory.");
        lock(gate)
        {
            var next=directory.OrderBy(m=>m.MachineName).ThenBy(m=>m.MachineId).ToArray();
            if(machines.SequenceEqual(next))return;
            machines=next;if(selected is {} id&&!machines.Any(m=>m.MachineId==id))selected=null;
        }
        DirectoryChanged?.Invoke();
    }

    /// <summary>Selects all machines or one advertised identity; this changes only displayed output.</summary>
    public void Select(Guid? machine)
    {
        lock(gate){if(machine is {} id&&!machines.Any(m=>m.MachineId==id))throw new ArgumentException("Selecione uma máquina da lista.");selected=machine;}
    }

    /// <summary>Checks visibility while all hidden machines continue receiving and processing data.</summary>
    public bool IsVisible(Guid machine){lock(gate)return selected is null||selected==machine;}

    /// <summary>Returns a human-readable machine name for mixed-machine console output.</summary>
    public string Name(Guid machine){lock(gate)return machines.FirstOrDefault(m=>m.MachineId==machine)?.MachineName??machine.ToString("D");}

    /// <summary>Prints the available choices without waiting for input or blocking the listener.</summary>
    public void ShowMenu()
    {
        var snapshot=Machines;
        Console.WriteLine("Visualização do Analyzer: 0 — Todas as máquinas");
        for(var i=0;i<snapshot.Length;i++)Console.WriteLine((i+1)+" — "+snapshot[i].MachineName+" ("+snapshot[i].MachineId+")");
        Console.WriteLine(snapshot.Length==0?"A aguardar a lista do serviço. Prima M para atualizar as opções.":"Introduza o número e prima Enter. M mostra novamente a lista; 0 mostra todas.");
    }

    /// <summary>Runs console selection separately from TLS processing so an unanswered menu never pauses analysis.</summary>
    public async Task ReadConsole(CancellationToken token)
    {
        if(Console.IsInputRedirected)return;
        try
        {
            while(!token.IsCancellationRequested)
            {
                var line=await Task.Run(Console.ReadLine).WaitAsync(token);if(line is null)return;
                if(line.Trim().Equals("m",StringComparison.OrdinalIgnoreCase)){ShowMenu();continue;}
                var snapshot=Machines;
                if(int.TryParse(line,out var number)&&number>=0&&number<=snapshot.Length){Select(number==0?null:snapshot[number-1].MachineId);Console.WriteLine("Visualização: "+(SelectedMachine is {} id?Name(id):"Todas as máquinas"));}
                else Console.WriteLine("Escolha uma opção da lista. Prima M para a mostrar.");
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){ }
    }
}
