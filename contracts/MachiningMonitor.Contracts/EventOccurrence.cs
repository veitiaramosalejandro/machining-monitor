// Module: EventOccurrence.cs
// Defines the supported machining occurrences and their stable numeric identifiers.
using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>
/// Identifies the specific occurrence reported in a machining event, including
/// spindle and feed adjustments made while a program is running.
/// </summary>
/// <remarks>
/// Adjustment occurrences describe an instantaneous change to a commanded setting, whether the
/// Driver supplies an override percentage, an adjusted value, or both. They do
/// not describe measured speed or feed. Measurement occurrences separately report
/// actual speed changes and changes to S Power or W Power. Unknown is a sentinel
/// and must not be accepted as a concrete occurrence by the receiving endpoint.
/// ToolChange and ToolMeasurement mark the beginning of intervals; the next event
/// normally establishes the end of the preceding tool interval.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<EventOccurrence>))]
public enum EventOccurrence
{
    Unknown = 0, // Unspecified occurrence; not valid for a submitted event.
    ExecutionStarted = 1, // A new program execution interval has started; Value contains its initial MachiningContext.
    ExecutionCompleted = 2, // A program execution interval has ended normally.
    ExecutionAborted = 3, // A program execution interval has ended abnormally.
    SpindleAdjusted = 5, // Spindle override changed: Value is 0..150 percent; 100 means programmed speed.
    FeedAdjusted = 6, // Feed override changed: Value is 0..150 percent; 100 means programmed feed.
    ToolChange = 7, // A tool-change interval has started; Value contains the changed tool context fields.
    AlarmRaised = 8, // An alarm interval has started because a controller alarm became active.
    AlarmCleared = 9, // The active controller alarm interval has ended.
    QualityClassificationChanged = 10, // An instantaneous quality classification change has occurred.
    ActualSpindleSpeedChanged = 11, // An instantaneous change in reported spindle speed has occurred, in rpm.
    ActualFeedRateChanged = 12, // An instantaneous change in reported feed rate has occurred, in mm/min.
    SPowerChanged = 13, // An instantaneous change in spindle load/power has occurred, in percent.
    WPowerChanged = 14, // An instantaneous change in W-channel load/power has occurred, in percent.
    ToolUsageTimeChanged = 15, // An instantaneous change in accumulated tool usage time has occurred.
    ToolMeasurement = 16, // A tool-measurement interval has started for the active tool.
    MachineActivityChanged = 17, // The current physical machine activity has changed.
    MachineStateChanged = 18, // The normalized controller execution state has changed.
    ContextChanged = 19 // A partial context patch supplied by the Driver.
}
