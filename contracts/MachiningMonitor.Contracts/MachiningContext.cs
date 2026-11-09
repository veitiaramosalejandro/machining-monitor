// Module: MachiningContext.cs
// Defines the complete CNC context snapshot exchanged between the Driver and the ingestion service.

namespace MachiningMonitor.Contracts;

/// <summary>
/// Describes a complete machining context snapshot, including the program,
/// workpiece, tool, commanded parameters, and available machine measurements.
/// </summary>
/// <remarks>
/// Send on connection and context changes. OccurredAtUtc marks when the snapshot
/// became valid; null means unknown, not an unchanged value. Measurement changes
/// can be sent as events. Preserve ContextId and payload when retrying.
/// </remarks>
public sealed class MachiningContext
{
    public int SchemaVersion { get; init; } = 6;
    public required Guid ContextId { get; init; }
    public required string MachineId { get; init; }
    public required Guid DriverSessionId { get; init; }
    public required long Sequence { get; init; }
    public required DateTimeOffset OccurredAtUtc { get; init; }
    public string? ExecutionId { get; init; }

    public string? ProgramName { get; init; }
    public string? ProgramPath { get; init; }
    public string? MachineName { get; init; }
    public string? Operator { get; init; }
    public string? Work { get; init; }
    public string? Part { get; init; }
    public WorkpieceMaterial? PartMaterial { get; init; }

    /// <summary>The exact material grade or original workpiece material designation, when available.</summary>
    public string? PartMaterialDesignation { get; init; }
    public string? Operation { get; init; }

    /// <summary>The machining strategy associated with this context, such as roughing or finishing.</summary>
    public string? Strategy { get; init; }
    public string? Tool { get; init; }
    public ToolType? ToolType { get; init; }
    public string? ToolTypeDesignation { get; init; }
    public ToolMaterial? ToolMaterial { get; init; }

    /// <summary>The cutting material grade or original designation, not the tool coating.</summary>
    public string? ToolMaterialDesignation { get; init; }
    public double? ToolHeightMm { get; init; }
    public double? ToolDiameterMm { get; init; }

    /// <summary>The tool cutting corner radius, in millimetres; null when unknown.</summary>
    public double? ToolCornerRadiusMm { get; init; }

    /// <summary>The number of cutting teeth, flutes, or knives on the tool; null when unknown.</summary>
    public int? ToolTeethCount { get; init; }

    /// <summary>The remaining tool use/life percentage, from 0 to 100; null when unknown.</summary>
    public double? ToolRemainingUsePercent { get; init; }

    /// <summary>The accumulated tool usage at program start, in minutes; not elapsed time since recording started.</summary>
    public double? ToolUsageTimeAtProgramStartMinutes { get; init; }

    /// <summary>The XY stock allowance, in millimetres; null when unknown.</summary>
    public double? StockXYMm { get; init; }

    /// <summary>The Z stock allowance, in millimetres; null when unknown.</summary>
    public double? StockZMm { get; init; }

    /// <summary>The XY machining increment, in millimetres; null when unknown.</summary>
    public double? IncrementXYMm { get; init; }

    /// <summary>The Z machining increment, in millimetres; null when unknown.</summary>
    public double? IncrementZMm { get; init; }
    public double? ProgrammedSpindleRpm { get; init; }
    public double? SpindleOverridePercent { get; init; }

    /// <summary>The commanded spindle speed after adjustment, in rpm; not measured speed.</summary>
    public double? AdjustedSpindleRpm { get; init; }
    public double? ProgrammedFeedMmPerMin { get; init; }
    public double? FeedOverridePercent { get; init; }

    /// <summary>The commanded feed rate after adjustment, in mm/min; not measured feed.</summary>
    public double? AdjustedFeedMmPerMin { get; init; }

    /// <summary>The machine-reported actual spindle speed at the snapshot time, in rpm.</summary>
    public double? ActualSpindleRpm { get; init; }

    /// <summary>The machine-reported actual feed rate at the snapshot time, in mm/min.</summary>
    public double? ActualFeedMmPerMin { get; init; }

    /// <summary>The spindle load/power signal (S Power), as a controller-reported percentage.</summary>
    public double? SPowerPercent { get; init; }

    /// <summary>The central axis or W channel load/power signal (W Power), as a controller-reported percentage.</summary>
    public double? WPowerPercent { get; init; }
    public string? Notes { get; init; }
}
