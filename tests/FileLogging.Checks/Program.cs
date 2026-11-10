// Module: Program.cs
// Isolated checks for concurrent writes, UTF-8, exceptions, rotation, retention and logger restart.
using MachiningMonitor.Service;
using Microsoft.Extensions.Logging;

var folder = Path.Combine(Path.GetTempPath(), "MachiningMonitor-logging-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
try
{
    for (var i = 0; i < 35; i++)
        File.WriteAllText(Path.Combine(folder, $"machiningmonitor-20000101-{i:D6}.log"), "old");
    using (var provider = new RollingFileLoggerProvider(folder))
    {
        var logger = provider.CreateLogger("Test");
        logger.LogError(new InvalidOperationException("exception-marker"), "unicode ação");
        Parallel.For(0, 1000, i => logger.LogInformation("record-{Index}", i));
        for (var i = 0; i < 350; i++)
            logger.LogInformation("{Payload}", new string ('x', 32768));
    }

    var files = Directory.GetFiles(folder).Order().ToArray();
    if (files.Length != 30)
        throw new Exception("Retention failed");
    var current = files.Where(x => Path.GetFileName(x).StartsWith($"machiningmonitor-{DateTime.UtcNow:yyyyMMdd}-")).ToArray();
    if (current.Length < 2)
        throw new Exception("Size rotation failed");
    var text = string.Join("\n", current.Select(File.ReadAllText));
    if (!text.Contains("unicode ação") || !text.Contains("exception-marker"))
        throw new Exception("UTF8/exception failed");
    for (var i = 0; i < 1000; i++)
        if (!text.Contains($"record-{i}"))
            throw new Exception("Concurrent write lost");
    using (var provider = new RollingFileLoggerProvider(folder))
        provider.CreateLogger("Restart").LogWarning("restart-marker");
    if (!Directory.GetFiles(folder).Any(x => File.ReadAllText(x).Contains("restart-marker")))
        throw new Exception("Restart append failed");
    Console.WriteLine("PASS: UTF8, exceptions, concurrent writes, size rotation, retention, restart append.");
}
finally
{
    Directory.Delete(folder, true);
}
