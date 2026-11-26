using System.Globalization;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Core;

namespace DriverSimulator;

/// <summary>Offers the same scalar, enum and context-patch value types as the recording editor.</summary>
public sealed class EventValueEditor : TableLayoutPanel
{
    private readonly TextBox number = new() { Dock = DockStyle.Fill, AccessibleName = "Valor do evento" };
    private readonly ComboBox choice = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Valor do evento" };
    private readonly Button edit = new() { Text = "Editar campos…", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label hint = new() { AutoSize = true, MaximumSize = new Size(470,0) };
    private EventOccurrence occurrence;
    private MachiningContext? snapshot;
    private JsonElement? patch;
    private bool configuring,dirty;

    /// <summary>
    /// Pairs a concrete enum identifier with the display text used by the event-value selector.
    /// </summary>
    private sealed record Option(int Value,string Label) { 

        /// <summary>
        /// Returns the readable event-value option label for the selection control.
        /// </summary>
        public override string ToString() => Value+" ("+Label+")"; }

    /// <summary>
    /// Creates the controls used to edit numeric, enum and structured event values.
    /// </summary>
    public EventValueEditor()
    {
        AutoSize=true;Dock=DockStyle.Top;ColumnCount=1;
        Controls.Add(number,0,0);Controls.Add(choice,0,1);Controls.Add(edit,0,2);Controls.Add(hint,0,3);
        number.TextChanged+=(_,_)=>{if(!configuring)dirty=true;};
        choice.SelectedIndexChanged+=(_,_)=>{if(!configuring)dirty=true;};
        edit.Click+=(_,_)=>{var previousDirty=dirty;dirty=true;using var dialog=new ContextPatchDialog(occurrence,snapshot,patch);if(dialog.ShowDialog(FindForm())==DialogResult.OK){patch=dialog.Value;hint.Text=patch.Value.EnumerateObject().Count()+" campo(s) preenchido(s).";}else dirty=previousDirty;};
    }

    /// <summary>
    /// Selects the appropriate editor for an occurrence and initializes its value from the current
    /// machining context.
    /// </summary>
    public void Configure(EventOccurrence selected,MachiningContext? current)
    {
        configuring=true;
        occurrence=selected;snapshot=current;patch=null;
        var structured=EventValueRules.Structured(selected);
        var enumeration=selected is EventOccurrence.MachineStateChanged or EventOccurrence.MachineActivityChanged;
        number.Visible=EventValueRules.HasValue(selected)&&!structured&&!enumeration;
        choice.Visible=enumeration;edit.Visible=structured;
        choice.Items.Clear();
        var options=selected==EventOccurrence.MachineStateChanged?ContractOptions.Values<MachineState>():ContractOptions.Values<MachineActivity>();
        foreach(var item in options)choice.Items.Add(new Option(item.Value,item.Label));
        if(choice.Items.Count>0)choice.SelectedIndex=0;
        if(selected==EventOccurrence.MachineStateChanged&&current?.MachineState is {} state)choice.SelectedIndex=Array.FindIndex(options,o=>o.Value==(int)state);
        if(selected==EventOccurrence.MachineActivityChanged&&current?.MachineActivity is {} activity)choice.SelectedIndex=Array.FindIndex(options,o=>o.Value==(int)activity);
        double? currentNumber=selected switch {
            EventOccurrence.SpindleAdjusted=>current?.SpindleOverridePercent??100,
            EventOccurrence.FeedAdjusted=>current?.FeedOverridePercent??100,
            EventOccurrence.ActualSpindleSpeedChanged=>current?.ActualSpindleRpm,
            EventOccurrence.ActualFeedRateChanged=>current?.ActualFeedMmPerMin,
            EventOccurrence.SPowerChanged=>current?.SPowerPercent,
            EventOccurrence.WPowerChanged=>current?.WPowerPercent,
            EventOccurrence.ToolUsageTimeChanged=>current?.ToolUsageTimeMinutes,
            _=>null };
        number.Text=currentNumber?.ToString(CultureInfo.CurrentCulture)??"";
        hint.Text=selected switch {
            EventOccurrence.SpindleAdjusted or EventOccurrence.FeedAdjusted=>"Percentagem entre 0 e 150%; 100% corresponde ao valor programado.",
            EventOccurrence.ActualSpindleSpeedChanged=>"Rotação real em RPM.",
            EventOccurrence.ActualFeedRateChanged=>"Avanço real em mm/min.",
            EventOccurrence.SPowerChanged or EventOccurrence.WPowerChanged=>"Potência em percentagem.",
            EventOccurrence.ToolUsageTimeChanged=>"Tempo de utilização em minutos.",
            _=>structured?"Preencha os campos a alterar.":enumeration?"Selecione o valor a enviar.":"O valor é definido automaticamente para este evento." };
        dirty=false;configuring=false;
    }

    /// <summary>Refreshes untouched defaults while preserving an edit already in progress.</summary>
    public void UpdateCurrentContext(MachiningContext current)
    {
        snapshot=current;
        if(!dirty)Configure(occurrence,current);
    }

    /// <summary>
    /// Validates the active editor and returns the typed JSON value to send, using null for value-free
    /// events.
    /// </summary>
    public JsonElement? ReadValue()
    {
        if(!EventValueRules.HasValue(occurrence))return null;
        JsonElement value;
        if(EventValueRules.Structured(occurrence))value=patch??throw new ArgumentException("Utilize Editar campos para preencher o valor do evento.");
        else if(occurrence is EventOccurrence.MachineStateChanged or EventOccurrence.MachineActivityChanged)value=JsonSerializer.SerializeToElement(((Option?)choice.SelectedItem??throw new ArgumentException("Selecione um valor.")).Value);
        else {
            if(!double.TryParse(number.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var parsed)&&!double.TryParse(number.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out parsed))throw new ArgumentException("Introduza um valor numérico válido.");
            value=JsonSerializer.SerializeToElement(parsed);
        }
        EventValueRules.Validate(occurrence,value);return value;
    }
}
