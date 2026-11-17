// Module: MachineActivity.cs
// Defines the physical activity currently being performed by the CNC, independently of execution state.
using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Describes the current physical CNC activity while MachineState describes controller execution.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MachineActivity>))]
public enum MachineActivity
{
    Unknown = 0, // The physical activity is unavailable or cannot be mapped.
    Idle = 1, // No machining activity is currently active.
    WarmUp = 2, // The machine is warming up.
    Machining = 3, // The machine is performing machining work.
    ToolChange = 4, // A tool-change interval is active.
    ToolMeasurement = 5 // A tool-measurement interval is active.
}
