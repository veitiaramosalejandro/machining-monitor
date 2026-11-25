// Module: Configuration.cs
// Defines inbox operation settings and the authorized application, machine, and quality-source configuration.
using MachiningMonitor.Contracts;

namespace MachiningMonitor.Service;

/// <summary>Controls the local durable inbox and SQL delivery cadence.</summary>
public sealed class IngestionOptions
{
    public string DataDirectory { get; set; } = Path.Combine(PersistentSettings.Root, "data");
    public int MaximumPendingMessages { get; set; } = 100000;
    public int DeliveryIntervalSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 50;
}

/// <summary>Defines an authenticated application and its allowed machines and quality assessment sources.</summary>
public sealed class ApiClient
{
    public string DeviceRole { get; set; } = "Driver";
    public bool CanConfigureRecording { get; set; }
    public string Name { get; set; } = "";
    public string KeySha256 { get; set; } = "";
    public Guid[] MachineIds { get; set; } = [];
    public QualityAssessmentSource[] QualitySources { get; set; } = [];
}

/// <summary>Contains API client credentials as hashes, never plaintext keys.</summary>
public sealed class SecurityOptions
{
    public ApiClient[] Clients { get; set; } = [];
}
