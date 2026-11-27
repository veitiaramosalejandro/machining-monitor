namespace ControlDeviceSimulator;

/// <summary>
/// Starts the control-device simulator on the Windows Forms UI thread.
/// </summary>
internal static class Program
{

    /// <summary>
    /// Initializes Windows Forms and runs the control-device connection, event-entry and reception-log interface.
    /// </summary>
    [STAThread] private static void Main() { ApplicationConfiguration.Initialize(); Application.Run(new SimulatorForm()); }
}
