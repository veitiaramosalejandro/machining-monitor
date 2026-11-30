using System.Text.Json;
using MachiningMonitor.Contracts;

namespace AnalyzerSimulator;

/// <summary>Owns the received machine directory and a presentation-only console filter.</summary>
public sealed class AnalyzerDisplay
{
    private readonly object gate=new();
    private readonly string? path;
    private AnalysisMachine[] machines=[];
    private Guid? selected;
    private bool authoritative;

    /// <summary>Notifies the console when machine choices change.</summary>
    public event Action? DirectoryChanged;

    /// <summary>Returns the selected identity, or null when all machines are visible.</summary>
    public Guid? SelectedMachine { get { lock(gate)return selected; } }

    /// <summary>Returns a detached snapshot of the current startup choices.</summary>
    public AnalysisMachine[] Machines { get { lock(gate)return machines.ToArray(); } }

    /// <summary>Restores the last known directory so machines can be selected before new contexts arrive.</summary>
    public AnalyzerDisplay(string? cachePath=null)
    {
        path=cachePath;
        if(path is not null&&File.Exists(path))try{machines=JsonSerializer.Deserialize<AnalysisMachine[]>(File.ReadAllText(path),SocketProtocol.Json)??[];}catch(Exception error)when(error is IOException or JsonException or UnauthorizedAccessException){ }
    }

    /// <summary>Replaces the advertised inventory without stopping or changing any analysis session.</summary>
    public void UpdateMachines(AnalysisMachine[] directory,bool authoritative=true)
    {
        if(directory.Any(m=>m.MachineId==Guid.Empty||m.MachineName is null)||directory.Select(m=>m.MachineId).Distinct().Count()!=directory.Length)throw new ArgumentException("Invalid Analyzer machine directory.");
        lock(gate)
        {
            this.authoritative|=authoritative;
            var next=directory.OrderBy(m=>m.MachineName).ThenBy(m=>m.MachineId).ToArray();
            if(machines.SequenceEqual(next))return;
            machines=next;if(selected is {} id&&!machines.Any(m=>m.MachineId==id))selected=null;
            if(path is not null)try{Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(temporary,JsonSerializer.Serialize(machines,SocketProtocol.Json));File.Move(temporary,path,true);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){ }
        }
        DirectoryChanged?.Invoke();
    }

    /// <summary>Learns names from actual contexts when connected to an older service without inventory support.</summary>
    public void Observe(MachiningContext context)
    {
        lock(gate)if(authoritative)return;
        var directory=Machines;
        if(!directory.Any(m=>m.MachineId==context.MachineId))UpdateMachines([..directory,new(context.MachineId,context.MachineName??context.MachineId.ToString("D"))],false);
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
