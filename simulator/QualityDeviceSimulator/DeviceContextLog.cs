using MachiningMonitor.Contracts;
using MachiningMonitor.Core;
namespace QualityDeviceSimulator;

/// <summary>Tracks independent executions and reports only actual machining-field changes.</summary>
public sealed class DeviceContextLog
{
    private readonly Dictionary<(Guid Machine,Guid Driver,string? Execution),MachiningContext> previous = new();
    private readonly Queue<(Guid Machine,Guid Driver,string? Execution)> order = new();

    /// <summary>Uses a compact first-receipt message and a bounded, detached comparison baseline.</summary>
    public string[] Receive(MachiningContext context)
    {
        var key=(context.MachineId,context.DriverSessionId,context.ExecutionId);
        var lines=previous.TryGetValue(key,out var before) ? ContextLogFormatter.Changes(before,context).ToArray() : ["Contexto inicial recebido", context.MachineState is {} state ? "MachineState = "+(int)state+" ("+state+")" : "MachineState = null"];
        if(before is null){order.Enqueue(key);if(order.Count>128)previous.Remove(order.Dequeue());}
        previous[key]=AnalysisContextJson.Read(AnalysisContextJson.Write(context));
        return lines;
    }
}
