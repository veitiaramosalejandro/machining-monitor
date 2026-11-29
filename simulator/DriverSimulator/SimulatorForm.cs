using System.Diagnostics;
using MachiningMonitor.Contracts;

namespace DriverSimulator;
// Windows Forms UI: delegates service transport and identities to SimulationSession; it does not control cameras or FFmpeg directly.

/// <summary>
/// Hosts Driver connection settings, occurrence/value editing and recording feedback while delegating
/// transport and lifecycle identity to SimulationSession.
/// </summary>
public sealed class SimulatorForm : Form
{

    /// <summary>
    /// Associates an event occurrence with its localized selector label.
    /// </summary>
    private sealed record OccurrenceChoice(EventOccurrence Value, string Label) { 

        /// <summary>
        /// Returns the localized occurrence label displayed in the event selector.
        /// </summary>
        public override string ToString() => Label; }
    private readonly TextBox address = new()
    {
        Dock = DockStyle.Fill,
        AccessibleName = "Endereço do serviço"
    };
    private readonly TextBox machine = new()
    {
        Dock = DockStyle.Fill,
        AccessibleName = "Máquina"
    };
    private readonly TextBox machineName = new()
    {
        Dock = DockStyle.Fill,
        AccessibleName = "Nome da máquina"
    };
    private readonly TextBox key = new()
    {
        Dock = DockStyle.Fill,
        UseSystemPasswordChar = true,
        AccessibleName = "Chave do Driver"
    };
    private readonly TextBox program = new()
    {
        Dock = DockStyle.Fill,
        AccessibleName = "Programa"
    };
    private readonly TextBox work = new()
    {
        Dock = DockStyle.Fill,
        AccessibleName = "Trabalho"
    };
    private readonly ComboBox occurrence = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly EventValueEditor eventValue = new();
    private readonly TextBox notes = new() { Multiline = true, Height = 56, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private readonly Button sendOccurrence = new()
    {
        Text = "Enviar evento",
        AutoSize = true,
        Padding = new Padding(12, 6, 12, 6),
        Enabled = false
    };
    private readonly Label status = new()
    {
        Text = "A ligar ao serviço…",
        Dock = DockStyle.Fill,
        AutoSize = true,
        ForeColor = Color.FromArgb(0, 110, 100)
    };
    private readonly Label elapsed = new()
    {
        Text = "Nenhuma execução iniciada.",
        AutoSize = true
    };
    private readonly TextBox log = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        WordWrap = true,
        Dock = DockStyle.Fill,
        BackColor = Color.White,
        AccessibleName = "Registo de operações"
    };
    private readonly TableLayoutPanel fields = new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        ColumnCount = 2
    };
    private readonly System.Windows.Forms.Timer saveTimer = new()
    {
        Interval = 600
    };
    private readonly System.Windows.Forms.Timer pollTimer = new()
    {
        Interval = 1500
    };
    private readonly ComboBox profiles=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly Button newProfile=new(){Text="Novo Driver",AutoSize=true};
    private string? selectedProfile;
    private SimulationSession? session;
    private bool busy, polling, loading = true;
    private bool closing, closeReady;
    private string? connectionFingerprint;
    // Build controls, restore settings and connect buttons/timers. Poll runs every 1500 ms and must not overlap requests.

    /// <summary>Builds the simulator form, restores connection preferences and wires lifecycle buttons and status polling.</summary>
    public SimulatorForm()
    {
        // The form controls simulation events only; real recording is performed remotely by the service.
        Text = "DriverSimulator — TCP/TLS";
        ClientSize = new Size(760, 780);
        MinimumSize = new Size(700, 720);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(20),
            ColumnCount = 1,
            RowCount = 7
        };
        foreach (var _ in Enumerable.Range(0, 6))
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(new Label { Text = "DriverSimulator", Font = new Font("Segoe UI", 18, FontStyle.Bold), AutoSize = true }, 0, 0);
        root.Controls.Add(new Label { Text = "Ligação TCP/TLS ao serviço. A execução é controlada pelas eventos.", AutoSize = true, Margin = new Padding(3, 0, 3, 12) }, 0, 1);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var profileRow=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};profiles.Width=350;profileRow.Controls.Add(profiles);profileRow.Controls.Add(newProfile);
        AddField("Driver / máquina",profileRow);
        AddField("Endereço do serviço", address);
        AddField("MachineId (GUID)", machine);
        AddField("Nome da máquina", machineName);
        AddField("Chave do Driver", key);
        AddField("Programa", program);
        AddField("Trabalho", work);
        root.Controls.Add(fields, 0, 2);
        var labels = new Dictionary<EventOccurrence, string> {
            [EventOccurrence.ExecutionStarted]="Início de execução", [EventOccurrence.ExecutionCompleted]="Execução concluída",
            [EventOccurrence.ExecutionAborted]="Execução abortada",
            [EventOccurrence.ContextChanged]="Alteração do contexto",
            [EventOccurrence.SpindleAdjusted]="Ajuste da rotação", [EventOccurrence.FeedAdjusted]="Ajuste do avanço",
            [EventOccurrence.ToolChange]="Troca de ferramenta", [EventOccurrence.AlarmRaised]="Alarme ativado",
            [EventOccurrence.AlarmCleared]="Alarme limpo",
            [EventOccurrence.ActualSpindleSpeedChanged]="Alteração da rotação real", [EventOccurrence.ActualFeedRateChanged]="Alteração do avanço real",
            [EventOccurrence.SPowerChanged]="Alteração da potência S", [EventOccurrence.WPowerChanged]="Alteração da potência W",
            [EventOccurrence.ToolUsageTimeChanged]="Alteração do tempo de utilização", [EventOccurrence.ToolMeasurement]="Medição da ferramenta",
            [EventOccurrence.MachineActivityChanged]="Alteração da atividade da máquina", [EventOccurrence.MachineStateChanged]="Alteração do estado da máquina" };
        foreach (var item in labels) occurrence.Items.Add(new OccurrenceChoice(item.Key, item.Value));
        occurrence.SelectedIndex = 0;
        var eventFields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 4 };
        eventFields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        eventFields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        eventFields.Controls.Add(new Label { Text = "Evento", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        eventFields.Controls.Add(occurrence, 1, 0);
        eventFields.Controls.Add(new Label { Text = "Valor", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        eventFields.Controls.Add(eventValue, 1, 1);
        eventFields.Controls.Add(new Label { Text = "Notas", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        eventFields.Controls.Add(notes, 1, 2);
        eventFields.Controls.Add(sendOccurrence, 1, 3);
        occurrence.SelectedIndexChanged += (_, _) => eventValue.Configure(((OccurrenceChoice)occurrence.SelectedItem!).Value, session?.CurrentContext);
        eventValue.Configure(((OccurrenceChoice)occurrence.SelectedItem!).Value, null);
        root.Controls.Add(eventFields, 0, 3);
        status.Margin = new Padding(3, 0, 3, 8);
        root.Controls.Add(status, 0, 4);
        elapsed.Margin = new Padding(3, 0, 3, 8);
        root.Controls.Add(elapsed, 0, 5);
        root.Controls.Add(log, 0, 6);
        Controls.Add(root);
        try
        {
            var settings = SimulatorSettings.Load();
            address.Text = settings.ServiceUrl;
            if (Uri.TryCreate(address.Text, UriKind.Absolute, out var oldAddress) && oldAddress.Scheme is "http" or "https")
                address.Text = "tls://" + oldAddress.Host + ":7443";
            machine.Text = settings.Machine;
            machineName.Text = settings.MachineName;
            program.Text = settings.Program;
            work.Text = settings.Work;
            try
            {
                key.Text = settings.ReadKey();
            }
            catch (Exception error)when (error is System.Security.Cryptography.CryptographicException or FormatException)
            {
                Write("Não foi possível ler a chave guardada. Introduza-a novamente.");
            }
        }
        catch (Exception error)when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            address.Text = "tls://localhost:7443";
            program.Text = "SIMULATION.NC";
            Write("Não foi possível carregar as definições guardadas.");
        }

        RefreshProfiles();
        loading = false;
        profiles.FormattingEnabled=true;
        profiles.Format+=(_,e)=>{if(e.ListItem is SimulatorSettings item)e.Value=profiles.Items.Cast<SimulatorSettings>().Count(p=>p.ToString()==item.ToString())>1?item+" ("+item.ServiceUrl+", "+item.Machine+")":item.ToString();};
        profiles.SelectedIndexChanged+=(_,_)=>SelectProfile();
        newProfile.Click+=(_,_)=>NewProfile();
        foreach (var input in new[]
        {
            address,
            machine,
            machineName,
            key,
            program,
            work
        }

        )
            input.TextChanged += (_, _) =>
            {
                if (!loading)
                {
                    if(input==address||input==machine||input==machineName||input==key)sendOccurrence.Enabled=false;
                    saveTimer.Stop();
                    saveTimer.Start();
                }
            };
        saveTimer.Tick += (_, _) =>
        {
            if(busy||closing)return;
            saveTimer.Stop();
            SaveSettings();
            ConnectFromFields();
        };
        sendOccurrence.Click += async (_, _) => await SendOccurrence();
        pollTimer.Tick += async (_, _) => await Poll();
        pollTimer.Start();
        Shown += (_, _) => ConnectFromFields();
        FormClosing += async (_, e) =>
        {
            if(closeReady)return;
            e.Cancel=true;
            if(closing)return;
            closing=true;
            saveTimer.Stop();pollTimer.Stop();
            fields.Enabled=false;sendOccurrence.Enabled=false;
            await Task.Yield(); // Let the first cancelled FormClosing return before Close().
            try {
                // Wait without blocking UI callbacks or overlapping a manual event.
                while(busy||polling)await Task.Delay(100);
                SaveSettings();
                status.Text="A terminar a execução antes de fechar…";
                if(session is not null)await session.CompleteBeforeCloseAsync();
            }
            catch(Exception error)when(error is InvalidOperationException or HttpRequestException or OperationCanceledException or MachiningMonitor.Driver.Client.DriverClientException) {
                MessageBox.Show(this,"O fim da execução não foi confirmado. Os eventos pendentes permanecem na fila persistente para novo envio.\n"+error.Message,"Machining Monitor",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
            finally {closeReady=true;Close();}
        };
        FormClosed += (_, _) =>
        {
            saveTimer.Dispose();
            pollTimer.Dispose();
            session?.Dispose();
        };
        UpdateControls();
    }

    // Display the four parameters used to create the next session.

    /// <summary>Adds a consistently aligned label and input row to the simulator connection form.</summary>
    private void AddField(string title, Control input)
    {
        var row = fields.RowCount++;
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 7) }, 0, row);
        input.Margin = new Padding(3, 4, 3, 4);
        fields.Controls.Add(input, 1, row);
    }

    // Visual log: format local time for display while keeping service communication in UTC.

    /// <summary>Appends a local-time diagnostic line using the simulator&apos;s common timestamp format.</summary>
    private void Write(string message, DateTimeOffset? at = null) => log.AppendText(SimulatorLog.Format(at ?? DateTimeOffset.Now, message));
    // Save preferences and the protected key only. Sessions and pending events are not saved; this is not a durable message queue.

    /// <summary>Persists non-secret connection preferences and protects the Driver key for the current Windows user.</summary>
    private void SaveSettings()
    {
        try
        {
            new SimulatorSettings
            {
                ServiceUrl = address.Text.Trim(),
                Machine = machine.Text.Trim(),
                MachineName = machineName.Text.Trim(),
                Program = program.Text,
                Work = work.Text
            }.Save(key.Text.Trim());
            RefreshProfiles();
        }
        catch (Exception error)when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Write("Não foi possível guardar as definições. Verifique a permissão da pasta do DriverSimulator em ProgramData.");
        }
    }

    /// <summary>Reloads the independently saved machine profiles without applying another window's selection.</summary>
    private void RefreshProfiles()
    {
        var previousLoading=loading;loading=true;
        try
        {
            var identity=new SimulatorSettings{ServiceUrl=address.Text.Trim(),Machine=machine.Text.Trim()}.ProfileId;
            var saved=SimulatorSettings.LoadProfiles();profiles.Items.Clear();foreach(var item in saved)profiles.Items.Add(item);
            profiles.SelectedItem=saved.FirstOrDefault(p=>p.ProfileId==identity);selectedProfile=(profiles.SelectedItem as SimulatorSettings)?.ProfileId;
        }
        finally{loading=previousLoading;}
    }

    /// <summary>Applies one machine's saved connection and key only when no execution is active.</summary>
    private void SelectProfile()
    {
        if(loading||profiles.SelectedItem is not SimulatorSettings chosen)return;
        // Changing windows is allowed, but changing the identity of this active
        // execution would disconnect its Driver before its end event is accepted.
        if(busy||closing||(session?.StartAttempted==true&&!session.ExecutionFinished)){loading=true;profiles.SelectedItem=profiles.Items.Cast<SimulatorSettings>().FirstOrDefault(p=>p.ProfileId==selectedProfile);loading=false;status.Text="Termine a execução antes de mudar de máquina.";return;}
        var changedProfile=chosen.ProfileId!=selectedProfile;
        saveTimer.Stop();SaveSettings();
        // Keep each window's visible history associated with its current Driver.
        if(changedProfile)log.Clear();
        loading=true;
        try{address.Text=chosen.ServiceUrl;machine.Text=chosen.Machine;machineName.Text=chosen.MachineName;program.Text=chosen.Program;work.Text=chosen.Work;key.Text=chosen.ReadKey();selectedProfile=chosen.ProfileId;}
        catch(Exception error)when(error is System.Security.Cryptography.CryptographicException or FormatException){key.Text="";Write("Não foi possível ler a chave deste Driver. Introduza-a novamente.");}
        finally{loading=false;}
        RefreshProfiles();ConnectFromFields();
    }

    /// <summary>Starts a new editable machine profile while retaining every saved Driver key.</summary>
    private void NewProfile()
    {
        if(busy||closing||(session?.StartAttempted==true&&!session.ExecutionFinished))return;
        saveTimer.Stop();SaveSettings();session?.Dispose();session=null;connectionFingerprint=null;log.Clear();
        loading=true;try{profiles.SelectedIndex=-1;selectedProfile=null;machine.Clear();machineName.Clear();key.Clear();work.Clear();}finally{loading=false;}
        status.Text="Configure a máquina e a respetiva chave do Driver.";machine.Focus();UpdateControls();
    }

    /// <summary>Enables event controls while a configured socket client is available.</summary>
    private void UpdateControls()
    {
        fields.Enabled = !busy && !closing;
        profiles.Enabled=!busy&&!closing&&!(session?.StartAttempted==true&&!session.ExecutionFinished);newProfile.Enabled=profiles.Enabled;
        address.Enabled=machine.Enabled=machineName.Enabled=key.Enabled=profiles.Enabled;
        sendOccurrence.Enabled = !busy && !closing && session is not null;
        occurrence.Enabled = sendOccurrence.Enabled;
        notes.Enabled = sendOccurrence.Enabled;
        eventValue.Enabled = sendOccurrence.Enabled;
    }

    /// <summary>
    /// Reconnects only when valid connection settings change and attaches the UI to the new
    /// session&apos;s status, context and receipt callbacks.
    /// </summary>
    private void ConnectFromFields()
    {
        var fingerprint = string.Join("|", address.Text.Trim(), machine.Text.Trim(), machineName.Text.Trim(), key.Text.Trim());
        if (fingerprint == connectionFingerprint && session is not null) return;
        session?.Dispose(); session = null; connectionFingerprint = null;
        try
        {
            var connected = new SimulationSession(address.Text, Guid.Parse(machine.Text.Trim()), key.Text.Trim(), program.Text, machineName.Text.Trim(),work.Text);
            connected.SocketDataReceived += _ => Write("Dados recebidos do serviço.");
            connected.CurrentContextUpdated += () => { if(!IsDisposed && session==connected)eventValue.UpdateCurrentContext(connected.CurrentContext); };
            connected.EventReceiptReceived += receipt => Write(SimulatorLog.EventReceipt(connected.TransportName, receipt), receipt.ReceivedAtUtc);
            connected.ServiceNotificationReceived += notification =>
            {
                if (!IsDisposed && session == connected)
                    Write(SimulatorLog.ServiceConfirmation(connected.TransportName, notification), notification.AtUtc);
            };
            connected.ConnectionStatusChanged += state =>
            {
                if (IsDisposed || session != connected) return;
                status.Text = "Ligação ao serviço: " + state;
                Write(status.Text);
                status.ForeColor = state == "Connected" ? Color.FromArgb(0, 110, 100) : Color.FromArgb(180, 83, 9);
            };
            session = connected; connectionFingerprint = fingerprint;
            eventValue.Configure(((OccurrenceChoice)occurrence.SelectedItem!).Value,connected.CurrentContext);
            status.Text = "A estabelecer ligação TCP/TLS ao serviço…";
        }
        catch (Exception error) when (error is ArgumentException or FormatException or IOException or UnauthorizedAccessException or MachiningMonitor.Driver.Client.DriverClientException)
        {
            status.Text = error.Message;
            status.ForeColor = Color.FromArgb(180, 83, 9);
        }
        UpdateControls();
    }

    // Send one selected occurrence while data transmission is active.

    /// <summary>Sends the selected occurrence and displays the service receipt returned over the selected transport.</summary>
    private async Task SendOccurrence()
    {
        if (session is null)
            return;
        busy = true;
        UpdateControls();
        try
        {
            var selected = ((OccurrenceChoice)occurrence.SelectedItem!).Value;
            if (selected == EventOccurrence.ExecutionStarted && (!session.StartAttempted || session.ExecutionFinished))
            {
                session.PrepareExecution(program.Text,work.Text);
                elapsed.Text = "Tempo desde o início: 00:00:00";
            }
            await session.SendOccurrenceAsync(selected, notes.Text, eventValue.ReadValue());
            eventValue.Configure(selected,session.CurrentContext);
            UpdateElapsed();
            status.Text = "Evento enviada. A confirmação do serviço foi recebida.";
            status.ForeColor = Color.FromArgb(0, 110, 100);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or HttpRequestException or TaskCanceledException or MachiningMonitor.Driver.Client.DriverClientException)
        {
            status.ForeColor = Color.FromArgb(180, 83, 9);
            status.Text = error.Message;
            Write("Não foi possível enviar o evento: " + error.Message);
        }
        finally
        {
            busy = false;
            UpdateControls();
        }
    }

    /// <summary>
    /// Displays elapsed execution time using accepted start/end timestamps rather than treating the UI
    /// timer as recording authority.
    /// </summary>
    private void UpdateElapsed()
    {
        if (session?.StartedAt is not { } started) return;
        var span = (session.EndedAt ?? DateTimeOffset.UtcNow) - started;
        elapsed.Text = "Tempo desde o início: " + (span < TimeSpan.Zero ? TimeSpan.Zero : span).ToString(@"hh\:mm\:ss");
    }

    // Separate HTTP acceptance from actual state by polling status and notifications. Polling failures do not mean recording stopped.

    /// <summary>Refreshes actual service state and notifications without allowing overlapping timer requests.</summary>
    private async Task Poll()
    {
        // A request failure is logged separately from recording state; losing HTTP access does not prove the remote capture stopped.
        if (busy || polling || session is null || !session.StartAttempted)
            return;
        var current = session;
        UpdateElapsed();
        polling = true;
        try
        {
            var record = await current.StatusAsync();
            if (IsDisposed || current != session)
                return;
            // A status snapshot updates the panel but never fabricates a second operation confirmation in the log.
            if (record is not null)
            {
                status.Text = Describe(record.State, record.Detail);
                status.ForeColor = SimulatorLog.IsWarning(record.State, record.Detail) ? Color.FromArgb(180, 83, 9) : Color.FromArgb(0, 110, 100);
            }

            try
            {
                var notifications = await current.NotificationsAsync();
                if (IsDisposed || current != session)
                    return;
                // NotificationsAsync raises ServiceNotificationReceived for actual incoming messages, including when no snapshot exists yet.
                if (notifications.Count > 0)
                {
                    var latest = notifications[^1];
                    status.Text = Describe(latest.State, latest.Detail);
                    status.ForeColor = SimulatorLog.IsWarning(latest.State, latest.Detail) ? Color.FromArgb(180, 83, 9) : Color.FromArgb(0, 110, 100);
                }
            }
            catch (Exception error)when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
            // Do not advance the cursor or invent history. A later poll retrieves the backlog.
            }
        }
        catch (Exception error)when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or ObjectDisposedException)
        {
        }
        finally
        {
            polling = false;
        }
    }

    // Translate for display only; original State values remain the protocol.

    /// <summary>Formats a lifecycle state and optional diagnostic detail into the human-readable simulator message.</summary>
    private static string Describe(string state, string? detail) => SimulatorLog.Describe(state, detail);
}
