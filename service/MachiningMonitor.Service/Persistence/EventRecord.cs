// Module: EventRecord.cs
// Stores complete event fields as SQL columns while common source metadata remains in Messages.

using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service.Persistence;

/// <summary>Stores all specific fields of the MachiningEvent contract as queryable SQL columns.</summary>
public sealed class EventRecord
{
    public Guid MessageId { get; set; }
    public Guid? ContextId { get; set; }
    public EventCategory Category { get; set; }
    public EventOccurrence Occurrence { get; set; }
    public QualityClassification? Classification { get; set; }
    public QualityClassification? PreviousClassification { get; set; }
    public QualityAssessmentSource? ClassificationSource { get; set; }
    public DateTimeOffset? ClassifiedAtUtc { get; set; }
    public string? ClassifiedBy { get; set; }
    public MachineState? PreviousState { get; set; }
    public MachineState? State { get; set; }
    public double? SpindleOverridePercent { get; set; }
    public double? PreviousSpindleOverridePercent { get; set; }
    public double? AdjustedSpindleRpm { get; set; }
    public double? PreviousAdjustedSpindleRpm { get; set; }
    public double? FeedOverridePercent { get; set; }
    public double? PreviousFeedOverridePercent { get; set; }
    public double? AdjustedFeedMmPerMin { get; set; }
    public double? PreviousAdjustedFeedMmPerMin { get; set; }
    public double? ActualSpindleRpm { get; set; }
    public double? PreviousActualSpindleRpm { get; set; }
    public double? ActualFeedMmPerMin { get; set; }
    public double? PreviousActualFeedMmPerMin { get; set; }
    public double? SPowerPercent { get; set; }
    public double? PreviousSPowerPercent { get; set; }
    public double? WPowerPercent { get; set; }
    public double? PreviousWPowerPercent { get; set; }
    public string? Code { get; set; }
    public string? Message { get; set; }

    /// <summary>Copies every contract-specific field into its SQL representation without modifying the source payload.</summary>
    public static EventRecord FromContract(MachiningEvent value) => new()
    {
        MessageId = value.EventId,
        ContextId = value.ContextId,
        Category = value.Category,
        Occurrence = value.Occurrence,
        Classification = value.Classification,
        PreviousClassification = value.PreviousClassification,
        ClassificationSource = value.ClassificationSource,
        ClassifiedAtUtc = value.ClassifiedAtUtc,
        ClassifiedBy = value.ClassifiedBy,
        PreviousState = value.PreviousState,
        State = value.State,
        SpindleOverridePercent = value.SpindleOverridePercent,
        PreviousSpindleOverridePercent = value.PreviousSpindleOverridePercent,
        AdjustedSpindleRpm = value.AdjustedSpindleRpm,
        PreviousAdjustedSpindleRpm = value.PreviousAdjustedSpindleRpm,
        FeedOverridePercent = value.FeedOverridePercent,
        PreviousFeedOverridePercent = value.PreviousFeedOverridePercent,
        AdjustedFeedMmPerMin = value.AdjustedFeedMmPerMin,
        PreviousAdjustedFeedMmPerMin = value.PreviousAdjustedFeedMmPerMin,
        ActualSpindleRpm = value.ActualSpindleRpm,
        PreviousActualSpindleRpm = value.PreviousActualSpindleRpm,
        ActualFeedMmPerMin = value.ActualFeedMmPerMin,
        PreviousActualFeedMmPerMin = value.PreviousActualFeedMmPerMin,
        SPowerPercent = value.SPowerPercent,
        PreviousSPowerPercent = value.PreviousSPowerPercent,
        WPowerPercent = value.WPowerPercent,
        PreviousWPowerPercent = value.PreviousWPowerPercent,
        Code = value.Code,
        Message = value.Message
    };
}
