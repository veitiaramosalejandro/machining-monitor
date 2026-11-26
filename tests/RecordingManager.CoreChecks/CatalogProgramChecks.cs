using System.Text.Json.Nodes;
using MachiningMonitor.Core;
using MachiningMonitor.RecordingManager;

/// <summary>
/// Verifies that recording catalog program labels use ProgramName independently of work-order data.
/// </summary>
internal static class CatalogProgramChecks
{

    /// <summary>
    /// Exercises context and metadata program-name precedence, unknown legacy programs and read-only listing.
    /// </summary>
    public static void Run(Action<bool,string> check)
    {
        var temporary=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"catalog-program-"+Guid.NewGuid().ToString("N")));
        try
        {
            var options=new ManagerOptions();options.Resolve(temporary);
            var engine=new RecordingEngine(options.DataPath,options.FFmpegPath,options.ExtractedRecordingsPath,options.PowerShellPath);
            var catalog=new Catalog(options,engine);
            // Each fixture deliberately gives Work a different value from the actual CNC program.
            void Fixture(string name,string? program,string? metadataProgram,bool contextFile=true)
            {
                var folder=Path.Combine(options.RecordingsPath,name);Directory.CreateDirectory(folder);
                var context=new JsonObject{["Machine"]="CNC",["Work"]="ORDER-4096",["Operation"]="Milling"};
                if(program is not null)context["ProgramName"]=program;
                var metadata=new JsonObject{["StartTime"]="2026-11-26T00:00:00Z",["DurationSeconds"]=10,["Mode"]="VIDEO",["RecordingState"]="completed"};
                if(metadataProgram is not null)metadata["ProgramName"]=metadataProgram;
                if(contextFile)File.WriteAllText(Path.Combine(folder,"contexts.json"),new JsonObject{["contexts"]=new JsonArray(new JsonObject{["context"]=context})}.ToJsonString());
                else metadata["Context"]=context;
                File.WriteAllText(Path.Combine(folder,"metadata.json"),metadata.ToJsonString());
            }
            Fixture("context","PART.NC","OLDER.NC");Fixture("metadata"," ","META.NC");Fixture("legacy",null,null);Fixture("embedded","EMBEDDED.NC",null,false);
            var original=File.ReadAllText(Path.Combine(options.RecordingsPath,"context","contexts.json"));
            var rows=catalog.List("recordings").ToDictionary(e=>e.Name);
            check(rows["context"].Program=="PART.NC","Web catalog uses context ProgramName rather than Work");
            check(rows["metadata"].Program=="META.NC","Web catalog falls back to the explicit metadata ProgramName");
            check(rows["legacy"].Program=="","Missing legacy ProgramName never becomes the work order");
            check(rows["embedded"].Program=="EMBEDDED.NC","Embedded metadata contexts retain their program name");
            check(File.ReadAllText(Path.Combine(options.RecordingsPath,"context","contexts.json"))==original,"Listing leaves recording context and Work data unchanged");
        }
        finally
        {
            // Delete only the isolated fixture directory created by this test.
            if(Path.GetDirectoryName(temporary)==Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)&&Directory.Exists(temporary))Directory.Delete(temporary,true);
        }
    }
}
