namespace MachiningMonitor.Contracts;

// Reuses SocketMessage and SocketProtocol framing used by DriverSimulator.
public static class AnalysisProtocol
{
    public const string Start = "analysis.start";
    public const string Stop = "analysis.stop";
    public const string Accepted = "analysis.accepted";
    public const int DefaultPort = 7444;
}
public sealed record AnalysisStart(Guid SessionId, string Url, string Username, string Password,
    Guid MachineId = default, string Origin = "Driver", string? ExecutionId = null, int LeaseSeconds = 20, bool WaitForAudio = false);
public sealed record AnalysisData(Guid SessionId, long Sequence, string Kind, System.Text.Json.JsonElement Data, double PositionSeconds = 0);
public sealed record AnalysisStop(Guid SessionId);
public sealed record AnalysisAccepted(Guid SessionId, string State);
