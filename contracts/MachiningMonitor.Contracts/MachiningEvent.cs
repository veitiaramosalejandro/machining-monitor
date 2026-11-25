// Module: MachiningEvent.cs
// Defines the atomic machining event contract shared by the service, Driver, and PowerShell v315.
using System.Text.Json;

namespace MachiningMonitor.Contracts;

/// <summary>
/// Describes one atomic machining occurrence, including its source identity,
/// timestamp, program, simulation mode, occurrence-specific value, and optional notes.
/// Controller state and physical activity changes are separate occurrences whose
/// new values are carried by Value.
/// </summary>
/// <remarks>
/// Instantaneous occurrences describe changes at OccurredAtUtc. Interval occurrences
/// mark their beginning. Properties are editable while preparing a message; after
/// queueing it, retries must preserve its identity, timestamp, and serialized payload.
/// </remarks>
public sealed class MachiningEvent
{

    /// <summary>Atomic event schema version understood by the service; preserve it when retrying the same message.</summary>
    public int SchemaVersion { get; set; } = 7;

    /// <summary>Unique occurrence identifier. Generate once and preserve the identifier and payload on every retry.</summary>
    public required Guid EventId { get; set; }

    /// <summary>Permanent, non-empty CNC machine identifier shared with the service configuration.</summary>
    public required Guid MachineId { get; set; }

    /// <summary>Identifier of the source Driver session. Reuse it across events within that session.</summary>
    public required Guid DriverSessionId { get; set; }

    /// <summary>Positive source sequence shared by events within the machine and Driver session.</summary>
    public required long Sequence { get; set; }

    /// <summary>Source occurrence timestamp with zero UTC offset. Interval occurrences mark their start; retries retain the original time.</summary>
    public required DateTimeOffset OccurredAtUtc { get; set; }

    /// <summary>Identifier linking this event to one program execution; required for lifecycle and quality classification events.</summary>
    public string? ExecutionId { get; set; }

    /// <summary>CNC program name used to populate recording metadata and context.</summary>
    public string? ProgramName { get; set; }

    /// <summary>Zero uses production data; one requests deterministic service-generated simulation data.</summary>
    public int Simulation { get; set; }

    /// <summary>Optional identifier of the applicable machining context snapshot; use null when no snapshot is known.</summary>
    public Guid? ContextId { get; set; }

    /// <summary>The single atomic occurrence represented by this message; Unknown is not a valid submitted occurrence.</summary>
    public required EventOccurrence Occurrence { get; set; }

    /// <summary>Occurrence-specific value. ExecutionStarted carries the initial MachiningContext; ExecutionCompleted/ExecutionAborted use null. ContextChanged and tool occurrences carry patches; status and measurements use typed values. Adjustments use 0 to 150 percent, where 100 means the programmed value.</summary>
    public JsonElement? Value { get; set; }

    /// <summary>Optional human-readable notes about this occurrence; they do not replace the typed occurrence or value.</summary>
    public string? Notes { get; set; }
}
