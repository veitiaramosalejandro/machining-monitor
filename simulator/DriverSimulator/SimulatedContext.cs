using MachiningMonitor.Contracts;

namespace DriverSimulator;

/// <summary>
/// Builds a minimal simulation request while retaining operator-supplied program and work identifiers.
/// </summary>
public static class SimulatedContext
{

    /// <summary>
    /// Builds the minimal simulation request with execution identities, an optional work order and
    /// both overrides at 100 percent; the service generates the remaining synthetic machining data.
    /// </summary>
    public static MachiningContext Create(Guid machine, string program, Guid session, Guid context,
        string execution, DateTimeOffset at, string machineName = "",string? work=null) => new()
    {
        ContextId = context, MachineId = machine, DriverSessionId = session, Sequence = 1,
        OccurredAtUtc = at, ExecutionId = execution, ProgramName = program,
        MachineName = string.IsNullOrWhiteSpace(machineName) ? null : machineName, Simulation = 1,
        Work=work,
        SpindleOverridePercent = 100, FeedOverridePercent = 100
    };
}
