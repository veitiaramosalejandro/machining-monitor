using AnalyzerSimulator;
var root = Path.Combine(Path.GetTempPath(), "analyzer-tools-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var output = Path.Combine(root, "solution/simulator/AnalyzerSimulator/bin/Debug/net10.0");
    Directory.CreateDirectory(output);
    var service = Path.Combine(root, "solution/service/MachiningMonitor.Service/Tools/FFmpeg/ffmpeg.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(service)!); File.WriteAllText(service, "fixture");
    if (AnalyzerTools.FindFFmpeg(null, output, root, "") != Path.GetFullPath(service)) throw new Exception("Debug output could not locate solution FFmpeg.");
    var shared = Path.Combine(root, "portable/bin/ffmpeg.exe"); Directory.CreateDirectory(Path.GetDirectoryName(shared)!); File.WriteAllText(shared, "fixture");
    var portable = Path.Combine(root, "portable/AnalyzerSimulator"); Directory.CreateDirectory(portable);
    if (AnalyzerTools.FindFFmpeg(null, portable, root, "") != Path.GetFullPath(shared)) throw new Exception("Shared sibling bin not located.");
    if (AnalyzerTools.FindFFmpeg(shared, output, root, "") != Path.GetFullPath(shared)) throw new Exception("Explicit override not honored.");
    bool rejected = false; try { AnalyzerTools.FindFFmpeg(Path.Combine(root,"missing.exe"), output, root, ""); } catch (FileNotFoundException) { rejected = true; }
    if (!rejected) throw new Exception("Missing explicit override was silently ignored.");
    Console.WriteLine("PASS: solution Debug lookup, portable shared bin, explicit override and missing-file diagnosis.");
}
finally { Directory.Delete(root, true); }
