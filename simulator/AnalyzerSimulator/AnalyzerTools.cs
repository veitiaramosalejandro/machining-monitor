namespace AnalyzerSimulator;

/// <summary>
/// Locates the FFmpeg executable needed by Analyzer audio reception without depending on a fixed
/// machine-wide installation.
/// </summary>
public static class AnalyzerTools
{

    /// <summary>
    /// Resolves FFmpeg from the explicit configuration and supported deployment/search locations,
    /// reporting a missing executable clearly.
    /// </summary>
    public static string FindFFmpeg(string? configured, string baseDirectory, string workingDirectory, string? searchPath)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var explicitPath = Path.GetFullPath(configured.Trim('"'), workingDirectory);
            if (File.Exists(explicitPath)) return explicitPath;
            throw new FileNotFoundException("O FFmpeg indicado não existe: " + explicitPath);
        }
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var origin in new[] { baseDirectory, workingDirectory })
        {
            var directory = new DirectoryInfo(Path.GetFullPath(origin));
            for (var depth = 0; directory is not null && depth < 8; depth++, directory = directory.Parent)
            {
                if (!roots.Add(directory.FullName)) continue;
                foreach (var relative in new[] { "Tools/FFmpeg/ffmpeg.exe", "ffmpeg.exe", "bin/ffmpeg.exe", "service/MachiningMonitor.Service/Tools/FFmpeg/ffmpeg.exe" })
                {
                    var candidate = Path.GetFullPath(Path.Combine(directory.FullName, relative));
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        foreach (var directory in (searchPath ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { var candidate = Path.Combine(directory.Trim('"'), "ffmpeg.exe"); if (File.Exists(candidate)) return Path.GetFullPath(candidate); }
            catch (ArgumentException) { }
        }
        throw new FileNotFoundException("Não foi encontrado ffmpeg.exe. Use --ffmpeg \"caminho completo para bin\\ffmpeg.exe\" ou mantenha as ferramentas em bin/ ou service/MachiningMonitor.Service/Tools/FFmpeg/ na solução.");
    }
}
