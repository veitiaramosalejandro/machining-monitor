// Module: ToolMaterial.cs
// Defines cutting-material families for tools and inserts, independently of holders and coatings.

using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Identifies the cutting material of the tool or insert, rather than its holder or coating.</summary>
/// <remarks>Use ToolMaterialDesignation for the exact grade or original designation.</remarks>
[JsonConverter(typeof(JsonStringEnumConverter<ToolMaterial>))]
public enum ToolMaterial
{
    Unknown = 0,               // The cutting material is not known.
    HighSpeedSteel = 1,         // High-speed steel (HSS), without a separately identified cobalt grade.
    CobaltHighSpeedSteel = 2,   // A cobalt-alloyed high-speed steel grade (HSS-Co).
    CementedCarbide = 3,        // Cemented carbide, including solid-carbide tools and carbide inserts.
    Cermet = 4,                 // A ceramic-metal composite cutting material classified as cermet.
    Ceramic = 5,                // A ceramic cutting material.
    CubicBoronNitride = 6,      // Cubic boron nitride (CBN), including polycrystalline CBN cutting tips.
    PolycrystallineDiamond = 7, // Polycrystalline diamond (PCD).
    SingleCrystalDiamond = 8,  // Single-crystal diamond, natural or synthetic.
    Other = 99                  // A known material outside the list; provide its designation separately.
}
