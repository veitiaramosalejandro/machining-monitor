// File-driven sample data is separate from transport/lifecycle code in Program.cs.
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Core;

namespace CompleteDriverUsage;

/// <summary>
/// Defines the editable sequence description and ordered event entries loaded from events.json.
/// </summary>
internal sealed class EventSequence
{

    /// <summary>
    /// Developer-facing explanation of the scenario file; it is not sent as machining data.
    /// </summary>
    public string Description { get; set; } = "";

    /// <summary>
    /// Event entries in playback order, including declared start/end status companions and disabled
    /// alternatives.
    /// </summary>
    public List<ScenarioEvent> Events { get; set; } = [];
}

/// <summary>
/// Describes an enabled event, its typed value and the delay before it; description is documentation
/// rather than a transport field.
/// </summary>
/// <remarks>
/// The first and last state/activity entries declare SDK-generated companions. Their delays must be
/// zero; playback consumes each boundary triple in one atomic SDK operation to avoid duplicate status
/// events.
/// </remarks>
internal sealed class ScenarioEvent
{

    /// <summary>
    /// Stable EventOccurrence identifier; templates use numbers, while legacy names remain readable.
    /// </summary>
    public EventOccurrence Occurrence { get; set; }

    /// <summary>
    /// Includes this entry in playback when true; a disabled entry adds neither an event nor a delay.
    /// </summary>
    public bool Enabled { get; set; } = true;
    // Delay BEFORE this event, after acceptance of the preceding event/batch.

    /// <summary>
    /// Wait in seconds before this event after the preceding accepted event/batch; lifecycle status
    /// companions require zero.
    /// </summary>
    public double DelaySeconds { get; set; } = 3;

    /// <summary>
    /// Occurrence-specific scalar or partial context value; the start placeholder is replaced by the
    /// separate initial context and end/alarm values are null.
    /// </summary>
    public JsonElement? Value { get; set; }

    /// <summary>
    /// Optional Driver notes sent with ordinary events; SDK lifecycle operations generate their own
    /// boundary notes.
    /// </summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Developer-facing explanation retained in the JSON file; it is neither printed during playback nor
    /// sent as event data.
    /// </summary>
    public string? Description { get; set; }
}

/// <summary>
/// Combines a complete initial context template with a validated sequence whose boundary triples are
/// consumed once by the SDK.
/// </summary>
internal sealed record ExampleScenario(MachiningContext Context, IReadOnlyList<ScenarioEvent> Events)
{

    /// <summary>
    /// Parses both data files and validates the enabled start/end triples and ordinary values before any
    /// execution is sent.
    /// </summary>
    public static ExampleScenario Load(ExampleSettings settings)
    {
        T Read<T>(string file, JsonSerializerOptions options)
        {
            try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file), options) ?? throw new JsonException("Expected a JSON object."); }
            catch (JsonException error) { throw new ArgumentException("Invalid JSON in " + file + ": " + error.Message); }
        }
        var context = Read<MachiningContext>(settings.ContextFile, MachiningContractJson.Options);
        if (context.SchemaVersion != 6 || context.Simulation is not (0 or 1))
            throw new ArgumentException("context.json requires schemaVersion 6 and simulation 0 or 1.");
        var sequence = Read<EventSequence>(settings.EventsFile, ExampleConsole.FileJson);
        if (sequence.Events is null) throw new ArgumentException("events.json requires an events array.");
        foreach (var entry in sequence.Events)
        {
            if (entry is null) throw new ArgumentException("events.json cannot contain a null event.");
            if (!Enum.IsDefined(entry.Occurrence) || entry.Occurrence == EventOccurrence.Unknown)
                throw new ArgumentException("events.json requires a defined occurrence name or number.");
            if (!double.IsFinite(entry.DelaySeconds) || entry.DelaySeconds < 0 || entry.DelaySeconds > 86400)
                throw new ArgumentException("delaySeconds must be a finite number from 0 to 86400.");
        }
        var events = sequence.Events.Where(e => e.Enabled).ToList();
        if (events.Count < 6) throw new ArgumentException("Enable the three start events and three end events in events.json.");
        bool Status(int index, EventOccurrence occurrence, int value) => events[index].Occurrence == occurrence &&
            events[index].Value is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var actual) && actual == value && events[index].DelaySeconds == 0;
        bool NullValue(ScenarioEvent entry) => entry.Value is null || entry.Value.Value.ValueKind == JsonValueKind.Null;
        if (events[0].Occurrence != EventOccurrence.ExecutionStarted || !NullValue(events[0]) ||
            !Status(1, EventOccurrence.MachineStateChanged, (int)MachineState.Running) ||
            !Status(2, EventOccurrence.MachineActivityChanged, (int)MachineActivity.Machining))
            throw new ArgumentException("First enabled events must be ExecutionStarted (value null: loaded from context.json), MachineStateChanged=2 and MachineActivityChanged=3; companion delays must be zero.");
        var end = events[^3];
        if (end.Occurrence is not (EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted) || !NullValue(end) ||
            !Status(events.Count - 2, EventOccurrence.MachineStateChanged, (int)MachineState.Idle) ||
            !Status(events.Count - 1, EventOccurrence.MachineActivityChanged, (int)MachineActivity.Idle))
            throw new ArgumentException("Last enabled events must be ExecutionCompleted OR ExecutionAborted (value null), MachineStateChanged=1 and MachineActivityChanged=1; companion delays must be zero.");
        if (settings.Abort) end.Occurrence = EventOccurrence.ExecutionAborted;
        // The SDK generates the four boundary status events atomically. Their entries
        // declare and validate the intended sequence; Program.cs consumes each triple
        // as ONE SDK operation rather than sending its two companions twice.
        foreach (var entry in events.Skip(3).Take(events.Count - 6)) ValidateValue(entry);
        return new(context, events);
    }

    /// <summary>
    /// Rejects unsupported Driver occurrences, invalid readings and unsafe context/tool patches before
    /// they reach the durable outbox.
    /// </summary>
    private static void ValidateValue(ScenarioEvent entry)
    {
        var occurrence = entry.Occurrence;
        var value = entry.Value;
        bool NullValue() => value is null || value.Value.ValueKind == JsonValueKind.Null;
        if (occurrence is EventOccurrence.ExecutionStarted or EventOccurrence.ExecutionCompleted or EventOccurrence.ExecutionAborted)
            throw new ArgumentException("Lifecycle boundaries belong only in the first/last triple of events.json.");
        if (occurrence == EventOccurrence.QualityClassificationChanged)
            throw new ArgumentException("QualityClassificationChanged belongs to the independent classification device, not the Driver.");
        if (occurrence is EventOccurrence.AlarmRaised or EventOccurrence.AlarmCleared)
        { if (!NullValue()) throw new ArgumentException(occurrence + " requires value null."); return; }
        if (occurrence == EventOccurrence.MachineStateChanged && MachiningContextReducer.TryEnum<MachineState>(value, out _)) return;
        if (occurrence == EventOccurrence.MachineActivityChanged && MachiningContextReducer.TryEnum<MachineActivity>(value, out _)) return;
        if (occurrence is EventOccurrence.ContextChanged or EventOccurrence.ToolChange or EventOccurrence.ToolMeasurement)
        {
            if (value is not { } patch || !MachiningContextReducer.ValidPatch(patch) || patch.EnumerateObject().Any(p =>
                p.Name.Equals("qualityClassification", StringComparison.OrdinalIgnoreCase) ||
                (occurrence == EventOccurrence.ToolChange && !p.Name.StartsWith("tool", StringComparison.OrdinalIgnoreCase)) ||
                (occurrence == EventOccurrence.ToolMeasurement && p.Name is not ("toolHeightMm" or "toolDiameterMm" or "toolCornerRadiusMm"))))
                throw new ArgumentException("Invalid partial context/tool value for " + occurrence + ".");
            return;
        }
        if (occurrence is EventOccurrence.MachineStateChanged or EventOccurrence.MachineActivityChanged)
            throw new ArgumentException("Choose a defined enum value for " + occurrence + ".");
        if (value is not { ValueKind: JsonValueKind.Number } number || !number.TryGetDouble(out var reading) || !double.IsFinite(reading) || reading < 0 ||
            (occurrence is EventOccurrence.SpindleAdjusted or EventOccurrence.FeedAdjusted && reading > 150) ||
            (occurrence is EventOccurrence.SPowerChanged or EventOccurrence.WPowerChanged && reading > 100))
            throw new ArgumentException("Invalid numeric value for " + occurrence + ".");
    }
}
