using System.Text.Json;
using System.Text.Json.Nodes;
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Core;

/// <summary>Converts the canonical context into the established on-disk v366 recording format.</summary>
public static class RecordingContextAdapter
{

    /// <summary>Exports one lossless legacy context snapshot with the permanent machine identity.</summary>
    public static JsonObject ToLegacy(MachiningContext? c, Guid machine, string machineName = "") => JsonSerializer.SerializeToNode(new { Simulation = c?.Simulation ?? 0, ProgramName = c?.ProgramName ?? "", ProgramPath = c?.ProgramPath ?? "", MachineId = machine, MachineName = c?.MachineName ?? machineName, Machine = c?.MachineName ?? (string.IsNullOrEmpty(machineName) ? machine.ToString("D") : machineName), Operator = c?.Operator ?? "", Work = c?.Work ?? "", Part = c?.Part ?? "", PartMaterial = c?.PartMaterial?.ToString() ?? "", PartMaterialDesignation = c?.PartMaterialDesignation, Operation = c?.Operation ?? "", Strategy = c?.Strategy?.ToString() ?? "", Tool = new { Tool = c?.Tool ?? "", Type = c?.ToolType?.ToString() ?? "", TypeDesignation = c?.ToolTypeDesignation, Material = c?.ToolMaterial?.ToString() ?? "", MaterialDesignation = c?.ToolMaterialDesignation, HeightMm = c?.ToolHeightMm, DiameterMm = c?.ToolDiameterMm, CornerRadiusMm = c?.ToolCornerRadiusMm, Flutes = c?.ToolTeethCount, RemainingUsePercent = c?.ToolRemainingUsePercent, UsageTimeAtProgramStartMinutes = c?.ToolUsageTimeAtProgramStartMinutes, UsageTimeMinutes = c?.ToolUsageTimeMinutes }, Parameters = new { StkXY = c?.StockXYMm, StkZ = c?.StockZMm, IncXY = c?.IncrementXYMm, IncZ = c?.IncrementZMm, SpindleSpeed = new { ProgrammedRpm = c?.ProgrammedSpindleRpm, AdjustmentPercent = c?.SpindleOverridePercent, AdjustedRpm = (double?)null /* Suspended: , AdjustedRpm = c?.AdjustedSpindleRpm */ }, FeedRate = new { ProgrammedMmPerMin = c?.ProgrammedFeedMmPerMin, AdjustmentPercent = c?.FeedOverridePercent, AdjustedMmPerMin = (double?)null /* Suspended: , AdjustedMmPerMin = c?.AdjustedFeedMmPerMin */ } }, MachineState = c?.MachineState?.ToString(), MachineActivity = c?.MachineActivity?.ToString(), QualityClassification = c?.QualityClassification?.ToString(), ActualSpindleRpm = c?.ActualSpindleRpm, ActualFeedMmPerMin = c?.ActualFeedMmPerMin, SPowerPercent = c?.SPowerPercent, WPowerPercent = c?.WPowerPercent, Notes = c?.Notes ?? "" })!.AsObject();
}
