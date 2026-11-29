using System.Text.Json;

namespace MachiningMonitor.Contracts;

/// <summary>Manager-to-Service playback command. The optional session audio URL overrides the legacy configured source. The Service exclusively owns Analyzer communication.</summary>
public sealed record PlaybackAnalysisRequest(Guid MachineId, Guid SessionId, string ExecutionId,
    string Token, string Username, DateTimeOffset ExpiresAtUtc, long Sequence,
    double PositionSeconds, JsonElement Context, JsonElement[] Events, DateTimeOffset? SentAtUtc = null, bool Paused = false, string? AudioUrl = null);
