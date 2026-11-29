using MachiningMonitor.Contracts;

namespace ControlDeviceSimulator;

/// <summary>
/// Hosts the control device&apos;s connection settings, current quality-classification controls and
/// distinctly labelled event/context reception log.
/// </summary>
public sealed class SimulatorForm : Form
{
    private readonly TextBox address=new(){Dock=DockStyle.Fill}, key=new(){Dock=DockStyle.Fill,UseSystemPasswordChar=true};
    private readonly ComboBox machine=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,Enabled=false};
    private Guid preferredMachine;
    private Guid logMachine;
    private DeviceServiceLog serviceLog=new();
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
        Field("Endereço do serviço",address);Field("Chave do Serviço de dispositivos",key);Field("Máquina",machine);
        Field("Evento",new Label{Text="Alteração da classificação",AutoSize=true});
        foreach(var value in Enum.GetValues<QualityClassification>())quality.Items.Add(new QualityClassificationChoice(value,value switch{QualityClassification.Unclassified=>"Sem classificação",QualityClassification.VeryPoor=>"Não conforme",QualityClassification.Poor=>"Deficiente",QualityClassification.Acceptable=>"Conforme",QualityClassification.Good=>"Boa",QualityClassification.Excellent=>"Excelente",_=>value.ToString()}));
        quality.SelectedIndex=0;Field("Classificação",quality);Field("Notas",notes);root.Controls.Add(fields,0,2);
        var sendRow=fields.RowCount++;send.Margin=new Padding(3,4,3,4);fields.Controls.Add(send,1,sendRow);root.Controls.Add(status,0,4);root.Controls.Add(information,0,5);root.Controls.Add(log,0,6);Controls.Add(root);
        try{var saved=ControlDeviceSettings.Load();address.Text=saved.ServiceUrl;Guid.TryParse(saved.Machine,out preferredMachine);key.Text=saved.ReadKey();}catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or FormatException){address.Text="tls://localhost:7443";Write("Introduza as definições de ligação.");}
        loading=false;
        foreach(var input in new[]{address,key})input.TextChanged+=(_,_)=>{if(!loading){saveTimer.Stop();saveTimer.Start();}};
        machine.FormattingEnabled=true;
        machine.Format+=(_,e)=>{if(e.ListItem is ControlDeviceMachine item)e.Value=machine.Items.Cast<ControlDeviceMachine>().Count(m=>m.MachineName==item.MachineName)>1?item.MachineName+" ("+item.MachineId.ToString("N")[..8]+")":item.MachineName;};
        machine.SelectedIndexChanged+=(_,_)=>SelectMachine();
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
    private void Save(){try{new ControlDeviceSettings{ServiceUrl=address.Text.Trim(),Machine=preferredMachine==Guid.Empty?"":preferredMachine.ToString("D"),MachineName=(machine.SelectedItem as ControlDeviceMachine)?.MachineName??""}.Save(key.Text.Trim());}catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){Write("Não foi possível guardar as definições.");}}

    /// <summary>
    /// Recreates the device session when connection fields change and attaches status, context and
    /// forwarded-event callbacks.
    /// </summary>
    private void Connect()
    {
        var next=string.Join("|",address.Text.Trim(),key.Text.Trim());if(next==fingerprint&&session is not null)return;
        session?.Dispose();session=null;fingerprint=null;send.Enabled=false;machine.Items.Clear();machine.Enabled=false;information.Text="Aguarde a lista de máquinas do serviço.";
        try {
            var created=new ControlDeviceSession(address.Text,key.Text.Trim());
            created.StatusChanged+=text=>UI(()=>{if(session!=created)return;status.Text="Ligação ao serviço: "+text;Write(status.Text);UpdateReadiness();});
            created.MachinesChanged+=()=>UI(()=>{if(session==created)RefreshMachines(created.Machines);});
            serviceLog=new DeviceServiceLog();
            // Filter on the UI thread using the selection at display time. Frames
            // queued before a selection change cannot refill the cleared log with another machine.
            created.ServiceDataReceived+=data=>UI(()=>{
                if(session==created)foreach(var line in serviceLog.Receive(data,created.SelectedMachineId))Write(line);
            });
            created.ProductionContextReceived+=()=>UI(()=>{if(session!=created)return;UpdateReadiness();});
            session=created;fingerprint=next;created.Start();status.Text="A estabelecer ligação TCP/TLS ao serviço…";
        }catch(Exception e)when(e is ArgumentException or FormatException or IOException or UnauthorizedAccessException or MachiningMonitor.Driver.Client.DriverClientException){status.Text=e.Message;Write(e.Message);}
    }

    /// <summary>Refreshes named choices while retaining valid selections and clearing removed identities.</summary>
    private void RefreshMachines(ControlDeviceMachine[] directory)
    {
        // Restore only identities still advertised by the service. Names may change
        // independently; a removed identity must not silently select another machine.
        var selected=session?.SelectedMachineId??Guid.Empty;
        var wanted=selected!=Guid.Empty?selected:preferredMachine;
        loading=true;
        try
        {
            machine.Items.Clear();
            foreach(var item in directory.OrderBy(m=>m.MachineName,StringComparer.CurrentCultureIgnoreCase).ThenBy(m=>m.MachineId))machine.Items.Add(item);
            machine.SelectedItem=directory.FirstOrDefault(m=>m.MachineId==wanted);
        }
        finally{loading=false;}
        if(directory.Length>0 && wanted!=Guid.Empty && !directory.Any(m=>m.MachineId==wanted))preferredMachine=Guid.Empty;
        SelectMachine();
    }

    /// <summary>Applies the received identity behind a displayed name without reconnecting the global session.</summary>
    private void SelectMachine()
    {
        if(loading)return;
        var selected=machine.SelectedItem as ControlDeviceMachine;
        var selectedId=selected?.MachineId??Guid.Empty;
        // A directory refresh or rename preserves history; only an identity change clears it.
        if(selectedId!=logMachine){log.Clear();serviceLog=new DeviceServiceLog();logMachine=selectedId;}
        if(selected is not null)preferredMachine=selected.MachineId;
        try{session?.SelectMachine(selected?.MachineId??Guid.Empty);}
        catch(ArgumentException){machine.SelectedIndex=-1;}
        Save();UpdateReadiness();
    }

    /// <summary>Enables classification only for the selected machine with an active production context.</summary>
    private void UpdateReadiness()
    {
        machine.Enabled=!busy&&machine.Items.Count>0;
        send.Enabled=!busy&&session?.CanClassify==true;
        information.Text=machine.Items.Count==0?"Aguarde a lista de máquinas do serviço.":machine.SelectedItem is null?"Selecione uma máquina.":session?.CanClassify==true?"Pronto para enviar a classificação.":"Aguarde uma execução ativa na máquina selecionada.";
    }

    /// <summary>
    /// Submits the selected quality value through the device session and reports the actual accepted
    /// classification while preventing overlapping sends.
    /// </summary>
    private async Task SendClassificationAsync()
    {
        if(session is null)return;busy=true;send.Enabled=false;machine.Enabled=false;
        try{var receipt=await session.ClassifyAsync(((QualityClassificationChoice)quality.SelectedItem!).Value,notes.Text);status.Text="Evento enviado. A confirmação do serviço foi recebida.";var sent=session.LastDeliveredClassification??((QualityClassificationChoice)quality.SelectedItem!).Value;Write("Classificação enviada: "+(int)sent+" ("+sent+")"+(receipt.Duplicate?" (já aceite pelo serviço).":"."));}
        catch(Exception e)when(e is InvalidOperationException or ArgumentException or OperationCanceledException or MachiningMonitor.Driver.Client.DriverClientException){status.Text=e is OperationCanceledException?"A confirmação ainda não chegou. O evento permanece na fila persistente.":e.Message;Write(status.Text);}
        finally{busy=false;UpdateReadiness();}
    }
}
