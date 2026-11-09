// Module: QualityClassification.cs
// Defines stable quality transport identifiers; localized interface labels are documented separately.

using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>
/// Defines machining quality, from unclassified (0) to excellent (5),
/// for assessments supplied by an operator, a reviewer, or the system.
/// </summary>
/// <remarks>
/// Null in an event means no quality rating was supplied;
/// Unclassified is an explicit value and must not be treated as a missing field.
/// Member names are transport identifiers; localized user-facing labels are defined separately.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<QualityClassification>))]
public enum QualityClassification
{
    Unclassified = 0,  // No quality assessment has been assigned, or the rating has been explicitly cleared.
    VeryPoor = 1,      // The assessed machining quality shows severe defects or pronounced instability.
    Poor = 2,          // The assessed machining quality shows clear problems requiring correction.
    Acceptable = 3,    // The assessed machining quality is satisfactory, with some irregularities.
    Good = 4,          // The assessed machining quality is good, with stable machining and a good finish.
    Excellent = 5      // The assessed machining quality is excellent, with very stable machining and a uniform finish.
}
