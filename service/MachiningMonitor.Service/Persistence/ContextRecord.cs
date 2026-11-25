// Module: ContextRecord.cs
// Stores complete context fields as SQL columns while common source metadata remains in Messages.
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service.Persistence;

/// <summary>Stores all specific fields of the MachiningContext contract as queryable SQL columns.</summary>
public sealed class ContextRecord
{
    public Guid MessageId { get; set; }
    public string? ProgramName { get; set; }
    public string? ProgramPath { get; set; }
    public string? MachineName { get; set; }
    public string? Operator { get; set; }
    public string? Work { get; set; }
    public string? Part { get; set; }
    public WorkpieceMaterial? PartMaterial { get; set; }
    public string? PartMaterialDesignation { get; set; }
    public string? Operation { get; set; }
    public string? Strategy { get; set; }
    public string? Tool { get; set; }
    public ToolType? ToolType { get; set; }
    public string? ToolTypeDesignation { get; set; }
    public ToolMaterial? ToolMaterial { get; set; }
    public string? ToolMaterialDesignation { get; set; }
    public double? ToolHeightMm { get; set; }
    public double? ToolDiameterMm { get; set; }
    public double? ToolCornerRadiusMm { get; set; }
    public int? ToolTeethCount { get; set; }
    public double? ToolRemainingUsePercent { get; set; }
    public double? ToolUsageTimeAtProgramStartMinutes { get; set; }
    public double? StockXYMm { get; set; }
    public double? StockZMm { get; set; }
    public double? IncrementXYMm { get; set; }
    public double? IncrementZMm { get; set; }
    public double? ProgrammedSpindleRpm { get; set; }
    public double? SpindleOverridePercent { get; set; }
    public double? AdjustedSpindleRpm { get; set; }
    public double? ProgrammedFeedMmPerMin { get; set; }
    public double? FeedOverridePercent { get; set; }
    public double? AdjustedFeedMmPerMin { get; set; }
    public double? ActualSpindleRpm { get; set; }
    public double? ActualFeedMmPerMin { get; set; }
    public double? SPowerPercent { get; set; }
    public double? WPowerPercent { get; set; }
    public string? Notes { get; set; }

    /// <summary>Copies every contract-specific field into its SQL representation without modifying the source payload.</summary>
    public static ContextRecord FromContract(MachiningContext value) => new()
    {
        MessageId = value.ContextId,
        ProgramName = value.ProgramName,
        ProgramPath = value.ProgramPath,
        MachineName = value.MachineName,
        Operator = value.Operator,
        Work = value.Work,
        Part = value.Part,
        PartMaterial = value.PartMaterial,
        PartMaterialDesignation = value.PartMaterialDesignation,
        Operation = value.Operation,
        Strategy = value.Strategy?.ToString(),
        Tool = value.Tool,
        ToolType = value.ToolType,
        ToolTypeDesignation = value.ToolTypeDesignation,
        ToolMaterial = value.ToolMaterial,
        ToolMaterialDesignation = value.ToolMaterialDesignation,
        ToolHeightMm = value.ToolHeightMm,
        ToolDiameterMm = value.ToolDiameterMm,
        ToolCornerRadiusMm = value.ToolCornerRadiusMm,
        ToolTeethCount = value.ToolTeethCount,
        ToolRemainingUsePercent = value.ToolRemainingUsePercent,
        ToolUsageTimeAtProgramStartMinutes = value.ToolUsageTimeAtProgramStartMinutes,
        StockXYMm = value.StockXYMm,
        StockZMm = value.StockZMm,
        IncrementXYMm = value.IncrementXYMm,
        IncrementZMm = value.IncrementZMm,
        ProgrammedSpindleRpm = value.ProgrammedSpindleRpm,
        SpindleOverridePercent = value.SpindleOverridePercent,
        // Suspended: AdjustedSpindleRpm = value.AdjustedSpindleRpm,
        ProgrammedFeedMmPerMin = value.ProgrammedFeedMmPerMin,
        FeedOverridePercent = value.FeedOverridePercent,
        // Suspended: AdjustedFeedMmPerMin = value.AdjustedFeedMmPerMin,
        ActualSpindleRpm = value.ActualSpindleRpm,
        ActualFeedMmPerMin = value.ActualFeedMmPerMin,
        SPowerPercent = value.SPowerPercent,
        WPowerPercent = value.WPowerPercent,
        Notes = value.Notes
    };
}
