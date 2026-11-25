using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

var root = Directory.GetCurrentDirectory();
while (!File.Exists(Path.Combine(root,"MachiningMonitor.slnx"))) root = Directory.GetParent(root)?.FullName ?? throw new Exception("Solution not found.");
var files = Directory.GetFiles(Path.Combine(root,"MachiningMonitor.RecordingManager"),"*.cs",SearchOption.TopDirectoryOnly)
    .Concat(Directory.GetFiles(Path.Combine(root,"MachiningMonitor.Core"),"*.cs",SearchOption.AllDirectories).Where(p=>!p.Contains(Path.DirectorySeparatorChar+"obj"+Path.DirectorySeparatorChar)&&!p.Contains(Path.DirectorySeparatorChar+"bin"+Path.DirectorySeparatorChar)))
    .Concat(new[]{"contracts/MachiningMonitor.Contracts/PlaybackAnalysisRequest.cs","service/MachiningMonitor.Service/ContextProjection.cs","service/MachiningMonitor.Service/AnalysisCoordinator.cs","service/MachiningMonitor.Service/Recording/RecordingArtifacts.cs"}.Select(p=>Path.Combine(root,p))).ToArray();
var summaries = new Dictionary<string,string>
{
    ["Catalog"]="Resolves recording libraries and media files within validated filesystem boundaries.",
    ["RecordingEntry"]="Describes one recording row displayed in a library.", ["MediaPart"]="Describes one playable file and its position on a continuous recording timeline.",
    ["MediaTrack"]="Groups ordered segments belonging to one camera or external audio source.",
    ["ManagerOptions"]="Configures the independent RecordingManager host and its recording workspace.",
    ["Resolve"]="Resolves configured workspace and tool paths and creates the required local directories.",
    ["Root"]="Returns the configured filesystem root for a recognized recording library.",
    ["Encode"]="Creates an opaque URL-safe recording identifier from a directory name.",
    ["Folder"]="Resolves a direct recording child and rejects invalid names and linked ancestors.",
    ["CheckName"]="Rejects reserved or unsafe recording names before filesystem operations.",
    ["ReservedName"]="Matches reserved Windows device names that cannot identify recording directories.",
    ["CheckLinks"]="Rejects directory paths containing junctions or symbolic links in their ancestry.",
    ["CheckTree"]="Rejects linked files or directories anywhere inside a recording tree.",
    ["ReadObject"]="Reads a UTF-8 JSON object while accepting a legacy byte-order mark.",
    ["Number"]="Reads a finite invariant numeric value from a JSON field.",
    ["Duration"]="Reads recording duration from numeric or legacy clock-formatted metadata.",
    ["Active"]="Detects metadata indicating that a recording writer is still active.",
    ["RequireWritable"]="Rejects unsafe recording trees and changes to recordings that are still in progress.",
    ["List"]="Builds a sorted catalog from accessible recording directories.",
    ["MediaName"]="Matches the supported camera and external audio recording filenames.",
    ["MediaFile"]="Resolves a validated regular media file inside the selected recording.",
    ["Revision"]="Hashes editable recording documents for optimistic concurrency checks.",
    ["CheckRevision"]="Rejects writes when recording documents changed since the editor loaded them.",
    ["Tracks"]="Discovers ordered camera and audio segments and probes their playable durations.",
    ["Processes"]="Runs redirected media and compatibility processes with bounded cancellation cleanup.",
    ["Run"]="Executes the requested operation and returns its captured result after checking process completion.",
    ["RecordingEngine"]="Hosts the single shared v366 compatibility adapter for recording file operations.",
    ["Jobs"]="Queues bounded recording work and exposes completion, failure, and cancellation state.",
    ["ManagerJob"]="Stores progress and the final result of one queued recording operation.",
    ["Start"]="Validates and starts the requested operation while preserving its session or work identity.",
    ["Execute"]="Runs one queued operation and records its terminal state while releasing its execution slot.",
    ["Cancel"]="Requests cancellation of an identified recording operation.",
    ["ServiceAnalysisClient"]="Sends playback commands exclusively to the Service HTTPS API.",
    ["Playback"]="Submits the shared playback request to the existing Service endpoint.",
    ["Post"]="Posts an authenticated HTTPS command and requires a successful Service response.",
    ["Stop"]="Stops the identified analysis session and revokes its manager-owned audio resources.",
    ["Dispose"]="Releases the resources owned by this instance.",
    ["AnalysisSessions"]="Owns playback audio publication and the bounded HTTPS analysis request lifecycle.",
    ["AnalysisSession"]="Stores one playback session without owning a direct connection to the Analyzer.",
    ["AnalysisSettings"]="Carries Service connection and manager-owned audio publication settings.",
    ["AnalysisPosition"]="Carries the current player position, manual pause state, and projected context.",
    ["UsesFolder"]="Reports whether an analysis session is currently reading the supplied recording.",
    ["Status"]="Returns the status of an analysis session belonging to the authenticated browser session.",
    ["Get"]="Resolves a session only when its browser owner matches the requesting identity.",
    ["Hash"]="Produces the MediaMTX credential hash used in transient publication configuration.",
    ["Launch"]="Starts a tracked media process and drains its redirected diagnostic streams.",
    ["WriteLists"]="Builds validated FFmpeg input lists for the requested playback audio sources.",
    ["StartEncoder"]="Publishes audio at the selected position, speed, and manual pause state.",
    ["Update"]="Retains the latest player snapshot and renews browser activity without waiting for analysis.",
    ["ExecuteAsync"]="Maintains active sessions and releases their resources during host shutdown.",
    ["Advance"]="Advances the existing state through one validated command while preserving retry identity.",
    ["Kill"]="Terminates an owned media process and disposes its process handle.",
    ["ProcessOwner"]="Tracks Windows media children so they cannot survive an unexpected manager exit.",
    ["Track"]="Associates a child process with the manager-owned kill-on-close Windows job.",
    ["Create"]="Creates the Windows job handle and enables child termination when that handle closes.",
    ["Close"]="Closes the owned process job after application shutdown.",
    ["BasicLimits"]="Represents the native Windows job basic limit layout.",
    ["IoCounters"]="Represents the native Windows job I/O counter layout.",
    ["ExtendedLimits"]="Represents the native Windows job extended limit layout.",
    ["CreateJobObject"]="Creates a native Windows job object.",
    ["SetInformationJobObject"]="Applies native job limits using the supplied structure size.",
    ["AssignProcessToJobObject"]="Associates a native process handle with the selected Windows job.",
    ["MachiningContextReducer"]="Applies canonical occurrence rules shared by the Service and recording playback.",
    ["ValidPatch"]="Checks that a partial context contains only supported fields and valid contract values.",
    ["TryEnum"]="Reads a defined contract enum from a named or numeric JSON value.",
    ["PlaybackContextMapper"]="Maps legacy or projected recording snapshots to the shared analysis context contract.",
    ["ValidGuid"]="Checks whether a JSON field identifies a non-empty GUID.",
    ["Find"]="Finds a nested JSON field with case-insensitive contract property matching.",
    ["Material"]="Preserves legacy designations while normalizing the associated material or tool enum.",
    ["LoginRequest"]="Carries the local manager access key for browser session creation.",
    ["RenameRequest"]="Carries a replacement directory name and the editor's expected recording revision.",
    ["DeleteRequest"]="Carries the explicit recording-name confirmation and expected revision for recoverable removal.",
    ["SaveRequest"]="Carries editable recording data and its optimistic concurrency revision.",
    ["Program"]="Provides the independent HTTPS application entry point.",
    ["PlaybackAnalysisRequest"]="Defines the single shared Manager-to-Service playback analysis command.",
    ["Prepare"]="Checks the configured playback analysis channels without starting a recording session.",
    ["Channel"]="Resolves the serialized Analyzer connection owned exclusively by the Service.",
    ["Send"]="Sends an ordered analysis command through the Service-owned channel.",
    ["ConfigurationChanged"]="Cancels obsolete playback preparation after analysis configuration changes.",
    ["Driver"]="Processes a Driver notification while preserving the active analysis session identity.",
    ["Session"]="Stores Service-owned analysis routing and session lifecycle state.",
    ["RecordingArtifacts"]="Exports recording metadata and event history from the Service journal.",
    ["Synchronization"]="Stores the audio and video offsets associated with a recording export.",
    ["Files"]="Lists recording files matching the requested capture pattern.",
    ["Json"]="Publishes a recording JSON artifact using the existing atomic-write convention."
};
var missing = new HashSet<string>(); var count=0;
foreach(var file in files)
{
    var text=File.ReadAllText(file);
    if(!args.Contains("--fix"))
    {
        var lines=text.Replace("\r\n","\n").Split('\n');
        for(var index=1;index<lines.Length;index++)if(lines[index].TrimStart().StartsWith("/// <summary>")&&!string.IsNullOrWhiteSpace(lines[index-1]))throw new Exception(file+" requires a blank line before summary at line "+(index+1));
    }
    var syntax=CSharpSyntaxTree.ParseText(text).GetRoot();
    var additions=new List<(int Position,string Text)>();
    foreach(var member in syntax.DescendantNodes().Where(node=>node is BaseTypeDeclarationSyntax or BaseMethodDeclarationSyntax))
    {
        count++;
        if(member.GetLeadingTrivia().Any(trivia=>trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)))continue;
        var name=member switch {BaseTypeDeclarationSyntax type=>type.Identifier.ValueText,MethodDeclarationSyntax method=>method.Identifier.ValueText,ConstructorDeclarationSyntax ctor=>ctor.Identifier.ValueText,_=>""};
        if(name.Length==0)continue;
        var lineStart=text.LastIndexOf('\n',Math.Max(0,member.SpanStart-1))+1;
        var indent=new string(text[lineStart..].TakeWhile(c=>c is ' ' or '\t').ToArray());
        var description=summaries.GetValueOrDefault(name);
        if(description is null)
        {
            missing.Add(name);
            var words=Regex.Replace(name,"(?<=[a-z0-9])([A-Z])"," $1").ToLowerInvariant();
            description=member is BaseTypeDeclarationSyntax?"Provides "+words+" behavior for the recording compatibility layer.":"Performs the "+words+" operation for the owning recording component.";
        }
        additions.Add((lineStart,indent+"/// <summary>"+description+"</summary>"+Environment.NewLine));
    }
    if(args.Contains("--fix"))
    {
        foreach(var addition in additions.OrderByDescending(item=>item.Position))text=text.Insert(addition.Position,addition.Text);
        var lines=text.Replace("\r\n","\n").Split('\n');var formatted=new List<string>();
        foreach(var line in lines){if(line.TrimStart().StartsWith("/// <summary>")&&formatted.Count>0&&!string.IsNullOrWhiteSpace(formatted[^1]))formatted.Add("");formatted.Add(line);}
        File.WriteAllText(file,string.Join(Environment.NewLine,formatted));
    }
    else if(additions.Count>0)throw new Exception(file+" is missing "+additions.Count+" class or method summaries.");
}
Console.WriteLine("Checked "+count+" class/method declarations in "+files.Length+" files.");
if(missing.Count>0)Console.WriteLine("New summaries requiring editorial review: "+string.Join(", ",missing.Order()));
