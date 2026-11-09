using System.Text;

namespace MachiningMonitor.Service;

// Writes UTC records with daily/10 MiB rotation and retention of 30 files.
public sealed class RollingFileLoggerProvider : ILoggerProvider
{
    private readonly object gate = new();
    private readonly string directory;
    private StreamWriter? writer;
    private string day = "";
    private long bytes;
    private bool disposed;
    private const long MaximumBytes = 10 * 1024 * 1024;

    public RollingFileLoggerProvider(string directory)
    {
        this.directory = directory;
        Directory.CreateDirectory(directory);
        Rotate(DateTime.UtcNow.ToString("yyyyMMdd"));
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    private void Rotate(string today)
    {
        writer?.Dispose();
        writer = null;
        day = today;
        var files = Directory.GetFiles(directory, "machiningmonitor-*.log").OrderBy(x => x, StringComparer.Ordinal).ToList();
        var latest = files.LastOrDefault(x => Path.GetFileName(x).StartsWith($"machiningmonitor-{today}-", StringComparison.Ordinal));
        var index = 0;
        if (latest is not null)
        {
            index = int.Parse(Path.GetFileNameWithoutExtension(latest).Split('-')[2], System.Globalization.CultureInfo.InvariantCulture);
            if (new FileInfo(latest).Length >= MaximumBytes) index++;
        }
        var path = Path.Combine(directory, $"machiningmonitor-{today}-{index:D6}.log");
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        bytes = stream.Length;
        writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        files = Directory.GetFiles(directory, "machiningmonitor-*.log").OrderBy(x => x, StringComparer.Ordinal).ToList();
        foreach (var old in files.Take(Math.Max(0, files.Count - 30))) File.Delete(old);
    }

    private void Write(LogLevel level, string category, string message, Exception? exception)
    {
        if (message.Length > 32768) message = message[..32768] + " [truncated]";
        var details = exception?.ToString();
        if (details?.Length > 32768) details = details[..32768] + " [truncated]";
        lock (gate)
        {
            if (disposed) return;
            try
            {
                var now = DateTime.UtcNow;
                var today = now.ToString("yyyyMMdd");
                if (writer is null || day != today || bytes >= MaximumBytes) Rotate(today);
                var line = $"{now:O} [{level}] {category}: {message}" + (details is null ? "" : Environment.NewLine + details);
                writer!.WriteLine(line);
                bytes += Encoding.UTF8.GetByteCount(line + Environment.NewLine);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"File logging failed: {error.Message}");
            }
        }
    }

    public void Dispose()
    {
        lock (gate) { disposed = true; writer?.Dispose(); writer = null; }
    }

    private sealed class FileLogger(RollingFileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level != LogLevel.None;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) owner.Write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
