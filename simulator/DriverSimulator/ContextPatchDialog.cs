using System.Globalization;
using System.Reflection;
using System.Text.Json;
using MachiningMonitor.Contracts;
using MachiningMonitor.Core;

namespace DriverSimulator;

/// <summary>Edits selected context/tool fields without replacing unrelated machining values.</summary>
public sealed class ContextPatchDialog : Form
{
    public JsonElement Value { get; private set; }

    /// <summary>
    /// Pairs a nullable contract enum identifier with the readable label shown in the context patch
    /// editor.
    /// </summary>
    private sealed record EnumChoice(int? Value,string Label) { 

        /// <summary>
        /// Displays the enum choice label without changing the underlying contract identifier.
        /// </summary>
        public override string ToString()=>Value is {} number?number+" ("+Label+")":Label; }

    /// <summary>
    /// Builds an editor for the selected context/tool patch, initializing editable values from the
    /// current snapshot and any pending patch.
    /// </summary>
    public ContextPatchDialog(EventOccurrence occurrence,MachiningContext? context,JsonElement? previous)
    {
        Text=occurrence==EventOccurrence.ContextChanged?"Alteração do contexto":"Dados da ferramenta";
        ClientSize=new Size(680,520);MinimumSize=new Size(580,400);StartPosition=FormStartPosition.CenterParent;Font=new Font("Segoe UI",10);AutoScaleMode=AutoScaleMode.Dpi;
        var outer=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(16)};
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));outer.RowStyles.Add(new RowStyle(SizeType.Percent,100));outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.Controls.Add(new Label{Text="Marque apenas os campos a alterar. Os restantes valores serão preservados.",AutoSize=true},0,0);
        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true};var fields=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2};fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));scroll.Controls.Add(fields);outer.Controls.Add(scroll,0,1);
        var readers=new List<(CheckBox Selected,string Name,Func<object?> Read)>();
        var labels=new Dictionary<string,string>{["ProgramName"]="Programa",["ProgramPath"]="Caminho do programa",["MachineName"]="Nome da máquina",["Operator"]="Operador",["Work"]="Trabalho",["Part"]="Peça",["PartMaterial"]="Material da peça",["PartMaterialDesignation"]="Designação do material",["Operation"]="Operação",["Strategy"]="Estratégia",["Tool"]="Ferramenta",["ToolType"]="Tipo de ferramenta",["ToolTypeDesignation"]="Designação do tipo",["ToolMaterial"]="Material da ferramenta",["ToolMaterialDesignation"]="Designação do material da ferramenta",["ToolHeightMm"]="Altura da ferramenta (mm)",["ToolDiameterMm"]="Diâmetro da ferramenta (mm)",["ToolCornerRadiusMm"]="Raio de canto (mm)",["ToolTeethCount"]="Número de dentes",["ToolRemainingUsePercent"]="Vida restante (%)",["ToolUsageTimeAtProgramStartMinutes"]="Tempo inicial de utilização (min)",["ToolUsageTimeMinutes"]="Tempo de utilização (min)",["StockXYMm"]="Sobrematerial XY (mm)",["StockZMm"]="Sobrematerial Z (mm)",["IncrementXYMm"]="Incremento XY (mm)",["IncrementZMm"]="Incremento Z (mm)",["ProgrammedSpindleRpm"]="Rotação programada (RPM)",["SpindleOverridePercent"]="Ajuste da rotação (%)",["AdjustedSpindleRpm"]="Rotação ajustada (RPM)",["ProgrammedFeedMmPerMin"]="Avanço programado (mm/min)",["FeedOverridePercent"]="Ajuste do avanço (%)",["AdjustedFeedMmPerMin"]="Avanço ajustado (mm/min)",["ActualSpindleRpm"]="Rotação real (RPM)",["ActualFeedMmPerMin"]="Avanço real (mm/min)",["SPowerPercent"]="Potência S (%)",["WPowerPercent"]="Potência W (%)",["MachineState"]="Estado da máquina",["MachineActivity"]="Atividade da máquina",["Notes"]="Notas"};
        foreach(var property in typeof(MachiningContext).GetProperties()) {
            var name=JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            if(!EventValueRules.EditableField(occurrence,name))continue;
            JsonElement supplied=default;
            var existing=previous is {} saved&&saved.TryGetProperty(name,out supplied);
            object? initial=existing?supplied.Deserialize(property.PropertyType,MachiningContractJson.Options):context is null?null:property.GetValue(context);
            var selected=new CheckBox{Text=labels.GetValueOrDefault(property.Name,property.Name),AutoSize=true,Checked=existing,Anchor=AnchorStyles.Left};
            var type=Nullable.GetUnderlyingType(property.PropertyType)??property.PropertyType;Control input;Func<object?> read;
            if(type.IsEnum) {
                var combo=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList};combo.Items.Add(new EnumChoice(null,"Sem valor"));
                var options=(EnumOption[])typeof(ContractOptions).GetMethod(nameof(ContractOptions.Values))!.MakeGenericMethod(type).Invoke(null,[false])!;
                foreach(var option in options)combo.Items.Add(new EnumChoice(option.Value,option.Label));combo.SelectedIndex=0;
                if(initial is not null)for(var i=1;i<combo.Items.Count;i++)if(((EnumChoice)combo.Items[i]!).Value==Convert.ToInt32(initial))combo.SelectedIndex=i;
                input=combo;read=()=>((EnumChoice)combo.SelectedItem!).Value;
            } else {
                var text=new TextBox{Dock=DockStyle.Fill,Text=Convert.ToString(initial,CultureInfo.CurrentCulture)??""};input=text;
                read=()=>{if(type==typeof(string))return text.Text;if(string.IsNullOrWhiteSpace(text.Text))return null;
                    if(type==typeof(int)){if(int.TryParse(text.Text,out var integer))return integer;throw new ArgumentException("Indique um número inteiro em "+selected.Text+".");}
                    if((double.TryParse(text.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var number)||double.TryParse(text.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out number))&&double.IsFinite(number))return number;
                    throw new ArgumentException("Indique um número válido em "+selected.Text+".");};
            }
            input.Enabled=selected.Checked;input.AccessibleName=selected.Text;input.Margin=new Padding(3,5,3,5);selected.CheckedChanged+=(_,_)=>input.Enabled=selected.Checked;
            var row=fields.RowCount++;fields.Controls.Add(selected,0,row);fields.Controls.Add(input,1,row);readers.Add((selected,name,read));
        }
        var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};var save=new Button{Text="Aplicar",AutoSize=true};var cancel=new Button{Text="Cancelar",AutoSize=true,DialogResult=DialogResult.Cancel};buttons.Controls.Add(save);buttons.Controls.Add(cancel);outer.Controls.Add(buttons,0,2);Controls.Add(outer);AcceptButton=save;CancelButton=cancel;
        save.Click+=(_,_)=>{try{var values=readers.Where(r=>r.Selected.Checked).ToDictionary(r=>r.Name,r=>r.Read());var value=JsonSerializer.SerializeToElement(values,MachiningContractJson.Options);EventValueRules.Validate(occurrence,value);Value=value;DialogResult=DialogResult.OK;Close();}catch(ArgumentException error){MessageBox.Show(this,error.Message,"Valor do evento",MessageBoxButtons.OK,MessageBoxIcon.Information);}};
    }
}
