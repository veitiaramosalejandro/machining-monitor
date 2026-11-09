// Module: EventCategory.cs
// Defines the functional event categories used to validate and query occurrences.

using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Groups events by function, independently of their quality classification.</summary>
/// <remarks>
/// Occurrence identifies the specific action in the category. Quality events
/// carry an assessment entered live, during recording review, or by the system.
/// Measurement events describe changes to machine-reported speed or load/power.
/// Unknown is a sentinel and must not be accepted as a concrete category.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<EventCategory>))]
public enum EventCategory
{
    Unknown = 0,     // Unspecified category; not valid for a submitted event.
    Execution = 1,   // Program execution lifecycle, such as start, completion, or cancellation.
    MachineState = 2, // Changes to the normalized CNC operating state.
    Adjustment = 3,  // Changes to commanded spindle or feed settings, as percentages or adjusted values.
    Tool = 4,        // Changes to the tool used for machining.
    Alarm = 5,       // Activation or clearance of a controller alarm.
    Quality = 6,     // Quality classification changes made by a person or the system.
    Measurement = 7  // Changes to actual machine speeds or S/W load and power readings.
}
