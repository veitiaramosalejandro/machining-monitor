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
    public int SchemaVersion { get; init; } = 6;
    public required Guid EventId { get; init; }
    public required string MachineId { get; init; }
    public required Guid DriverSessionId { get; init; }
    public required long Sequence { get; init; }
    public required DateTimeOffset OccurredAtUtc { get; init; }
    public string? ExecutionId { get; init; }
    public Guid? ContextId { get; init; }
    public required EventCategory Category { get; init; }
    public required EventOccurrence Occurrence { get; init; }

    /// <summary>The quality rating supplied by a person or the system; null when not applicable.</summary>
    public QualityClassification? Classification { get; init; }

    /// <summary>The previous quality rating, when known; null does not mean Unclassified.</summary>
    public QualityClassification? PreviousClassification { get; init; }
    public QualityAssessmentSource? ClassificationSource { get; init; }

    /// <summary>When the assessment was made, in UTC; not the assessed instant.</summary>
    public DateTimeOffset? ClassifiedAtUtc { get; init; }

    /// <summary>The operator, reviewer, or system component identifier, when available.</summary>
    public string? ClassifiedBy { get; init; }
    public MachineState? PreviousState { get; init; }
    public MachineState? State { get; init; }

    /// <summary>The new spindle override percentage; 100 means 100%.</summary>
    public double? SpindleOverridePercent { get; init; }
    public double? PreviousSpindleOverridePercent { get; init; }

    /// <summary>The new commanded spindle speed after adjustment, in rpm; not measured speed.</summary>
    public double? AdjustedSpindleRpm { get; init; }
    public double? PreviousAdjustedSpindleRpm { get; init; }

    /// <summary>The new feed override percentage; 100 means 100%.</summary>
    public double? FeedOverridePercent { get; init; }
    public double? PreviousFeedOverridePercent { get; init; }

    /// <summary>The new commanded feed rate after adjustment, in mm/min; not measured feed.</summary>
    public double? AdjustedFeedMmPerMin { get; init; }
    public double? PreviousAdjustedFeedMmPerMin { get; init; }

    /// <summary>The machine-reported actual spindle speed, in rpm; not a commanded value.</summary>
    public double? ActualSpindleRpm { get; init; }
    public double? PreviousActualSpindleRpm { get; init; }

    /// <summary>The machine-reported actual feed rate, in mm/min; not a commanded value.</summary>
    public double? ActualFeedMmPerMin { get; init; }
    public double? PreviousActualFeedMmPerMin { get; init; }

    /// <summary>The spindle load/power signal (S Power), as a controller-reported percentage.</summary>
    public double? SPowerPercent { get; init; }
    public double? PreviousSPowerPercent { get; init; }

    /// <summary>The central axis or W channel load/power signal (W Power), as a controller-reported percentage.</summary>
    public double? WPowerPercent { get; init; }
    public double? PreviousWPowerPercent { get; init; }
    public string? Code { get; init; }
    public string? Message { get; init; }
}
