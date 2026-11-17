// Module: MachiningEvent.cs
// Defines the atomic machining event contract shared by the service, Driver, and PowerShell v315.
using System.Text.Json;

namespace MachiningMonitor.Contracts;

/// <summary>One immutable atomic event: one occurrence and one optional value.</summary>
public sealed class MachiningEvent
{
    public int SchemaVersion { get; init; } = 7;
    public required Guid EventId { get; init; }
    public required Guid MachineId { get; init; }
    public required Guid DriverSessionId { get; init; }
    public required long Sequence { get; init; }
    public required DateTimeOffset OccurredAtUtc { get; init; }
    public string? ExecutionId { get; init; }
    /// <summary>CNC program name used to populate recording metadata and context.</summary>
    public string? ProgramName { get; init; }
    /// <summary>Zero uses production data; one requests deterministic service-generated simulation data.</summary>
    public int Simulation { get; init; }
    public Guid? ContextId { get; init; }
    public required EventOccurrence Occurrence { get; init; }
    public JsonElement? Value { get; init; }
    public string? Notes { get; init; }
}
