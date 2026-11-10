// Module: ContractValidator.cs
// Validates common envelope fields and the conditional payload requirements of each context and occurrence.
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service;

/// <summary>Validates common contract fields and conditional occurrence payloads before durable acceptance.</summary>
public static class ContractValidator
{
    /// <summary>Returns field-specific errors for invalid context or event data; an empty result permits durable acceptance.</summary>
    public static Dictionary<string, string[]> Validate(object message)
    {
        var errors = new Dictionary<string, string[]>();
        // Records the validation message associated with a contract field.
        // Summary: Adds a field-specific contract validation error without stopping checks for the remaining fields.
        void Error(string field, string text) => errors[field] = [text];
        var type = message.GetType();
        // Reads a common envelope property shared by both supported contract classes.
        // Summary: Reads the named typed contract property for the shared context/event validation rules.
        T Read<T>(string field) => (T)type.GetProperty(field)!.GetValue(message)!;
        var version = Read<int>("SchemaVersion");
        var machine = Read<Guid>("MachineId");
        if (version != 6)
            Error("SchemaVersion", "Only schema version 6 is supported.");
        if (machine == Guid.Empty)
            Error("MachineId", "A non-empty machine GUID is required.");
        if (Read<Guid>("DriverSessionId") == Guid.Empty)
            Error("DriverSessionId", "A non-empty session identifier is required.");
        if (Read<long>("Sequence") <= 0)
            Error("Sequence", "Sequence must be positive.");
        if (Read<DateTimeOffset>("OccurredAtUtc")is var time && (time == default || time.Offset != TimeSpan.Zero))
            Error("OccurredAtUtc", "A non-default UTC timestamp with zero offset is required.");
        if (type.GetProperty("ExecutionId")!.GetValue(message)is string execution && (string.IsNullOrWhiteSpace(execution) || execution.Length > 256))
            Error("ExecutionId", "Execution identifiers must contain 1 to 256 characters when supplied.");
        foreach (var property in type.GetProperties())
        {
            var value = property.GetValue(message);
            if (value is double number && !double.IsFinite(number))
                Error(property.Name, "Numeric values must be finite.");
            if (value is Enum enumeration && !Enum.IsDefined(enumeration.GetType(), enumeration))
                Error(property.Name, "Undefined enumeration value.");
            if (value is string text && text.Length > 8192)
                Error(property.Name, "Text must not exceed 8192 characters.");
        }

        if (message is MachiningContext context)
        {
            if (context.ToolTeethCount is <= 0)
                Error("ToolTeethCount", "The number of cutting teeth, flutes, or knives must be positive when supplied.");
            foreach (var field in new[]
            {
                nameof(context.ToolHeightMm),
                nameof(context.ToolDiameterMm),
                nameof(context.ToolCornerRadiusMm),
                nameof(context.ToolRemainingUsePercent),
                nameof(context.ToolUsageTimeAtProgramStartMinutes),
                nameof(context.StockXYMm),
                nameof(context.StockZMm),
                nameof(context.IncrementXYMm),
                nameof(context.IncrementZMm),
                nameof(context.ProgrammedSpindleRpm),
                nameof(context.SpindleOverridePercent),
                nameof(context.AdjustedSpindleRpm),
                nameof(context.ProgrammedFeedMmPerMin),
                nameof(context.FeedOverridePercent),
                nameof(context.AdjustedFeedMmPerMin)
            }

            )
            {
                if (type.GetProperty(field)!.GetValue(context)is double value && value < 0)
                    Error(field, "The context value must be non-negative when supplied.");
            }

            if (context.ToolRemainingUsePercent is> 100)
                Error("ToolRemainingUsePercent", "Remaining tool use must be between 0 and 100 percent.");
            if (context.ContextId == Guid.Empty)
                Error("ContextId", "A non-empty context identifier is required.");
            if (context.PartMaterial == WorkpieceMaterial.Other && string.IsNullOrWhiteSpace(context.PartMaterialDesignation))
                Error("PartMaterialDesignation", "A designation is required for Other material.");
            if (context.ToolType == ToolType.Other && string.IsNullOrWhiteSpace(context.ToolTypeDesignation))
                Error("ToolTypeDesignation", "A designation is required for Other tool type.");
            if (context.ToolMaterial == ToolMaterial.Other && string.IsNullOrWhiteSpace(context.ToolMaterialDesignation))
                Error("ToolMaterialDesignation", "A designation is required for Other cutting material.");
            return errors;
        }

        var item = (MachiningEvent)message;
        if (item.EventId == Guid.Empty)
            Error("EventId", "A non-empty event identifier is required.");
        if (item.ContextId == Guid.Empty)
            Error("ContextId", "Use null or a non-empty context identifier.");
        var expected = item.Occurrence switch
        {
            EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted => EventCategory.Execution,
            EventOccurrence.MachineStateChanged => EventCategory.MachineState,
            EventOccurrence.SpindleAdjusted or EventOccurrence.FeedAdjusted => EventCategory.Adjustment,
            EventOccurrence.ToolChanged => EventCategory.Tool,
            EventOccurrence.AlarmRaised or EventOccurrence.AlarmCleared => EventCategory.Alarm,
            EventOccurrence.QualityClassificationChanged => EventCategory.Quality,
            EventOccurrence.ActualSpindleSpeedChanged or EventOccurrence.ActualFeedRateChanged or EventOccurrence.SPowerChanged or EventOccurrence.WPowerChanged => EventCategory.Measurement,
            _ => EventCategory.Unknown
        };
        if (expected == EventCategory.Unknown || item.Category != expected)
            Error("Category", "Category and Occurrence must form a supported combination.");
        if (expected is EventCategory.Execution or EventCategory.Quality && string.IsNullOrWhiteSpace(item.ExecutionId))
            Error("ExecutionId", "ExecutionId is required for execution and quality events.");
        if (expected == EventCategory.MachineState && item.State is null)
            Error("State", "The new machine state is required.");
        if (expected != EventCategory.MachineState && (item.State is not null || item.PreviousState is not null))
            Error("State", "State fields apply only to a machine state change.");
        if (item.Occurrence == EventOccurrence.ToolChanged && item.ContextId is null)
            Error("ContextId", "The new context identifier is required.");
        if (expected == EventCategory.Alarm && string.IsNullOrWhiteSpace(item.Code))
            Error("Code", "An alarm code is required.");
        if (item.Code is not null && expected is not (EventCategory.Alarm or EventCategory.Execution))
            Error("Code", "Code applies only to alarm or execution events.");
        var spindleAdjustment = item.SpindleOverridePercent is not null || item.AdjustedSpindleRpm is not null;
        var feedAdjustment = item.FeedOverridePercent is not null || item.AdjustedFeedMmPerMin is not null;
        if (item.Occurrence == EventOccurrence.SpindleAdjusted && !spindleAdjustment)
            Error("AdjustedSpindleRpm", "Provide a spindle override percentage, an adjusted rpm value, or both.");
        if (item.Occurrence == EventOccurrence.FeedAdjusted && !feedAdjustment)
            Error("AdjustedFeedMmPerMin", "Provide a feed override percentage, an adjusted feed value, or both.");
        if (item.Occurrence != EventOccurrence.SpindleAdjusted && (spindleAdjustment || item.PreviousSpindleOverridePercent is not null || item.PreviousAdjustedSpindleRpm is not null))
            Error("SpindleOverridePercent", "Spindle adjustment fields require SpindleAdjusted.");
        if (item.Occurrence != EventOccurrence.FeedAdjusted && (feedAdjustment || item.PreviousFeedOverridePercent is not null || item.PreviousAdjustedFeedMmPerMin is not null))
            Error("FeedOverridePercent", "Feed adjustment fields require FeedAdjusted.");
        // Requires the current reading for its occurrence and prevents unrelated previous readings.
        // Summary: Checks whether a measurement occurrence contains the required current and previous values.
        void Measurement(EventOccurrence occurrence, double? current, double? previous, string field)
        {
            if (item.Occurrence == occurrence && current is null)
                Error(field, "The new measured value is required.");
            if (item.Occurrence != occurrence && previous is not null)
                Error("Previous" + field, "Previous readings apply only to the matching measurement change.");
        }

        Measurement(EventOccurrence.ActualSpindleSpeedChanged, item.ActualSpindleRpm, item.PreviousActualSpindleRpm, "ActualSpindleRpm");
        Measurement(EventOccurrence.ActualFeedRateChanged, item.ActualFeedMmPerMin, item.PreviousActualFeedMmPerMin, "ActualFeedMmPerMin");
        Measurement(EventOccurrence.SPowerChanged, item.SPowerPercent, item.PreviousSPowerPercent, "SPowerPercent");
        Measurement(EventOccurrence.WPowerChanged, item.WPowerPercent, item.PreviousWPowerPercent, "WPowerPercent");
        if (expected == EventCategory.Quality)
        {
            if (item.Classification is null)
                Error("Classification", "The new quality classification is required.");
            if (item.ClassificationSource is null or QualityAssessmentSource.Unknown)
                Error("ClassificationSource", "A known assessment source is required.");
            if (item.ClassifiedAtUtc is null || item.ClassifiedAtUtc == default(DateTimeOffset) || item.ClassifiedAtUtc.Value.Offset != TimeSpan.Zero)
                Error("ClassifiedAtUtc", "A non-default UTC assessment timestamp is required.");
            if (item.Classification is not null && item.PreviousClassification == item.Classification)
                Error("PreviousClassification", "The new classification must differ from the known previous classification.");
        }
        else if (item.Classification is not null || item.PreviousClassification is not null || item.ClassificationSource is not null || item.ClassifiedAtUtc is not null || item.ClassifiedBy is not null)
            Error("Classification", "Assessment fields require QualityClassificationChanged.");
        return errors;
    }
}
