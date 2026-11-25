namespace MachiningMonitor.RecordingManager;

/// <summary>Configures the independent RecordingManager host and its recording workspace.</summary>
public sealed class ManagerOptions
{
    public string RecordingsPath { get; set; } = "Recordings";
    public string ExtractedRecordingsPath { get; set; } = "ExtractedRecordings";
    public string DataPath { get; set; } = "Data";
    public string FFmpegPath { get; set; } = "Tools/FFmpeg/ffmpeg.exe";
    public string FFprobePath { get; set; } = "Tools/FFmpeg/ffprobe.exe";
    public string PowerShellPath { get; set; } = "powershell.exe";
    public string MediaMtxPath { get; set; } = "Tools/mediamtx.exe";
    public int IdleMinutes { get; set; } = 30;

    /// <summary>Resolves configured workspace and tool paths and creates the required local directories.</summary>
    public void Resolve(string root)
    {
        RecordingsPath = Path.GetFullPath(RecordingsPath, root);
        ExtractedRecordingsPath = Path.GetFullPath(ExtractedRecordingsPath, root);
        DataPath = Path.GetFullPath(DataPath, root);
        FFmpegPath = Path.GetFullPath(FFmpegPath, root);
        FFprobePath = Path.GetFullPath(FFprobePath, root);
        MediaMtxPath = Path.GetFullPath(MediaMtxPath, root);
        if (RecordingsPath.Equals(ExtractedRecordingsPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("As pastas de gravações e de extrações devem ser diferentes.");
        Directory.CreateDirectory(RecordingsPath);
        Directory.CreateDirectory(ExtractedRecordingsPath);
        Directory.CreateDirectory(DataPath);
        IdleMinutes = Math.Clamp(IdleMinutes, 1, 480);
    }
}
