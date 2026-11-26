using System.Globalization;

namespace MachiningMonitor.Service.Recording;

/// <summary>
/// Creates safe machine/execution recording paths without interpreting display names as unrestricted
/// filesystem paths.
/// </summary>
public static class RecordingPaths
{

    /// <summary>Reserves a new recording under the configured machine name and a local start timestamp.</summary>
    /// <param name = "root">Base recording directory, resolved before this call.</param>
    /// <param name = "machine">Permanent machine identity; retained for validation rather than used as a folder label.</param>
    /// <param name = "machineName">Name from the saved configuration snapshot, independent of the Driver's display name.</param>
    /// <param name = "startedAt">Capture start instant whose displayed date and time name the execution folder.</param>
    /// <returns>A newly created folder; existing recordings are never renamed, moved or overwritten.</returns>
    /// <remarks>Renaming a machine affects only future recording paths. Names that sanitize to the same folder share collision protection.</remarks>
    public static string Create(string root, Guid machine, string machineName, DateTimeOffset startedAt)
    {
        if (machine == Guid.Empty)
            throw new ArgumentException("A non-empty machine GUID is required.");
        if (string.IsNullOrWhiteSpace(machineName))
            throw new ArgumentException("A machine name is required.", nameof(machineName));
        // Keep spaces, accents and punctuation valid on Windows. Replace only invalid filename characters.
        var invalid = "<>:\"/\\|?*";
        var name = new string (machineName.Select(c => char.IsControl(c) || invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            throw new ArgumentException("Nome da máquina inválido para a pasta de gravações.");
        var stem = name.Split('.')[0].TrimEnd(' ');
        if (new[]
        {
            "CON",
            "PRN",
            "AUX",
            "NUL"
        }.Contains(stem, StringComparer.OrdinalIgnoreCase) || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && stem[3] is >= '1' and <= '9'))
            name = "_" + name;
        var machineFolder = Path.Combine(Path.GetFullPath(root), name);
        Directory.CreateDirectory(machineFolder);
        var timestamp = startedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var folder = Path.Combine(machineFolder, timestamp);
        // Reserve this exact name across processes; never merge two recordings or overwrite old metadata.
        using var reservation = new FileStream(Path.Combine(machineFolder, "." + timestamp + ".lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        if (Directory.Exists(folder))
            throw new IOException("Já existe uma gravação desta máquina para este segundo. A gravação existente foi preservada.");
        Directory.CreateDirectory(folder);
        return folder;
    }
}
