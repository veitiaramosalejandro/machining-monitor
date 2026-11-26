using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MachiningMonitor.RecordingManager;

/// <summary>Describes one recording row displayed in a library.</summary>
public sealed record RecordingEntry(string Id, string Name, string Library, string? Start, double Duration, string Mode, bool Active,
    string Machine = "", string Program = "", string Operation = "", string ToolType = "", string Notes = "");

/// <summary>Describes one playable file and its position on a continuous recording timeline.</summary>
public sealed record MediaPart(string Name, double Start, double Duration, string Url);

/// <summary>Groups ordered segments belonging to one camera or external audio source.</summary>
public sealed record MediaTrack(string Id, string Name, string Kind, MediaPart[] Parts);

/// <summary>Resolves recording libraries and media files within validated filesystem boundaries.</summary>
public sealed partial class Catalog(ManagerOptions options, RecordingEngine engine)
{
    public SemaphoreSlim Gate { get; } = new(1);

    /// <summary>Returns the configured filesystem root for a recognized recording library.</summary>
    public string Root(string library) => library switch { "recordings" => options.RecordingsPath,
        "extracted" => options.ExtractedRecordingsPath, _ => throw new ArgumentException("Biblioteca inválida.") };

    /// <summary>Creates an opaque URL-safe recording identifier from a directory name.</summary>
    public static string Encode(string name) => Convert.ToBase64String(Encoding.UTF8.GetBytes(name)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Resolves a direct recording child and rejects invalid names and linked ancestors.</summary>
    public string Folder(string library, string id)
    {
        string name;
        try { var s = id.Replace('-', '+').Replace('_', '/'); name = Encoding.UTF8.GetString(Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='))); }
        catch (FormatException) { throw new ArgumentException("Gravação inválida."); }
        CheckName(name);
        var folder = Path.Combine(Root(library), name);
        CheckLinks(Root(library));
        if (!Directory.Exists(folder)) throw new FileNotFoundException("A gravação já não existe.");
        CheckLinks(folder);
        return folder;
    }

    /// <summary>Rejects reserved or unsafe recording names before filesystem operations.</summary>
    public static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 150 || name is "." or ".." || name.StartsWith('.') ||
            name.EndsWith('.') || name.EndsWith(' ') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\') || ReservedName().IsMatch(name))
            throw new ArgumentException("Nome de gravação inválido.");
    }

    /// <summary>Matches reserved Windows device names that cannot identify recording directories.</summary>
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedName();

    /// <summary>Rejects directory paths containing junctions or symbolic links in their ancestry.</summary>
    public static void CheckLinks(string path)
    {
        // Check every existing ancestor, including library roots reached through a junction.
        for (var entry = new DirectoryInfo(path); entry is not null; entry = entry.Parent)
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Pastas com ligações não são permitidas.");
    }

    /// <summary>Rejects linked files or directories anywhere inside a recording tree.</summary>
    public static void CheckTree(string folder)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
        {
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("A gravação contém uma ligação.");
            if (Directory.Exists(entry)) CheckTree(entry);
        }
    }

    /// <summary>Reads a UTF-8 JSON object while accepting a legacy byte-order mark.</summary>
    public static JsonObject ReadObject(string path) => File.Exists(path)
        ? JsonNode.Parse(File.ReadAllText(path).TrimStart('\uFEFF'))?.AsObject() ?? throw new ArgumentException("JSON inválido.") : new JsonObject();

    /// <summary>Reads a finite invariant numeric value from a JSON field.</summary>
    public static double Number(JsonNode? node) => RecordingValue.Number(node);

    /// <summary>Reads recording duration from numeric or legacy clock-formatted metadata.</summary>
    public static double Duration(JsonObject meta) => meta["DurationSeconds"] is not null ? Number(meta["DurationSeconds"]) :
        TimeSpan.TryParse(meta["Duration"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var duration) ? duration.TotalSeconds : 0;

    /// <summary>Detects metadata indicating that a recording writer is still active.</summary>
    public static bool Active(string folder)
    {
        var meta = ReadObject(Path.Combine(folder, "metadata.json"));
        // Incomplete service recordings must not be renamed/deleted/edited while writers own them.
        return meta["Status"]?.ToString().ToLowerInvariant() is "recording" or "running" or "paused" ||
            (meta.ContainsKey("EndTime") && meta["EndTime"] is null && meta["StartTime"] is not null);
    }

    /// <summary>Rejects unsafe recording trees and changes to recordings that are still in progress.</summary>
    public void RequireWritable(string folder)
    {
        CheckTree(folder);
        if (Active(folder)) throw new InvalidOperationException("A gravação está em curso. Aguarde pelo fecho antes de alterar os ficheiros.");
        foreach (var path in Directory.EnumerateFiles(folder).Where(path => MediaName().IsMatch(Path.GetFileName(path))))
            try { using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
            catch (IOException) { throw new InvalidOperationException("Um gravador ainda está a escrever nesta gravação. Aguarde pelo fecho dos ficheiros."); }
    }

    /// <summary>Builds a sorted catalog from accessible recording directories.</summary>
    public RecordingEntry[] List(string library)
    {
        CheckLinks(Root(library));
        var entries = new List<RecordingEntry>();
        foreach (var folder in Directory.EnumerateDirectories(Root(library)))
        {
            if (Path.GetFileName(folder).StartsWith('.')) continue;
            try
            {
                CheckLinks(folder);
                if (!File.Exists(Path.Combine(folder, "metadata.json")) && !Directory.EnumerateFiles(folder).Any(f => MediaName().IsMatch(Path.GetFileName(f)))) continue;
                var meta = ReadObject(Path.Combine(folder, "metadata.json"));
                var contexts = ReadObject(Path.Combine(folder, "contexts.json"));
                var context = contexts["contexts"]?.AsArray().FirstOrDefault()?["context"] as JsonObject ?? meta["Context"] as JsonObject;
                entries.Add(new(Encode(Path.GetFileName(folder)), Path.GetFileName(folder), library,
                    meta["StartTime"]?.ToString(), Duration(meta), meta["Mode"]?.ToString() ?? "", Active(folder),
                    context?["Machine"]?.ToString() ?? "", RecordingProgramName(context,meta),
                    context?["Operation"]?.ToString() ?? "", context?["Tool"]?["Type"]?.ToString() ?? "", context?["Notes"]?.ToString() ?? ""));
            }
            catch (Exception e) when (e is ArgumentException or System.Text.Json.JsonException) { }
        }
        return entries.OrderByDescending(e => e.Start).ThenBy(e => e.Name).ToArray();
    }

    /// <summary>
    /// Reads the actual program name from the initial context or recording metadata,
    /// leaving an unknown program empty rather than presenting the work order as a program.
    /// </summary>
    private static string RecordingProgramName(JsonObject? context,JsonObject metadata) =>
        new[]{context?["ProgramName"]?.ToString(),metadata["ProgramName"]?.ToString()}
            .FirstOrDefault(name=>!string.IsNullOrWhiteSpace(name))??"";

    /// <summary>Matches the supported camera and external audio recording filenames.</summary>
    [GeneratedRegex(@"^(video|camera_\d+|audio)(?:_\d+)?\.(mp4|wav|mkv)$", RegexOptions.IgnoreCase)]
    private static partial Regex MediaName();

    /// <summary>Resolves a validated regular media file inside the selected recording.</summary>
    public string MediaFile(string folder, string name)
    {
        if (!MediaName().IsMatch(name) || Path.GetFileName(name) != name) throw new ArgumentException("Ficheiro multimédia inválido.");
        var path = Path.Combine(folder, name);
        if (!File.Exists(path)) throw new FileNotFoundException();
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Ligações não permitidas.");
        return path;
    }

    /// <summary>Hashes editable recording documents for optimistic concurrency checks.</summary>
    public static string Revision(string folder)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var name in new[] { "metadata.json", "contexts.json", "events.json", "quality_annotations.json", "playback.json", "vibration_filters.json", "audio_alignment.json" })
        { var path = Path.Combine(folder, name); if (File.Exists(path)) hash.AppendData(File.ReadAllBytes(path)); hash.AppendData(Encoding.UTF8.GetBytes(name)); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Rejects writes when recording documents changed since the editor loaded them.</summary>
    public static void CheckRevision(string folder, string revision)
    { if (Revision(folder) != revision) throw new InvalidOperationException("A gravação foi alterada noutra janela. Recarregue antes de guardar."); }

    /// <summary>Discovers ordered camera and audio segments and probes their playable durations.</summary>
    public async Task<MediaTrack[]> Tracks(string library, string id, CancellationToken token)
    {
        var folder = Folder(library, id); CheckTree(folder);
        var groups = Directory.EnumerateFiles(folder).Where(f => MediaName().IsMatch(Path.GetFileName(f)))
            .GroupBy(f => Regex.Replace(Path.GetFileNameWithoutExtension(f), @"_\d+$", ""))
            .OrderBy(g => g.Key == "video" ? "0" : g.Key).ToArray();
        var tracks = new List<MediaTrack>();
        var meta = ReadObject(Path.Combine(folder, "metadata.json"));
        var filenames = groups.SelectMany(group => group).Select(path => (JsonNode?)JsonValue.Create(Path.GetFileName(path))).ToArray();
        var durations = (await engine.Run("durations", folder, new JsonObject { ["files"] = new JsonArray(filenames) }, token)).AsObject();
        foreach (var group in groups)
        {
            var parts = new List<MediaPart>(); double position = 0;
            var files = group.ToArray();
            if (files.Any(f => Regex.IsMatch(Path.GetFileNameWithoutExtension(f), @"_\d+$")))
                files = files.Where(f => Regex.IsMatch(Path.GetFileNameWithoutExtension(f), @"_\d+$")).ToArray();
            foreach (var path in files.OrderBy(f => long.TryParse(Regex.Match(Path.GetFileNameWithoutExtension(f), @"\d+$").Value, out var index) ? index : 0))
            {
                var seconds = Number(durations[Path.GetFileName(path)]);
                if (seconds <= 0)
                {
                    var result = await Processes.Run(options.FFprobePath, ["-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", path], token);
                    if (!double.TryParse(result.Trim(), System.Globalization.CultureInfo.InvariantCulture, out seconds) || seconds <= 0)
                        throw new IOException("Não foi possível determinar a duração de " + Path.GetFileName(path));
                }
                var name = Path.GetFileName(path);
                parts.Add(new(name, position, seconds, $"/api/libraries/{library}/{id}/media/{Uri.EscapeDataString(name)}")); position += seconds;
            }
            var camera = (meta["Cameras"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => c["VideoFile"]?.ToString().StartsWith(group.Key + "_", StringComparison.OrdinalIgnoreCase) == true);
            tracks.Add(new(group.Key, camera?["Name"]?.ToString() ?? (group.Key == "audio" ? "Áudio externo" : group.Key == "video" ? "Câmara principal" : group.Key), group.Key == "audio" ? "audio" : "video", parts.ToArray()));
        }
        return tracks.ToArray();
    }
}
