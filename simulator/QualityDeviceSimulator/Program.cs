namespace QualityDeviceSimulator;

/// <summary>
/// Starts the classification-device simulator on the Windows Forms UI thread.
/// </summary>
internal static class Program
{

    /// <summary>
    /// Initializes Windows Forms and runs the classification-device connection, quality-entry and
    /// reception-log interface.
    /// </summary>
    [STAThread] private static void Main() { ApplicationConfiguration.Initialize(); Application.Run(new SimulatorForm()); }
}
