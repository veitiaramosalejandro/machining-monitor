// Module: ToolType.cs
// Defines the primary machining tool types shared by the Driver and the service.

using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Identifies the primary tool type, independently of its cutting material.</summary>
/// <remarks>Use ToolTypeDesignation for the specific tool description.</remarks>
[JsonConverter(typeof(JsonStringEnumConverter<ToolType>))]
public enum ToolType
{
    Unknown = 0,        // The tool type is not known.
    EndMill = 1,        // An end mill not classified as a ball-nose end mill.
    FaceMill = 2,       // A face milling cutter.
    BallNoseEndMill = 3, // An end mill with a rounded, ball-shaped cutting end.
    Drill = 4,          // A drill used to produce holes.
    Reamer = 5,         // A reamer used to size or finish an existing hole.
    Tap = 6,            // A tap used to produce an internal thread.
    ThreadMill = 7,     // A milling cutter used to produce a thread.
    BoringTool = 8,     // A tool used to enlarge or finish an existing bore.
    TurningTool = 9,    // A general turning tool not classified under a more specific listed type.
    GroovingTool = 10,  // A tool used to machine grooves.
    PartingTool = 11,   // A tool used to cut off a workpiece.
    ThreadingTool = 12, // A single-point tool used to cut a thread.
    ChamferMill = 13,   // A milling cutter used to produce chamfers.
    Countersink = 14,   // A tool used to produce a conical recess at a hole entrance.
    Saw = 15,          // A saw or slitting cutter used to cut material.
    GrindingWheel = 16, // An abrasive wheel used for grinding.
    Other = 99          // A known type outside the list; provide its description separately.
}
