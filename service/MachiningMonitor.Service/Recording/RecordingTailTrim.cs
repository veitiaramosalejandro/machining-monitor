using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MachiningMonitor.Service.Recording;

/// <summary>Shortens the final closed media segment to the Driver's execution-end boundary.</summary>
internal static class RecordingTailTrim
{
    private static readonly Regex MediaName = new(@"^(?:video|audio|camera_\d+)_\d+\.(?:mp4|wav)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Trims buffered media beyond the Driver execution-end boundary while retaining valid preceding
    /// segments and diagnostics on trim failure.
    /// </summary>
    public static async Task ApplyAsync(string ffmpeg, string folder, double limitSeconds, ILogger logger)
    {
        if (limitSeconds <= 0 || !double.IsFinite(limitSeconds)) return;
        foreach (var list in Directory.GetFiles(folder, "*_segments.csv"))
        {
            var lines = File.ReadAllLines(list);
            if (lines.Length == 0) continue;
            var fields = lines[^1].Split(',');
            if (fields.Length != 3 || !MediaName.IsMatch(fields[0]) ||
                !double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var from) ||
                !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var to) ||
                limitSeconds >= to - 0.05) continue;
            if (limitSeconds <= from + 0.1)
            {
                logger.LogWarning("Recording tail spans a complete final segment in {List}; media was preserved.", Path.GetFileName(list));
                continue;
            }
            var source = Path.Combine(folder, fields[0]);
            if (!File.Exists(source)) continue;
            var video = source.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
            var original = MediaDuration161.Read(source, video);
            var wanted = limitSeconds - from;
            if (original <= wanted + 0.05) continue;
            var temporary = Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + ".trim-" + Guid.NewGuid().ToString("N") + Path.GetExtension(source));
            try
            {
                var start = new ProcessStartInfo(ffmpeg)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = false
                };
                foreach (var arg in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-i", source,
                    "-t", wanted.ToString("0.######", CultureInfo.InvariantCulture), "-map", "0", "-c", "copy", "-y", temporary })
                    start.ArgumentList.Add(arg);
                using var process = Process.Start(start) ?? throw new IOException("FFmpeg could not start the tail trim.");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await process.WaitForExitAsync(deadline.Token); }
                catch (OperationCanceledException)
                {
                    process.Kill(true);
                    await process.WaitForExitAsync();
                    throw new TimeoutException("Recording tail trim timed out.");
                }
                var shortened = File.Exists(temporary) ? MediaDuration161.Read(temporary, video) : -1;
                if (process.ExitCode != 0 || shortened <= 0 || shortened >= original || Math.Abs(shortened - wanted) > 0.3)
                    throw new IOException("FFmpeg did not produce a valid shortened segment.");
                File.Move(temporary, source, true);
                fields[2] = (from + shortened).ToString("F6", CultureInfo.InvariantCulture);
                lines[^1] = string.Join(',', fields);
                AtomicFile.Write(list, string.Join(Environment.NewLine, lines) + Environment.NewLine);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException)
            {
                logger.LogWarning("Recording tail trim was skipped for {File} ({ErrorType}).", Path.GetFileName(source), error.GetType().Name);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
            }
        }
    }
}
