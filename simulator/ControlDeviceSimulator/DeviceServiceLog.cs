using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Core;

namespace ControlDeviceSimulator;

/// <summary>Separates service-forwarded events from received context changes in the device log.</summary>
public sealed class DeviceServiceLog
{
    private readonly DeviceContextLog contexts=new();

    /// <summary>
    /// Labels service-forwarded events separately from initial/changed contexts, formatting
    /// state/activity numbers and hiding initial event context identities.
    /// </summary>
    /// <remarks>
    /// Receiving an event is only a display operation. The control-device session updates its production
    /// snapshot from context messages; event logging must not replace that snapshot or start an
    /// execution.
    /// </remarks>
    public string[] Receive(JsonElement data)
    {
        if(data.TryGetProperty("kind",out var messageKind)&&messageKind.GetString()=="machineList")return MachineDirectory(data);
        if(data.TryGetProperty("kind",out var kind)&&kind.GetString()=="event"&&data.TryGetProperty("event",out var payload))
        {
            var item=payload.Deserialize<MachiningEvent>(MachiningContractJson.Options)!;
            var value=item.Value;
            var text=item.Occurrence==EventOccurrence.ExecutionStarted?"contexto inicial":value is null||value.Value.ValueKind==JsonValueKind.Null?"null":value.Value.GetRawText();
            if(item.Occurrence==EventOccurrence.MachineStateChanged&&MachiningContextReducer.TryEnum<MachineState>(value,out var state))text=(int)state+" ("+state+")";
            if(item.Occurrence==EventOccurrence.MachineActivityChanged&&MachiningContextReducer.TryEnum<MachineActivity>(value,out var activity))text=(int)activity+" ("+activity+")";
            return ["[Evento] "+item.Occurrence+"; Value = "+text];
        }
        if(data.TryGetProperty("context",out var context)||
           (data.TryGetProperty("kind",out kind)&&kind.GetString()=="context"&&data.TryGetProperty("data",out context)))
            return contexts.Receive(AnalysisContextJson.Read(context)).Select(line=>"[Contexto] "+line).ToArray();
        return [];
    }

    /// <summary>Logs only the selected machine's business data while retaining global directory receipts.</summary>
    public string[] Receive(JsonElement data, Guid selectedMachine)
    {
        if (data.TryGetProperty("kind", out var kind) && kind.GetString() == "machineList") return Receive(data);
        if (selectedMachine == Guid.Empty) return [];
        JsonElement business;
        if (data.TryGetProperty("kind", out kind) && kind.GetString() == "event" && data.TryGetProperty("event", out business)) { }
        else if (!(data.TryGetProperty("context", out business) ||
                   (data.TryGetProperty("kind", out kind) && kind.GetString() == "context" && data.TryGetProperty("data", out business)))) return [];
        if (business.ValueKind != JsonValueKind.Object || !business.TryGetProperty("machineId", out var machine) ||
            machine.ValueKind != JsonValueKind.String || !machine.TryGetGuid(out var id) || id != selectedMachine) return [];
        return Receive(data);
    }

    /// <summary>Displays the received directory explicitly without inferring delivery from a context or enabling classification.</summary>
    private static string[] MachineDirectory(JsonElement data)
    {
        if (!data.TryGetProperty("machines", out var machines)) return ["[Máquinas] Lista recebida inválida."];
        if (machines.ValueKind != JsonValueKind.Array) return ["[Máquinas] Lista recebida inválida."];
        foreach (var machine in machines.EnumerateArray())
        {
            if (machine.ValueKind != JsonValueKind.Object ||
                !machine.TryGetProperty("machineId", out var id) || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var guid) || guid == Guid.Empty ||
                !machine.TryGetProperty("machineName", out var name) || name.ValueKind != JsonValueKind.String)
                return ["[Máquinas] Lista recebida inválida."];
        }
        return ["[Máquinas] Lista de máquinas recebida."];
    }

}
