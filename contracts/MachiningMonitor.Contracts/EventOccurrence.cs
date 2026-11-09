// Module: EventOccurrence.cs
// Defines the supported machining occurrences and their stable numeric identifiers.

using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>
/// Identifies the specific occurrence reported in a machining event, including
/// spindle and feed adjustments made while a program is running.
/// </summary>
/// <remarks>
/// Adjustment occurrences describe a change to a commanded setting, whether the
/// Driver supplies an override percentage, an adjusted value, or both. They do
/// not describe measured speed or feed. Measurement occurrences separately report
/// actual speed changes and changes to S Power or W Power. Unknown is a sentinel
/// and must not be accepted as a concrete occurrence by the receiving endpoint.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<EventOccurrence>))]
public enum EventOccurrence
{
    Unknown = 0,                      // Unspecified occurrence; not valid for a submitted event.
    ExecutionStarted = 1,             // A new program execution has started.
    ExecutionCompleted = 2,           // A program execution has ended normally.
    ExecutionAborted = 3,             // A program execution has been cancelled or terminated abnormally.
    MachineStateChanged = 4,          // The CNC has transitioned to another operating state.
    SpindleAdjusted = 5,              // The spindle override percentage or adjusted commanded rpm has changed.
    FeedAdjusted = 6,                 // The feed override percentage or adjusted commanded feed rate has changed.
    ToolChanged = 7,                  // The machining tool has changed; ContextId references the new context.
    AlarmRaised = 8,                  // A controller alarm has become active.
    AlarmCleared = 9,                 // A previously active controller alarm has been cleared.
    QualityClassificationChanged = 10, // The quality rating has changed through live input, review, or system assessment.
    ActualSpindleSpeedChanged = 11,   // The machine-reported actual spindle speed has changed, in rpm.
    ActualFeedRateChanged = 12,       // The machine-reported actual feed rate has changed, in mm/min.
    SPowerChanged = 13,               // The spindle load/power reading (S Power) has changed, in percent.
    WPowerChanged = 14                // The central axis or W channel load/power reading has changed, in percent.
}
