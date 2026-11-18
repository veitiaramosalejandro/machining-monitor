using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service;
// A complete synthetic snapshot, constructed once per execution and reused unchanged on retries.
public static class SimulationData
{
    /// <summary>Chooses one coherent pair; active work requires Running and inactive states use Idle activity.</summary>
    private static (MachineState State, MachineActivity Activity) StatusPair(Guid identity)
    {
        var seed = BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(identity.ToByteArray()), 0);
        var random = new Random(seed);
        var pairs = new[]
        {
            (MachineState.Running, MachineActivity.Machining),
            (MachineState.Running, MachineActivity.WarmUp),
            (MachineState.Running, MachineActivity.ToolChange),
            (MachineState.Running, MachineActivity.ToolMeasurement),
            (MachineState.Paused, MachineActivity.Idle),
            (MachineState.Stopped, MachineActivity.Idle),
            (MachineState.Idle, MachineActivity.Idle),
            (MachineState.Alarm, MachineActivity.Idle)
        };
        return pairs[random.Next(pairs.Length)];
    }

    /// <summary>Emits atomic status companions for simulated execution boundaries and intermediate transitions.</summary>
    public static MachiningEvent[] LifecycleStatus(MachiningEvent item)
    {
        if (item.Simulation != 1 || item.Occurrence is not (EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted or EventOccurrence.MachineStateChanged or EventOccurrence.MachineActivityChanged)) return [];
        var starting = item.Occurrence == EventOccurrence.ExecutionStarted;
        MachiningEvent Change(EventOccurrence occurrence, object value)
        {
            Guid Derived(Guid source) => new(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("simulation-status-v1:" + occurrence + ":" + source.ToString("D"))).AsSpan(0, 16));
            return new MachiningEvent
            {
                EventId = Derived(item.EventId), MachineId = item.MachineId, DriverSessionId = Derived(item.DriverSessionId),
                Sequence = item.Sequence, OccurredAtUtc = item.OccurredAtUtc, ExecutionId = item.ExecutionId,
                ContextId = item.ContextId, ProgramName = item.ProgramName, Simulation = 1, Occurrence = occurrence,
                Value = System.Text.Json.JsonSerializer.SerializeToElement(value, value.GetType()),
                Notes = "Service-generated simulation: " + occurrence
            };
        }
        var pair = StatusPair(item.EventId);
        if (item.Occurrence == EventOccurrence.MachineStateChanged)
            return [Change(EventOccurrence.MachineActivityChanged, pair.Activity)];
        if (item.Occurrence == EventOccurrence.MachineActivityChanged)
            return [Change(EventOccurrence.MachineStateChanged, pair.State)];
        return [Change(EventOccurrence.MachineStateChanged, starting ? MachineState.Running : MachineState.Stopped),
            Change(EventOccurrence.MachineActivityChanged, starting ? MachineActivity.Machining : MachineActivity.Idle)];
    }
    /// <summary>Creates a read-value event at the same instant as a simulated percentage adjustment.</summary>
    public static MachiningEvent? Reading(MachiningEvent item, MachiningContext context)
    {
        if (item.Simulation != 1 || item.Occurrence is not (EventOccurrence.FeedAdjusted or EventOccurrence.SpindleAdjusted)) return null;
        var feed = item.Occurrence == EventOccurrence.FeedAdjusted;
        var programmed = feed ? context.ProgrammedFeedMmPerMin : context.ProgrammedSpindleRpm;
        if (programmed is null) return null;
        var value = programmed.Value * item.Value!.Value.GetDouble() / 100.0;
        // Derived identities use a separate service session, avoiding collisions with the Driver's source sequence.
        Guid Derived(Guid source) => new(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("simulation-reading-v1:" + source.ToString("D"))).AsSpan(0, 16));
        return new MachiningEvent
        {
            EventId = Derived(item.EventId), MachineId = item.MachineId, DriverSessionId = Derived(item.DriverSessionId),
            Sequence = item.Sequence, OccurredAtUtc = item.OccurredAtUtc, ExecutionId = item.ExecutionId,
            ContextId = item.ContextId, ProgramName = item.ProgramName, Simulation = 1,
            Occurrence = feed ? EventOccurrence.ActualFeedRateChanged : EventOccurrence.ActualSpindleSpeedChanged,
            Value = System.Text.Json.JsonSerializer.SerializeToElement(value), Notes = "Service-generated simulated reading after adjustment"
        };
    }
    /// <summary>Materializes test data once per source identity; production payloads are returned untouched.</summary>
    public static object Materialize(object contract)
    {
        if (contract is MachiningContext context && context.Simulation == 1)
        {
            var generated = Create(context.MachineId, context.ProgramName ?? "Simulation", context.DriverSessionId,
                context.ContextId, context.ExecutionId ?? "", context.OccurredAtUtc, context.MachineName ?? "");
            generated.Sequence = context.Sequence;
            return generated;
        }
        if (contract is not MachiningEvent item || item.Simulation != 1 ||
            item.Occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
            return contract;

        // A stable seed preserves duplicate detection when the request is retried over either transport.
        var random = new Random(BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(item.EventId.ToByteArray()), 0));
        var occurrences = new[] { EventOccurrence.FeedAdjusted, EventOccurrence.SpindleAdjusted,
            EventOccurrence.ActualFeedRateChanged, EventOccurrence.ActualSpindleSpeedChanged,
            EventOccurrence.SPowerChanged, EventOccurrence.WPowerChanged,
            EventOccurrence.MachineStateChanged, EventOccurrence.MachineActivityChanged };
        var occurrence = occurrences[random.Next(occurrences.Length)];
        var value = occurrence switch
        {
            EventOccurrence.FeedAdjusted or EventOccurrence.SpindleAdjusted => random.Next(0, 151),
            EventOccurrence.ActualFeedRateChanged => random.Next(100, 1501),
            EventOccurrence.ActualSpindleSpeedChanged => random.Next(500, 5001),
            _ => random.Next(0, 101)
        };
        return new MachiningEvent
        {
            SchemaVersion = item.SchemaVersion, EventId = item.EventId, MachineId = item.MachineId,
            DriverSessionId = item.DriverSessionId, Sequence = item.Sequence, OccurredAtUtc = item.OccurredAtUtc,
            ExecutionId = item.ExecutionId, ContextId = item.ContextId, ProgramName = item.ProgramName,
            Simulation = 1, Occurrence = occurrence, Value = occurrence switch
            {
                EventOccurrence.MachineStateChanged => System.Text.Json.JsonSerializer.SerializeToElement(StatusPair(item.EventId).State),
                EventOccurrence.MachineActivityChanged => System.Text.Json.JsonSerializer.SerializeToElement(StatusPair(item.EventId).Activity),
                _ => System.Text.Json.JsonSerializer.SerializeToElement(value)
            },
            Notes = "Service-generated simulation: " + occurrence
        };
    }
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
            Simulation = 1,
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
