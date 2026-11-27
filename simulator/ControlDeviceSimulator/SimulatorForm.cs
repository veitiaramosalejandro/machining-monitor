using MachiningMonitor.Contracts;

namespace ControlDeviceSimulator;

/// <summary>
/// Hosts the control device&apos;s connection settings, current quality-classification controls and
/// distinctly labelled event/context reception log.
/// </summary>
public sealed class SimulatorForm : Form
{
    private readonly TextBox address=new(){Dock=DockStyle.Fill}, machine=new(){Dock=DockStyle.Fill}, machineName=new(){Dock=DockStyle.Fill}, key=new(){Dock=DockStyle.Fill,UseSystemPasswordChar=true};
    private readonly ComboBox quality=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly TextBox notes=new(){Dock=DockStyle.Fill,Multiline=true,Height=56,ScrollBars=ScrollBars.Vertical};
    private readonly TextBox log=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Color.White};
    private readonly Label status=new(){Text="A ligar ao serviço…",AutoSize=true,ForeColor=Color.FromArgb(0,110,100)};
    private readonly Label information=new(){Text="Aguarde uma execução ativa na CNC.",AutoSize=true};
    private readonly Button send=new(){Text="Enviar evento",AutoSize=true,Padding=new Padding(12,6,12,6),Enabled=false};
    private readonly System.Windows.Forms.Timer saveTimer=new(){Interval=600};
    private ControlDeviceSession? session;
    private bool busy,loading=true;
    private string? fingerprint;

    /// <summary>
    /// Associates a quality classification identifier with its Portuguese operator-facing label.
    /// </summary>
    private sealed record QualityClassificationChoice(QualityClassification Value,string Label){

        /// <summary>
        /// Returns the localized quality label without changing the numeric classification sent to the
        /// service.
        /// </summary>
        public override string ToString()=>Label;}

    /// <summary>
    /// Builds the device UI, restores saved fields and wires automatic connection, classification and
    /// shutdown interactions.
    /// </summary>
    public SimulatorForm()
    {
        Text="ControlDeviceSimulator — TCP/TLS";ClientSize=new Size(700,580);MinimumSize=new Size(640,580);StartPosition=FormStartPosition.CenterScreen;Font=new Font("Segoe UI",10);AutoScaleMode=AutoScaleMode.Dpi;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(20),ColumnCount=1,RowCount=7};
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));for(var i=0;i<6;i++)root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.Controls.Add(new Label{Text="ControlDeviceSimulator",Font=new Font("Segoe UI",18,FontStyle.Bold),AutoSize=true},0,0);
        root.Controls.Add(new Label{Text="Dispositivo de controlo ligado ao serviço por TCP/TLS.",AutoSize=true,Margin=new Padding(3,0,3,12)},0,1);
        var fields=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2};fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,190));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Field(string title,Control input){var row=fields.RowCount++;fields.Controls.Add(new Label{Text=title,AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(3,7,3,7)},0,row);input.Margin=new Padding(3,4,3,4);input.AccessibleName=title;fields.Controls.Add(input,1,row);}
        Field("Endereço do serviço",address);Field("MachineId (GUID)",machine);Field("Nome da máquina",machineName);Field("Chave do dispositivo",key);
        Field("Evento",new Label{Text="Alteração da classificação",AutoSize=true});
        foreach(var value in Enum.GetValues<QualityClassification>())quality.Items.Add(new QualityClassificationChoice(value,value switch{QualityClassification.Unclassified=>"Sem classificação",QualityClassification.VeryPoor=>"Não conforme",QualityClassification.Poor=>"Deficiente",QualityClassification.Acceptable=>"Conforme",QualityClassification.Good=>"Boa",QualityClassification.Excellent=>"Excelente",_=>value.ToString()}));
        quality.SelectedIndex=0;Field("Classificação",quality);Field("Notas",notes);root.Controls.Add(fields,0,2);
        var sendRow=fields.RowCount++;send.Margin=new Padding(3,4,3,4);fields.Controls.Add(send,1,sendRow);root.Controls.Add(status,0,4);root.Controls.Add(information,0,5);root.Controls.Add(log,0,6);Controls.Add(root);
        try{var saved=ControlDeviceSettings.Load();address.Text=saved.ServiceUrl;machine.Text=saved.Machine;machineName.Text=saved.MachineName;key.Text=saved.ReadKey();}catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or FormatException){address.Text="tls://localhost:7443";Write("Introduza as definições de ligação.");}
        loading=false;
        foreach(var input in new[]{address,machine,machineName,key})input.TextChanged+=(_,_)=>{if(!loading){saveTimer.Stop();saveTimer.Start();}};
        saveTimer.Tick+=(_,_)=>{if(busy)return;saveTimer.Stop();Save();Connect();};
        Shown+=(_,_)=>Connect();send.Click+=async(_,_)=>await SendClassificationAsync();
        FormClosing+=(_,e)=>{if(busy)e.Cancel=true;else Save();};FormClosed+=(_,_)=>{saveTimer.Dispose();session?.Dispose();};
    }

    /// <summary>
    /// Runs a callback on the owning UI thread only while the form is still available.
    /// </summary>
    private void UI(Action action){if(!IsDisposed&&IsHandleCreated)BeginInvoke(()=>{if(!IsDisposed)action();});}

    /// <summary>
    /// Appends one date/time-prefixed device message to the on-screen log.
    /// </summary>
    private void Write(string text)=>log.AppendText($"[{DateTime.Now:dd/MM/yyyy HH:mm:ss}] {text}{Environment.NewLine}");

    /// <summary>
    /// Persists the editable device connection fields for the next simulator launch.
    /// </summary>
    private void Save(){try{new ControlDeviceSettings{ServiceUrl=address.Text.Trim(),Machine=machine.Text.Trim(),MachineName=machineName.Text.Trim()}.Save(key.Text.Trim());}catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){Write("Não foi possível guardar as definições.");}}

    /// <summary>
    /// Recreates the device session when connection fields change and attaches status, context and
    /// forwarded-event callbacks.
    /// </summary>
    private void Connect()
    {
        var next=string.Join("|",address.Text.Trim(),machine.Text.Trim(),key.Text.Trim());if(next==fingerprint&&session is not null)return;
        session?.Dispose();session=null;fingerprint=null;send.Enabled=false;
        try {
            var created=new ControlDeviceSession(address.Text,Guid.Parse(machine.Text.Trim()),key.Text.Trim());
            created.StatusChanged+=text=>UI(()=>{if(session!=created)return;status.Text="Ligação ao serviço: "+text;Write(status.Text);send.Enabled=!busy&&created.CanClassify;});
            var serviceLog=new DeviceServiceLog();
            created.ServiceDataReceived+=data=>{
                var lines=serviceLog.Receive(data);
                UI(()=>{if(session==created)foreach(var line in lines)Write(line);});
            };
            created.ProductionContextReceived+=()=>UI(()=>{if(session!=created)return;information.Text=created.CanClassify?"Pronto para enviar a classificação.":"Aguarde uma execução ativa na CNC.";send.Enabled=!busy&&created.CanClassify;});
            session=created;fingerprint=next;created.Start();status.Text="A estabelecer ligação TCP/TLS ao serviço…";
        }catch(Exception e)when(e is ArgumentException or FormatException or IOException or UnauthorizedAccessException or MachiningMonitor.Driver.Client.DriverClientException){status.Text=e.Message;Write(e.Message);}
    }

    /// <summary>
    /// Submits the selected quality value through the device session and reports the actual accepted
    /// classification while preventing overlapping sends.
    /// </summary>
    private async Task SendClassificationAsync()
    {
        if(session is null)return;busy=true;send.Enabled=false;
        try{var receipt=await session.ClassifyAsync(((QualityClassificationChoice)quality.SelectedItem!).Value,notes.Text);status.Text="Evento enviado. A confirmação do serviço foi recebida.";var sent=session.LastDeliveredClassification??((QualityClassificationChoice)quality.SelectedItem!).Value;Write("Classificação enviada: "+(int)sent+" ("+sent+")"+(receipt.Duplicate?" (já aceite pelo serviço).":"."));}
        catch(Exception e)when(e is InvalidOperationException or ArgumentException or OperationCanceledException or MachiningMonitor.Driver.Client.DriverClientException){status.Text=e is OperationCanceledException?"A confirmação ainda não chegou. O evento permanece na fila persistente.":e.Message;Write(status.Text);}
        finally{busy=false;send.Enabled=session?.CanClassify==true;}
    }
}
