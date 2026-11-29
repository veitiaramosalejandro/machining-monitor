namespace MachiningMonitor.Contracts;

// Reuses SocketMessage and SocketProtocol framing used by DriverSimulator.

/// <summary>
/// Defines the framed command names shared by the service and Analyzer; context data travels separately
/// from RTSP audio.
/// </summary>
public static class AnalysisProtocol
{
    public const string Start = "analysis.start";
    public const string Stop = "analysis.stop";
    public const string Accepted = "analysis.accepted";
    public const int DefaultPort = 7444;
}

/// <summary>
/// Carries one analysis session identity, audio source credentials and lease/readiness requirements over
/// the authenticated control channel.
/// </summary>
/// <remarks>
/// The control channel carries source credentials; they must not be copied into machining contexts or
/// logs. WaitForAudio requests a separate readiness check rather than changing execution identity.
/// </remarks>
public sealed record AnalysisStart(Guid SessionId, string Url, string Username, string Password,
    Guid MachineId = default, string Origin = "Driver", string? ExecutionId = null, int LeaseSeconds = 20, bool WaitForAudio = false);

/// <summary>Transports a complete context snapshot in Data with Kind set to context; sequence and playback position are transport metadata. Events are never included.</summary>
public sealed record AnalysisData(Guid SessionId, long Sequence, string Kind, System.Text.Json.JsonElement Data, double PositionSeconds = 0);

/// <summary>
/// Identifies the analysis session to stop or renew without changing its machine or execution identity.
/// </summary>
public sealed record AnalysisStop(Guid SessionId);

/// <summary>
/// Correlates an Analyzer acknowledgment with its session and reports control or audio-readiness state.
/// </summary>
public sealed record AnalysisAccepted(Guid SessionId, string State);

/// <summary>Advertises one configured machine to Analyzer presentation clients without sharing credentials.</summary>
public sealed record AnalysisMachine(Guid MachineId, string MachineName);
