namespace ControlDeviceSimulator;

/// <summary>Identifies a machine advertised by the device service without requiring manual GUID entry.</summary>
public sealed record ControlDeviceMachine(Guid MachineId, string MachineName)
{

    /// <summary>Displays the machine name in operator-facing selection lists.</summary>
    public override string ToString() => MachineName;
}
