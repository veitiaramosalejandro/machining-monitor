using MachiningMonitor.Contracts;

namespace DriverSimulator;
// A complete synthetic snapshot, constructed once per execution and reused unchanged on retries.
public static class SimulatedContext
{
    // Replace synthetic data with actual Driver values. A context is a complete snapshot, not a CNC command.

    /// <summary>Builds a realistic CNC context fixture using the supplied permanent machine, session and program-execution identities.</summary>
    public static MachiningContext Create(Guid machine, string program, Guid session, Guid context, string execution, DateTimeOffset at, string machineName = "")
    {
        // Only fixture measurement values are synthetic; caller-provided identifiers link all subsequent events to the same execution.
        // Derive the random seed from ContextId to produce repeatable samples for the same context.
        var random = new Random(BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(context.ToByteArray()), 0));
        var sample = random.Next(3);
        var material = new[]
        {
            WorkpieceMaterial.Steel,
            WorkpieceMaterial.StainlessSteel,
            WorkpieceMaterial.Aluminium
        }[sample];
        var grade = new[]
        {
            "C45",
            "AISI 316L",
            "EN AW-6082"
        }[sample];
        var strategy = new[]
        {
            "Desbaste",
            "Semiacabamento",
            "Acabamento"
        }[random.Next(3)];
        var teeth = random.Next(2, 7);
        var spindle = random.Next(12, 33) * 100;
        var feed = random.Next(5, 16) * 100;
        var spindleOverride = random.Next(8, 11) * 10.0;
        var feedOverride = random.Next(8, 11) * 10.0;
        // Sequence=1 belongs to this sample session; a continuous Driver must increase Sequence within DriverSessionId across programs.
        return new MachiningContext
        {
            ContextId = context,
            MachineId = machine,
            DriverSessionId = session,
            Sequence = 1,
            OccurredAtUtc = at,
            ExecutionId = execution,
            ProgramName = program,
            ProgramPath = @"C:\Simulacao\Programas\" + program,
            MachineName = string.IsNullOrWhiteSpace(machineName) ? null : machineName,
            Operator = "Operador " + random.Next(1, 5),
            Work = program,
            Part = random.Next(800, 1000) + "-" + random.Next(1, 10),
            PartMaterial = material,
            PartMaterialDesignation = grade,
            Operation = "Fresagem simulada - " + strategy,
            Strategy = strategy,
            Tool = "T" + random.Next(1, 21).ToString("00"),
            ToolType = ToolType.EndMill,
            ToolTypeDesignation = "Fresa de topo de " + teeth + " dentes",
            ToolMaterial = ToolMaterial.CementedCarbide,
            ToolMaterialDesignation = new[]
            {
                "Metal duro ISO P25",
                "Metal duro ISO M20",
                "Metal duro ISO N10"
            }[sample],
            ToolHeightMm = random.Next(35, 76),
            ToolDiameterMm = random.Next(3, 9) * 2,
            ToolCornerRadiusMm = random.Next(2, 9) / 10.0,
            ToolTeethCount = teeth,
            ToolRemainingUsePercent = random.Next(40, 101),
            ToolUsageTimeAtProgramStartMinutes = Math.Round(random.NextDouble() * 240, 1),
            StockXYMm = random.Next(1, 6) / 10.0,
            StockZMm = random.Next(1, 4) / 10.0,
            IncrementXYMm = random.Next(1, 5),
            IncrementZMm = random.Next(2, 11) / 10.0,
            ProgrammedSpindleRpm = spindle,
            SpindleOverridePercent = spindleOverride,
            AdjustedSpindleRpm = spindle * spindleOverride / 100,
            ProgrammedFeedMmPerMin = feed,
            FeedOverridePercent = feedOverride,
            AdjustedFeedMmPerMin = feed * feedOverride / 100,
            ActualSpindleRpm = spindle * spindleOverride / 100 - 2,
            ActualFeedMmPerMin = feed * feedOverride / 100 - 2,
            SPowerPercent = random.Next(30, 81),
            WPowerPercent = random.Next(10, 51),
            Notes = "Simulação DriverSimulator: dados de contexto e medições fictícios; não obtidos da máquina CNC."
        };
    }
}
