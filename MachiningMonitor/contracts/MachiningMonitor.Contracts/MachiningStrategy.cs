// Module: MachiningStrategy.cs
// Defines machining strategies shared by the Driver, simulator, and service.
using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Identifies a machining strategy. Null in the context means no strategy was supplied.</summary>
/// <remarks>Explicit identifiers are stable. Other represents a known strategy outside this list.</remarks>
[JsonConverter(typeof(NumericEnumJsonConverterFactory))]
public enum MachiningStrategy
{
    Unknown = 0,               // The machining strategy is not known.
    Roughing = 1,              // Bulk material removal, leaving stock for subsequent passes.
    SemiFinishing = 2,         // Preparation of uniform stock for the final finishing passes.
    Finishing = 3,             // Final passes to achieve the required dimensions and surface finish.
    RestMachining = 4,         // Removal of residual material left by previous tools or passes.
    AdaptiveClearing = 5,      // Roughing with a toolpath that adapts to maintain controlled tool engagement.
    TrochoidalMilling = 6,     // Milling with overlapping looping passes to limit radial engagement.
    HighFeedMilling = 7,       // Milling with shallow axial cuts and high feed rates.
    PlungeMilling = 8,         // Material removal primarily through axial plunges.
    FaceMilling = 9,           // Machining a planar face with a face milling toolpath.
    PocketMilling = 10,        // Clearing material inside an open or enclosed pocket.
    Contouring = 11,           // Following the profile or boundary of a workpiece.
    SlotMilling = 12,          // Machining slots or channels.
    ParallelFinishing = 13,    // Surface finishing with parallel raster passes.
    ZLevelFinishing = 14,      // Surface finishing with contour passes at constant Z levels.
    ScallopFinishing = 15,     // Surface finishing with passes spaced to control scallop height.
    PencilFinishing = 16,      // Finishing along internal corners and surface intersections.
    SpiralMachining = 17,      // Machining with a continuous spiral toolpath.
    RadialMachining = 18,      // Machining with radial passes around a common centre.
    SwarfMilling = 19,         // Machining a surface with the flank of the tool.
    FlowlineMachining = 20,    // Machining along the flow lines of a surface.
    Drilling = 21,             // Producing holes with a continuous axial drilling feed.
    PeckDrilling = 22,         // Drilling in depth increments with retractions to aid chip removal.
    Boring = 23,               // Enlarging or finishing an existing bore with a boring tool.
    Reaming = 24,              // Sizing and finishing an existing hole with a reamer.
    Tapping = 25,              // Producing an internal thread with a tap.
    ThreadMilling = 26,        // Producing a thread with a milling toolpath.
    Chamfering = 27,           // Producing a bevel on a workpiece edge.
    Deburring = 28,            // Removing burrs from machined edges.
    Turning = 29,              // Machining rotational surfaces with a turning tool.
    Grooving = 30,             // Producing grooves with a turning tool.
    Parting = 31,              // Cutting a workpiece off from the remaining stock.
    ThreadTurning = 32,        // Producing a thread with a turning tool.
    Other = 99                 // A known machining strategy outside the listed values.
}
