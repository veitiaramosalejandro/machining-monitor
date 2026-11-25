// Module: EventRecord.cs
// Stores complete event fields as SQL columns while common source metadata remains in Messages.
using MachiningMonitor.Contracts;
using System.Text.Json;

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
    public MachineActivity? Activity { get; set; }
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
    public static EventRecord FromContract(MachiningEvent value)
    {
        double? Number(string name)
        {
            if (value.Value is not { } v) return null;
            if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty(name, out var p) && p.TryGetDouble(out var n)) return n;
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out var scalar)) return null;
            // Scalar atomic values populate only the column belonging to their occurrence.
            var field = value.Occurrence switch
            {
                EventOccurrence.FeedAdjusted => "feedOverridePercent",
                EventOccurrence.SpindleAdjusted => "spindleOverridePercent",
                EventOccurrence.ActualFeedRateChanged => "actualFeedMmPerMin",
                EventOccurrence.ActualSpindleSpeedChanged => "actualSpindleRpm",
                EventOccurrence.SPowerChanged => "sPowerPercent",
                EventOccurrence.WPowerChanged => "wPowerPercent",
                EventOccurrence.QualityClassificationChanged => "classification",
                _ => ""
            };
            return name == field ? scalar : null;
        }
        string? Text(string name) => value.Value is { } v && v.ValueKind == JsonValueKind.Object && v.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        var category = value.Occurrence switch
        {
            EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted => EventCategory.Execution,
            EventOccurrence.SpindleAdjusted or EventOccurrence.FeedAdjusted => EventCategory.Adjustment,
            EventOccurrence.ToolChange or EventOccurrence.ToolUsageTimeChanged or EventOccurrence.ToolMeasurement => EventCategory.Tool,
            EventOccurrence.MachineActivityChanged => EventCategory.MachineState,
            EventOccurrence.MachineStateChanged => EventCategory.MachineState,
            EventOccurrence.AlarmRaised or EventOccurrence.AlarmCleared => EventCategory.Alarm,
            EventOccurrence.QualityClassificationChanged => EventCategory.Quality,
            EventOccurrence.ActualSpindleSpeedChanged or EventOccurrence.ActualFeedRateChanged or EventOccurrence.SPowerChanged or EventOccurrence.WPowerChanged => EventCategory.Measurement,
            _ => EventCategory.Unknown
        };
        var classification = Number("classification");
        var classificationValue = classification is { } c && Enum.IsDefined(typeof(QualityClassification), (int)c) ? (QualityClassification?)(int)c : null;
        var code = Text("code");
        MachineState? state = null;
        MachineActivity? activity = null;
        if (value.Occurrence == EventOccurrence.MachineStateChanged && ContextProjection.TryEnum<MachineState>(value.Value, out var parsedState)) state = parsedState;
        if (value.Occurrence == EventOccurrence.MachineActivityChanged && ContextProjection.TryEnum<MachineActivity>(value.Value, out var parsedActivity)) activity = parsedActivity;
        if (value.Occurrence == EventOccurrence.QualityClassificationChanged && ContextProjection.TryEnum<QualityClassification>(value.Value, out var parsedQuality)) classificationValue = parsedQuality;
        return new()
    {
        MessageId = value.EventId,
        ContextId = value.ContextId,
        Category = category,
        Occurrence = value.Occurrence,
        Classification = classificationValue,
        State = state,
        Activity = activity,
        SpindleOverridePercent = Number("spindleOverridePercent"),
        AdjustedSpindleRpm = Number("adjustedSpindleRpm"),
        FeedOverridePercent = Number("feedOverridePercent"),
        AdjustedFeedMmPerMin = Number("adjustedFeedMmPerMin"),
        ActualSpindleRpm = Number("actualSpindleRpm"),
        ActualFeedMmPerMin = Number("actualFeedMmPerMin"),
        SPowerPercent = Number("sPowerPercent"),
        WPowerPercent = Number("wPowerPercent"),
        Code = code,
        Message = value.Notes
    };
    }
}
