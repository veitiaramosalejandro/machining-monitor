// Module: MachineState.cs
// Defines normalized operating states independently of controller-specific native codes.

using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>
/// Defines the normalized CNC operating states reported by the Driver, independently
/// of the controller's native state codes. Unknown means the state is unavailable.
/// </summary>
/// <remarks>
/// The Driver maps native states to these values. A state transition does not by
/// itself identify the beginning or end of a program execution. Null in an event
/// means no state was supplied; Unknown is an explicitly reported unknown state.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<MachineState>))]
public enum MachineState
{
    Unknown = 0, // The controller state is unavailable or cannot be mapped.
    Idle = 1,    // The machine is available and no program is currently running.
    Running = 2, // The machine is executing a program.
    Paused = 3,  // Execution is temporarily suspended, for example by feed hold.
    Stopped = 4, // The controller reports a stopped state; this alone does not imply normal completion.
    Alarm = 5    // The controller reports an alarm operating state.
}
