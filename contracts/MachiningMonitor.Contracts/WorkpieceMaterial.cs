// Module: WorkpieceMaterial.cs
// Defines workpiece material families while allowing exact grades to be stored separately.

using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Identifies the workpiece material family, independently of its exact grade.</summary>
/// <remarks>Use PartMaterialDesignation for the exact grade or original material name.</remarks>
[JsonConverter(typeof(JsonStringEnumConverter<WorkpieceMaterial>))]
public enum WorkpieceMaterial
{
    Unknown = 0,        // The workpiece material is not known.
    Steel = 1,          // Steel not classified as stainless steel.
    StainlessSteel = 2, // Stainless steel.
    CastIron = 3,       // Cast iron, including grey and ductile grades.
    Aluminium = 4,      // Aluminium or an aluminium-based alloy.
    Copper = 5,         // Copper or a copper alloy not classified as brass or bronze.
    Brass = 6,          // A copper-zinc alloy classified as brass.
    Bronze = 7,         // A copper alloy classified as bronze.
    Titanium = 8,       // Titanium or a titanium-based alloy.
    NickelAlloy = 9,    // A nickel-based alloy.
    CobaltAlloy = 10,   // A cobalt-based alloy.
    Magnesium = 11,     // Magnesium or a magnesium-based alloy.
    Zinc = 12,          // Zinc or a zinc-based alloy.
    Polymer = 13,       // A plastic or other polymer material.
    Composite = 14,     // A composite material, such as a fibre-reinforced polymer.
    Ceramic = 15,       // A ceramic workpiece material.
    Graphite = 16,      // A graphite workpiece material.
    Wood = 17,          // Wood or a wood-based material.
    Other = 99          // A known material outside the list; provide its designation separately.
}
