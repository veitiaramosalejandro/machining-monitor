using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Core;

namespace QualityDeviceSimulator;

/// <summary>Separates service-forwarded events from received context changes in the device log.</summary>
public sealed class DeviceServiceLog
{
    private readonly DeviceContextLog contexts=new();
    public string[] Receive(JsonElement data)
    {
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
}
