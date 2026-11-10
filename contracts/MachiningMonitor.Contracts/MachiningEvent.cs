// Module: MachiningEvent.cs
// Defines the typed occurrence payload, including measurements, adjustments, state, and quality changes.

namespace MachiningMonitor.Contracts;

/// <summary>
/// Describes a machining occurrence: execution, state, adjustment, measurement,
/// alarm, tool change, or a quality classification change made by a person or the system.
/// </summary>
/// <remarks>
/// Category and Occurrence determine the applicable fields. OccurredAtUtc marks
/// the source or assessed instant; ClassifiedAtUtc marks when an assessment was
/// made. Keep those times distinct and preserve EventId and payload when retrying.
/// </remarks>
public sealed class MachiningEvent
{
    /// <summary>Transport schema identifier expected by the ingestion API. Preserve it when retrying the same message.</summary>
    public int SchemaVersion { get; init; } = 6;

    /// <summary>Unique identifier of this occurrence. Generate once and preserve the exact payload, sequence and timestamp when retrying.</summary>
    public required Guid EventId { get; init; }

    /// <summary>Permanent, non-empty machine GUID. It may be the GUID used to identify the machine resource in SolidSET. Reuse across programs, Driver sessions and machine renames; never derive it from MachineName.</summary>
    public required Guid MachineId { get; init; }

    /// <summary>Non-empty identifier of the Driver session. Reuse during that session; do not create a new session for each event.</summary>
    public required Guid DriverSessionId { get; init; }

    /// <summary>Positive, monotonically increasing message number within the machine/Driver session, shared by contexts and events. Preserve it on retries.</summary>
    public required long Sequence { get; init; }

    /// <summary>Actual time when the snapshot became valid or the event occurred, with zero UTC offset. Do not replace it with the retry time.</summary>
    public required DateTimeOffset OccurredAtUtc { get; init; }

    /// <summary>Identifier shared by all messages of one program execution. Required for execution and quality events; null when no execution applies.</summary>
    public string? ExecutionId { get; init; }

    /// <summary>Reference to the complete context snapshot associated with this event. Null when unknown; required for ToolChanged. Never use an empty GUID.</summary>
    public Guid? ContextId { get; init; }

    /// <summary>Functional group of the event. Must match Occurrence; Unknown is not valid for a submitted event.</summary>
    public required EventCategory Category { get; init; }

    /// <summary>Specific occurrence being reported. Determines the required/applicable payload fields; Unknown is not valid.</summary>
    public required EventOccurrence Occurrence { get; init; }

    /// <summary>The quality rating supplied by a person or the system; null when not applicable.</summary>
    public QualityClassification? Classification { get; init; }

    /// <summary>The previous quality rating, when known; null does not mean Unclassified.</summary>
    public QualityClassification? PreviousClassification { get; init; }

    /// <summary>Origin of the quality assessment. Required and non-Unknown for quality events; null for other events.</summary>
    public QualityAssessmentSource? ClassificationSource { get; init; }

    /// <summary>When the assessment was made, in UTC; not the assessed instant.</summary>
    public DateTimeOffset? ClassifiedAtUtc { get; init; }

    /// <summary>The operator, reviewer, or system component identifier, when available.</summary>
    public string? ClassifiedBy { get; init; }

    /// <summary>Previously known CNC state for MachineStateChanged; null when unknown or not applicable.</summary>
    public MachineState? PreviousState { get; init; }

    /// <summary>New CNC state, required for MachineStateChanged; null for other event categories.</summary>
    public MachineState? State { get; init; }

    /// <summary>The new spindle override percentage; 100 means 100%.</summary>
    public double? SpindleOverridePercent { get; init; }

    /// <summary>Previous spindle override percentage before SpindleAdjusted; 100 means 100 percent; null when unknown/not applicable.</summary>
    public double? PreviousSpindleOverridePercent { get; init; }

    /// <summary>The new commanded spindle speed after adjustment, in rpm; not measured speed.</summary>
    public double? AdjustedSpindleRpm { get; init; }

    /// <summary>Previous commanded spindle speed after override, in rpm, before SpindleAdjusted; null when unknown/not applicable.</summary>
    public double? PreviousAdjustedSpindleRpm { get; init; }

    /// <summary>The new feed override percentage; 100 means 100%.</summary>
    public double? FeedOverridePercent { get; init; }

    /// <summary>Previous feed override percentage before FeedAdjusted; 100 means 100 percent; null when unknown/not applicable.</summary>
    public double? PreviousFeedOverridePercent { get; init; }

    /// <summary>The new commanded feed rate after adjustment, in mm/min; not measured feed.</summary>
    public double? AdjustedFeedMmPerMin { get; init; }

    /// <summary>Previous commanded feed after override, in millimetres per minute, before FeedAdjusted; null when unknown/not applicable.</summary>
    public double? PreviousAdjustedFeedMmPerMin { get; init; }

    /// <summary>The machine-reported actual spindle speed, in rpm; not a commanded value.</summary>
    public double? ActualSpindleRpm { get; init; }

    /// <summary>Previous measured spindle speed in rpm before ActualSpindleSpeedChanged; null when unknown/not applicable.</summary>
    public double? PreviousActualSpindleRpm { get; init; }

    /// <summary>The machine-reported actual feed rate, in mm/min; not a commanded value.</summary>
    public double? ActualFeedMmPerMin { get; init; }

    /// <summary>Previous measured feed in millimetres per minute before ActualFeedRateChanged; null when unknown/not applicable.</summary>
    public double? PreviousActualFeedMmPerMin { get; init; }

    /// <summary>The spindle load/power signal (S Power), as a controller-reported percentage.</summary>
    public double? SPowerPercent { get; init; }

    /// <summary>Previous controller-reported S Power percentage before SPowerChanged; null when unknown/not applicable. Do not clamp controller readings to 100.</summary>
    public double? PreviousSPowerPercent { get; init; }

    /// <summary>The central axis or W channel load/power signal (W Power), as a controller-reported percentage.</summary>
    public double? WPowerPercent { get; init; }

    /// <summary>Previous controller-reported W Power percentage before WPowerChanged; null when unknown/not applicable. Do not clamp controller readings to 100.</summary>
    public double? PreviousWPowerPercent { get; init; }

    /// <summary>Controller alarm code, required for AlarmRaised/AlarmCleared; may also annotate execution events. Null when absent; not applicable to other categories.</summary>
    public string? Code { get; init; }

    /// <summary>Optional human-readable event description; null when absent. Use Category/Occurrence for logic, not this text. Do not include secrets.</summary>
    public string? Message { get; init; }
}
