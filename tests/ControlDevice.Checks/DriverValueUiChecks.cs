using System.Globalization;
using System.Text.Json;
using System.Windows.Forms;
using DriverSimulator;
using MachiningMonitor.Contracts;

/// <summary>
/// Verifies the actual Driver form controls for numeric, enum and context/tool event editing without
/// requiring a visible window.
/// </summary>
internal static class DriverValueUiChecks
{

    /// <summary>
    /// Builds the Driver controls under an isolated settings root and checks their values, layout and
    /// supported editable fields.
    /// </summary>
    public static Task Run(string root)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{
                Environment.SetEnvironmentVariable("DRIVERSIMULATOR_HOME",Path.Combine(root,"ui-settings"));
                System.Windows.Forms.Application.EnableVisualStyles();
                using var form=new SimulatorForm{Opacity=0,ShowInTaskbar=false};form.Show();
                var controls=Tree(form).ToArray();
                var editor=controls.OfType<EventValueEditor>().Single();
                var events=controls.OfType<ComboBox>().Single(c=>c.Items.Cast<object>().Any(v=>v.ToString()=="Alteração do estado da máquina"));
                void Select(string label)=>events.SelectedItem=events.Items.Cast<object>().Single(v=>v.ToString()==label);
                void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
                var work=controls.OfType<TextBox>().Single(c=>c.AccessibleName=="Trabalho");
                var program=controls.OfType<TextBox>().Single(c=>c.AccessibleName=="Programa");
                work.Text="ORDER-UI";program.Text="UI-PROGRAM.NC";
                Check(work.Parent is TableLayoutPanel workPanel&&workPanel.GetColumn(work)==workPanel.GetColumn(program)&&workPanel.GetRow(work)>workPanel.GetRow(program),"Driver has a separate aligned Work field");
                typeof(SimulatorForm).GetMethod("SaveSettings",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(form,null);
                var saved=SimulatorSettings.Load();Check(saved.Work=="ORDER-UI"&&saved.Program=="UI-PROGRAM.NC","Driver saves Work independently of ProgramName");
                Check(editor.Parent is TableLayoutPanel panel&&panel.GetColumn(editor)==1,"Driver value editor is attached to the actual event form");
                Select("Alteração do estado da máquina");var choices=editor.Controls.OfType<ComboBox>().Single();
                Check(choices.Visible&&choices.Items.Count==Enum.GetValues<MachineState>().Length,"Choosing state event displays its enum selector");
                choices.SelectedIndex=3;Check(editor.ReadValue()?.GetInt32()==3,"Chosen state is read from the visible event editor");
                Select("Alteração da atividade da máquina");Check(choices.Visible&&choices.Items.Count==Enum.GetValues<MachineActivity>().Length,"Choosing activity event changes the selector options");
                Select("Ajuste do avanço");var number=editor.Controls.OfType<TextBox>().Single();number.Text=123.5.ToString(CultureInfo.CurrentCulture);
                Check(number.Visible&&!choices.Visible&&editor.ReadValue()?.GetDouble()==123.5,"Choosing adjustment event displays and reads the numeric input");
                var current=new MachiningContext{MachineId=Guid.NewGuid(),ContextId=Guid.NewGuid(),DriverSessionId=Guid.NewGuid(),OccurredAtUtc=DateTimeOffset.UtcNow,Sequence=1,SpindleOverridePercent=135,FeedOverridePercent=75,ActualSpindleRpm=2400,ActualFeedMmPerMin=850,SPowerPercent=46,WPowerPercent=62,ToolUsageTimeMinutes=17.5};
                using(var contextPatch=new ContextPatchDialog(EventOccurrence.ContextChanged,current,JsonSerializer.SerializeToElement(new{work="PATCHED-WORK"})){Opacity=0,ShowInTaskbar=false}){
                    contextPatch.Show(form);
                    Check(Tree(contextPatch).OfType<CheckBox>().Any(c=>c.Text=="Trabalho"),"Driver context form exposes Work separately from ProgramName");
                    Tree(contextPatch).OfType<Button>().Single(b=>b.Text=="Aplicar").PerformClick();
                    Check(contextPatch.Value.GetProperty("work").GetString()=="PATCHED-WORK"&&!contextPatch.Value.TryGetProperty("programName",out _),"Editing Work does not change the program name");
                }
                foreach(var (occurrence,expected) in new[]{(EventOccurrence.SpindleAdjusted,135d),(EventOccurrence.FeedAdjusted,75d),(EventOccurrence.ActualSpindleSpeedChanged,2400d),(EventOccurrence.ActualFeedRateChanged,850d),(EventOccurrence.SPowerChanged,46d),(EventOccurrence.WPowerChanged,62d),(EventOccurrence.ToolUsageTimeChanged,17.5d)}){
                    editor.Configure(occurrence,current);Check(editor.ReadValue()?.GetDouble()==expected,"Editor prefills current value for "+occurrence);
                }
                editor.Configure(EventOccurrence.FeedAdjusted,current);number.Text="80";current.FeedOverridePercent=90;editor.UpdateCurrentContext(current);
                Check(editor.ReadValue()?.GetDouble()==80,"Incoming context preserves the value being edited");
                editor.Configure(EventOccurrence.FeedAdjusted,current);Check(editor.ReadValue()?.GetDouble()==90,"Selecting the event again uses the latest current value");
                Select("Medição da ferramenta");Check(editor.Controls.OfType<Button>().Single().Visible&&!number.Visible,"Choosing tool measurement displays the field editor button");
                using(var patch=new ContextPatchDialog(EventOccurrence.ToolMeasurement,null,JsonSerializer.SerializeToElement(new{toolHeightMm=45.75})){Opacity=0,ShowInTaskbar=false}){
                    patch.Show(form);
                    Check(Tree(patch).OfType<CheckBox>().Select(c=>c.Text).ToHashSet().SetEquals(new[]{"Altura da ferramenta (mm)","Diâmetro da ferramenta (mm)","Raio de canto (mm)"}),"Tool measurement editor contains only height, diameter and corner radius");
                    Tree(patch).OfType<Button>().Single(b=>b.Text=="Aplicar").PerformClick();
                    Check(patch.Value.GetProperty("toolHeightMm").GetDouble()==45.75,"Tool field dialog applies the entered measurement");
                }
                Select("Início de execução");Check(editor.ReadValue() is null&&!number.Visible&&!choices.Visible,"Lifecycle event shows no manual value input");
                form.Close();done.TrySetResult();
            }catch(Exception error){done.TrySetException(error);}
        });thread.IsBackground=true;thread.SetApartmentState(ApartmentState.STA);thread.Start();return done.Task;
    }

    /// <summary>
    /// Enumerates a control and all descendants so assertions can locate the real nested editors.
    /// </summary>
    private static IEnumerable<Control> Tree(Control root)
    {
        yield return root;foreach(Control child in root.Controls)foreach(var nested in Tree(child))yield return nested;
    }
}
