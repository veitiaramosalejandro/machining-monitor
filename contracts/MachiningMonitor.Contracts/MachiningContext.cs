// Module: MachiningContext.cs
// Defines the complete CNC context snapshot exchanged between the Driver and the ingestion service.
namespace MachiningMonitor.Contracts;

/// <summary>
/// Describes a complete machining context snapshot, including the program,
/// workpiece, tool, commanded parameters, and available machine measurements.
/// </summary>
/// <remarks>
/// Place the initial snapshot in ExecutionStarted.Value. The service derives later
/// snapshots from events; use ContextChanged.Value for fields without a dedicated
/// occurrence. OccurredAtUtc marks when the snapshot became valid. Preserve the
/// initial payload when retrying the event. Enum properties default to their zero
/// member; explicit null remains readable for compatibility with older snapshots.
/// ExecutionCompleted/ExecutionAborted.Value is null. Separate atomic status events
/// move the existing Service context to Idle without replacing its machining values.
/// </remarks>
public sealed class MachiningContext
{

    // Transport and snapshot identity

    /// <summary>Transport schema identifier expected by the ingestion API. Preserve it when retrying the same message.</summary>
    public int SchemaVersion { get; set; } = 6;

    /// <summary>Propagates simulation mode through the high-level recording API; zero is production.</summary>
    public int Simulation { get; set; } = 0;

    /// <summary>Unique identifier of this complete context snapshot. Generate once and preserve it when retrying; events reference this snapshot.</summary>
    public required Guid ContextId { get; set; }

    /// <summary>Non-empty identifier of the Driver session. Reuse during that session; do not create a new session for each event.</summary>
    public required Guid DriverSessionId { get; set; }

    /// <summary>Sequence of the event carrying this snapshot, including execution start/end. Preserve it on retries.</summary>
    public long Sequence { get; set; }

    /// <summary>Actual time when the snapshot became valid or the event occurred, with zero UTC offset. Do not replace it with the retry time.</summary>
    public required DateTimeOffset OccurredAtUtc { get; set; }

    // Machine identity and current status

    /// <summary>Permanent, non-empty machine GUID. It may be the GUID used to identify the machine resource in SolidSET. Reuse across programs, Driver sessions and machine renames; never derive it from MachineName.</summary>
    public required Guid MachineId { get; set; }

    /// <summary>Human-readable machine name at this snapshot; null when unknown. The name may change while the permanent MachineId remains unchanged.</summary>
    public string? MachineName { get; set; }

    /// <summary>The normalized controller operating state at the snapshot time; defaults to Unknown (0). Legacy null remains readable.</summary>
    public MachineState? MachineState { get; set; } = (MachineState)0;

    /// <summary>The physical activity at the snapshot time; defaults to Unknown (0), independently of controller state. Legacy null remains readable.</summary>
    public MachineActivity? MachineActivity { get; set; } = (MachineActivity)0;

    // Workpiece and machining operation

    /// <summary>Work order or job associated with the program; null when unknown.</summary>
    public string? Work { get; set; }

    /// <summary>Workpiece reference or part number; null when unknown.</summary>
    public string? Part { get; set; }

    /// <summary>Normalized workpiece material category; defaults to Unknown (0). Legacy null remains readable. Other requires PartMaterialDesignation.</summary>
    public WorkpieceMaterial? PartMaterial { get; set; } = (WorkpieceMaterial)0;

    /// <summary>The exact material grade or original workpiece material designation, when available.</summary>
    public string? PartMaterialDesignation { get; set; }

    /// <summary>Operation name or description supplied by the CNC/Driver; null when unknown.</summary>
    public string? Operation { get; set; }

    /// <summary>The machining strategy associated with this context, such as roughing or finishing.</summary>
    public MachiningStrategy? Strategy { get; set; } = (MachiningStrategy)0;

    // Program execution and operator

    /// <summary>Identifier shared by all messages of one program execution. Required for execution and quality events; null when no execution applies.</summary>
    public string? ExecutionId { get; set; }

    /// <summary>Actual CNC program name at this snapshot; null when unknown. This is a display/context value, not the execution identity.</summary>
    public string? ProgramName { get; set; }

    /// <summary>Actual CNC program path, if available; null when unknown. The service does not execute or read this path.</summary>
    public string? ProgramPath { get; set; }

    /// <summary>Operator identifier or name reported by the Driver; null when unknown.</summary>
    public string? Operator { get; set; }

    // Tool identity and material

    /// <summary>Actual tool reference or number, such as T01; null when unknown. This is not ToolType.</summary>
    public string? Tool { get; set; }

    /// <summary>Normalized tool geometry/type; defaults to Unknown (0). Legacy null remains readable. Other requires ToolTypeDesignation.</summary>
    public ToolType? ToolType { get; set; } = (ToolType)0;

    /// <summary>Original or more specific tool type designation; null when unknown; required when ToolType is Other.</summary>
    public string? ToolTypeDesignation { get; set; }

    /// <summary>Normalized cutting-tool material; defaults to Unknown (0). Legacy null remains readable. Other requires ToolMaterialDesignation.</summary>
    public ToolMaterial? ToolMaterial { get; set; } = (ToolMaterial)0;

    /// <summary>The cutting material grade or original designation, not the tool coating.</summary>
    public string? ToolMaterialDesignation { get; set; }

    // Tool geometry

    /// <summary>Tool height or length reported by the Driver, in millimetres; non-negative when supplied, null when unknown.</summary>
    public double? ToolHeightMm { get; set; } = 0;

    /// <summary>Tool diameter in millimetres; non-negative when supplied, null when unknown.</summary>
    public double? ToolDiameterMm { get; set; } = 0;

    /// <summary>The tool cutting corner radius, in millimetres; null when unknown.</summary>
    public double? ToolCornerRadiusMm { get; set; } = 0;

    /// <summary>The number of cutting teeth, flutes, or knives on the tool; null when unknown.</summary>
    public int? ToolTeethCount { get; set; } = 0;

    // Tool usage and remaining life

    /// <summary>The accumulated tool usage at program start, in minutes; not elapsed time since recording started.</summary>
    public double? ToolUsageTimeAtProgramStartMinutes { get; set; } = 0;

    /// <summary>The current accumulated tool usage time, in minutes; null when unknown. Unlike ToolUsageTimeAtProgramStartMinutes, this value can change during execution.</summary>
    public double? ToolUsageTimeMinutes { get; set; } = 0;

    /// <summary>The remaining tool use/life percentage, from 0 to 100; null when unknown.</summary>0
    public double? ToolRemainingUsePercent { get; set; } = 100;

    // Spindle speed

    /// <summary>Programmed spindle speed before override, in revolutions per minute; non-negative when supplied, null when unknown.</summary>
    public double? ProgrammedSpindleRpm { get; set; } = 0;

    /// <summary>Spindle override percentage; 100 means 100 percent. In an event, applies to SpindleAdjusted; null when unknown/not applicable.</summary>
    public double? SpindleOverridePercent { get; set; } = 100;

    // The commanded spindle speed after adjustment, in rpm; not measured speed.
    // Temporarily suspended; uncomment this property and its marked producers to restore it.
    // public double? AdjustedSpindleRpm { get; set; }

    /// <summary>The machine-reported actual spindle speed at the snapshot time, in rpm.</summary>
    public double? ActualSpindleRpm { get; set; } = 0;

    // Feed rate

    /// <summary>Programmed feed rate before override, in millimetres per minute; non-negative when supplied, null when unknown.</summary>
    public double? ProgrammedFeedMmPerMin { get; set; } = 0;

    /// <summary>Feed override percentage; 100 means 100 percent. In an event, applies to FeedAdjusted; null when unknown/not applicable.</summary>
    public double? FeedOverridePercent { get; set; } = 100;

    // The commanded feed rate after adjustment, in mm/min; not measured feed.
    // Temporarily suspended; uncomment this property and its marked producers to restore it.
    // public double? AdjustedFeedMmPerMin { get; set; }

    /// <summary>The machine-reported actual feed rate at the snapshot time, in mm/min.</summary>
    public double? ActualFeedMmPerMin { get; set; } = 0;

    // Stock allowances and machining increments

    /// <summary>The XY stock allowance, in millimetres; null when unknown.</summary>
    public double? StockXYMm { get; set; } = 0;

    /// <summary>The Z stock allowance, in millimetres; null when unknown.</summary>
    public double? StockZMm { get; set; } = 0;

    /// <summary>The XY machining increment, in millimetres; null when unknown.</summary>
    public double? IncrementXYMm { get; set; } = 0;

    /// <summary>The Z machining increment, in millimetres; null when unknown.</summary>
    public double? IncrementZMm { get; set; } = 0;

    // Power and load signals

    /// <summary>The spindle load/power signal (S Power), as a controller-reported percentage.</summary>
    public double? SPowerPercent { get; set; } = 0;

    /// <summary>The central axis or W channel load/power signal (W Power), as a controller-reported percentage.</summary>
    public double? WPowerPercent { get; set; } = 0;

    // Quality and notes

    /// <summary>The machining quality assessment; defaults to Unclassified (0). Legacy null remains readable.</summary>
    public QualityClassification? QualityClassification { get; set; } = (QualityClassification)0;

    /// <summary>Additional Driver context notes; null when absent. Do not include API keys, passwords or other secrets.</summary>
    public string? Notes { get; set; }
}
