using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Core;

namespace DriverSimulator;

/// <summary>Validates manually entered event values before they enter the persistent Driver outbox.</summary>
public static class EventValueRules
{
    private static readonly HashSet<string> MeasuredFields = new(StringComparer.OrdinalIgnoreCase) { "toolHeightMm", "toolDiameterMm", "toolCornerRadiusMm" };

    /// <summary>Restricts measurement edits to measurable geometry while preserving the other context editors.</summary>
    public static bool EditableField(EventOccurrence occurrence,string name) => MachiningContextReducer.AllowedPatchFields.Contains(name) && !name.Equals("qualityClassification",StringComparison.OrdinalIgnoreCase) &&
        (occurrence==EventOccurrence.ContextChanged || (occurrence==EventOccurrence.ToolMeasurement ? MeasuredFields.Contains(name) : name.StartsWith("tool",StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Identifies occurrences whose values are partial context/tool objects rather than scalar readings.
    /// </summary>
    public static bool Structured(EventOccurrence occurrence) => occurrence is EventOccurrence.ContextChanged or EventOccurrence.ToolChange or EventOccurrence.ToolMeasurement;

    /// <summary>
    /// Distinguishes editable event values from lifecycle and alarm boundaries whose values are supplied
    /// by their dedicated paths.
    /// </summary>
    public static bool HasValue(EventOccurrence occurrence) => occurrence is not (EventOccurrence.Unknown or EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted or EventOccurrence.AlarmRaised or EventOccurrence.AlarmCleared);

    /// <summary>
    /// Checks enum choices, reading ranges and allowed context/tool fields before a manually edited
    /// event is durably queued.
    /// </summary>
    public static void Validate(EventOccurrence occurrence, JsonElement value)
    {
        if (!HasValue(occurrence)) throw new ArgumentException("Este evento não permite introduzir um valor.");
        if (occurrence == EventOccurrence.QualityClassificationChanged) throw new ArgumentException("A classificação é enviada pelo dispositivo de classificação.");
        if (occurrence == EventOccurrence.MachineStateChanged) { if (!MachiningContextReducer.TryEnum<MachineState>(value,out _)) throw new ArgumentException("Selecione um estado válido."); return; }
        if (occurrence == EventOccurrence.MachineActivityChanged) { if (!MachiningContextReducer.TryEnum<MachineActivity>(value,out _)) throw new ArgumentException("Selecione uma atividade válida."); return; }
        if (Structured(occurrence)) {
            if (!MachiningContextReducer.ValidPatch(value) || value.EnumerateObject().Any(p=>!EditableField(occurrence,p.Name)))
                throw new ArgumentException("Preencha pelo menos um campo válido para este evento.");
            return;
        }
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number) || number < 0)
            throw new ArgumentException("Introduza um valor numérico não negativo.");
        if (occurrence is EventOccurrence.SpindleAdjusted or EventOccurrence.FeedAdjusted && number > 150)
            throw new ArgumentException("O ajuste deve estar entre 0 e 150%.");
    }
}
