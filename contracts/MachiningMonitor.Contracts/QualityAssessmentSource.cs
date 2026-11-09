// Module: QualityAssessmentSource.cs
// Defines whether quality was assessed live, during recording review, or automatically by the system.

using System.Text.Json.Serialization;

namespace MachiningMonitor.Contracts;

/// <summary>Identifies a quality assessment made live, during review, or automatically by the system.</summary>
/// <remarks>
/// The source describes how the assessment was entered, not its quality level.
/// System includes automatic changes based on AI output; ClassifiedBy can identify the component or model.
/// Unknown is a sentinel and must not be accepted for a quality assessment.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<QualityAssessmentSource>))]
public enum QualityAssessmentSource
{
    Unknown = 0,         // Unspecified assessment source; not valid for a quality assessment.
    LiveOperator = 1,    // An operator changed the quality rating during machining.
    RecordingReview = 2, // A reviewer changed the quality rating while analysing a recording.
    System = 3          // The system changed the quality rating automatically, for example using AI output.
}
