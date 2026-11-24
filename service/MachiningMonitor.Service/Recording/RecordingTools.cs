namespace MachiningMonitor.Service.Recording;

/// <summary>Resolves capture tools relative to the deployed application, never to the Windows service working directory.</summary>
public static class RecordingTools
{

    /// <summary>Selects the packaged FFmpeg pair or an explicitly requested external installation.</summary>
    /// <param name = "options">Bound settings; FFmpegPath is replaced with the absolute path used by capture and source checks.</param>
    /// <param name = "applicationDirectory">Application base directory; tests may supply an isolated deployment directory.</param>
    /// <remarks>Packaged mode deliberately ignores old absolute FFmpegPath settings left in persistent configuration.</remarks>
    public static void Configure(RecordingOptions options, string applicationDirectory)
    {
        if (options.UseBundledFFmpeg)
        {
            // Both static executables travel with the published service; no PATH or external Tools directory is required.
            var directory = Path.Combine(Path.GetFullPath(applicationDirectory), "Tools", "FFmpeg");
            var ffmpeg = Path.Combine(directory, "ffmpeg.exe");
            var ffprobe = Path.Combine(directory, "ffprobe.exe");
            if (!File.Exists(ffmpeg) || !File.Exists(ffprobe))
                throw new FileNotFoundException("The deployment must include Tools/FFmpeg/ffmpeg.exe and ffprobe.exe. Copy the complete published folder.");
            options.FFmpegPath = ffmpeg;
        }
        else
        {
            // An external tool installation is an explicit advanced option, not an automatic fallback to stale paths.
            if (string.IsNullOrWhiteSpace(options.FFmpegPath))
                throw new ArgumentException("An external FFmpeg path is required.");
            options.FFmpegPath = Path.GetFullPath(options.FFmpegPath, applicationDirectory);
        }
    }
}
