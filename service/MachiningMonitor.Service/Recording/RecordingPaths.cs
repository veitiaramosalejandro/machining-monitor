using System.Globalization;

namespace MachiningMonitor.Service.Recording;

public static class RecordingPaths
{
    public static string Create(string root, Guid machine, DateTimeOffset startedAt)
    {
        if (machine == Guid.Empty) throw new ArgumentException("A non-empty machine GUID is required.");
        // Keep spaces, accents and punctuation valid on Windows. Replace only invalid filename characters.
        var invalid = "<>:\"/\\|?*";
        var name = new string(machine.ToString("D").Select(c => char.IsControl(c) || invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") throw new ArgumentException("Nome da máquina inválido para a pasta de gravações.");
        var stem = name.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL" }.Contains(stem, StringComparer.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && stem[3] is >= '1' and <= '9')) name = "_" + name;
        var machineFolder = Path.Combine(Path.GetFullPath(root), name);
        Directory.CreateDirectory(machineFolder);
        var timestamp = startedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var folder = Path.Combine(machineFolder, timestamp);
        // Reserve this exact name across processes; never merge two recordings or overwrite old metadata.
        using var reservation = new FileStream(Path.Combine(machineFolder, "." + timestamp + ".lock"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        if (Directory.Exists(folder)) throw new IOException("Já existe uma gravação desta máquina para este segundo. A gravação existente foi preservada.");
        Directory.CreateDirectory(folder);
        return folder;
    }
}
