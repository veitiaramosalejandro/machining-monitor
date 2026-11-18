namespace MachiningMonitor.Contracts;

// Reuses SocketMessage and SocketProtocol framing used by DriverSimulator.
public static class AnalysisProtocol
{
    public const string Start = "analysis.start";
    public const string Stop = "analysis.stop";
    public const string Accepted = "analysis.accepted";
    public const int DefaultPort = 7444;
}
public sealed record AnalysisStart(Guid SessionId, string Url, string Username, string Password);
public sealed record AnalysisStop(Guid SessionId);
public sealed record AnalysisAccepted(Guid SessionId, string State);
