using System.Diagnostics;

namespace DriverSimulator;
// Windows Forms UI: delegates HTTP and identities to SimulationSession; it does not control cameras or FFmpeg directly.
public sealed class SimulatorForm : Form
{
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
    private readonly Button start = new()
    {
        Text = "Iniciar gravação",
        AutoSize = true,
        Padding = new Padding(12, 6, 12, 6)
    };
    private readonly Button stop = new()
    {
        Text = "Parar gravação",
        AutoSize = true,
        Padding = new Padding(12, 6, 12, 6),
        Enabled = false
    };
    private readonly Label status = new()
    {
        Text = "Pronto. Configure a máquina no serviço e ative a gravação.",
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
    private SimulationSession? session;
    private bool busy, polling, loading = true, allowClose;
    private DateTimeOffset? endedAt;
    private string lastStatus = "";
    // Build controls, restore settings and connect buttons/timers. Poll runs every 1500 ms and must not overlap requests.

    /// <summary>Builds the simulator form, restores connection preferences and wires lifecycle buttons and status polling.</summary>
    public SimulatorForm()
    {
        // The form controls simulation events only; real recording is performed remotely by the service.
        Text = "DriverSimulator";
        ClientSize = new Size(700, 490);
        MinimumSize = new Size(640, 500);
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
        root.Controls.Add(new Label { Text = "Simula o início e o fim do programa. A gravação das fontes configuradas é real.", AutoSize = true, Margin = new Padding(3, 0, 3, 12) }, 0, 1);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddField("Endereço do serviço", address);
        AddField("MachineId (GUID)", machine);
        AddField("Nome da máquina", machineName);
        AddField("Chave do Driver", key);
        AddField("Programa", program);
        root.Controls.Add(fields, 0, 2);
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 12, 0, 10)
        };
        buttons.Controls.AddRange([start, stop]);
        root.Controls.Add(buttons, 0, 3);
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
            machine.Text = settings.Machine;
            machineName.Text = settings.MachineName;
            program.Text = settings.Program;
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
            address.Text = "https://localhost:7243";
            program.Text = "SIMULATION.NC";
            Write("Não foi possível carregar as definições guardadas.");
        }

        loading = false;
        foreach (var input in new[]
        {
            address,
            machine,
            machineName,
            key,
            program
        }

        )
            input.TextChanged += (_, _) =>
            {
                if (!loading)
                {
                    saveTimer.Stop();
                    saveTimer.Start();
                }
            };
        saveTimer.Tick += (_, _) =>
        {
            saveTimer.Stop();
            SaveSettings();
        };
        start.Click += async (_, _) => await StartRecording();
        stop.Click += async (_, _) => await StopRecording();
        pollTimer.Tick += async (_, _) => await Poll();
        pollTimer.Start();
        FormClosing += HandleClosing;
        FormClosed += (_, _) =>
        {
            saveTimer.Dispose();
            pollTimer.Dispose();
            session?.Dispose();
        };
    }

    // Display the four parameters used to create the next session.

    /// <summary>Adds a consistently aligned label and input row to the simulator connection form.</summary>
    private void AddField(string title, TextBox input)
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
                Program = program.Text
            }.Save(key.Text.Trim());
        }
        catch (Exception error)when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Write("Não foi possível guardar as definições. Verifique a permissão da pasta do DriverSimulator em ProgramData.");
        }
    }

    // Lock machine/key fields during an execution to prevent sending its end to a different destination.

    /// <summary>Enables controls according to the current execution and pending operation so conflicting commands cannot overlap.</summary>
    private void UpdateControls()
    {
        fields.Enabled = !busy && (session is null || session.Finished || !session.StartAttempted);
        start.Enabled = !busy && (session is null || session.Finished || !session.StartAccepted);
        start.Text = session is { StartAttempted: true, StartAccepted: false, Finished: false } ? "Repetir início" : "Iniciar gravação";
        stop.Enabled = !busy && session is { StartAttempted: true, Finished: false };
    }

    // Start button handler. Reuse the session when start is unconfirmed instead of creating another execution.

    /// <summary>Validates the form, creates or reuses a simulation session and sends the program-start lifecycle.</summary>
    private async Task StartRecording()
    {
        // Disable conflicting controls during the request and retain the session when the result is uncertain.
        busy = true;
        UpdateControls();
        status.ForeColor = Color.FromArgb(0, 110, 100);
        status.Text = "A enviar o início…";
        try
        {
            if (session is null || session.Finished)
            {
                session?.Dispose();
                session = null;
                session = new(address.Text, Guid.Parse(machine.Text.Trim()), key.Text.Trim(), program.Text, machineName.Text.Trim());
                endedAt = null;
                lastStatus = "";
            }

            SaveSettings();
            await session.StartAsync();
            Write($"Início aceite: {session.ProgramName} ({session.ExecutionId})");
            status.Text = "Pedido de início aceite. A confirmar o estado da gravação…";
        }
        catch (Exception error)when (error is ArgumentException or FormatException or HttpRequestException or TaskCanceledException)
        {
            status.ForeColor = Color.FromArgb(180, 83, 9);
            status.Text = error is TaskCanceledException ? "O serviço não respondeu a tempo. Pode repetir o início ou enviar o fim." : error.Message;
            Write(status.Text);
            if (session is { StartAttempted: false })
            {
                session.Dispose();
                session = null;
            }
        }
        finally
        {
            busy = false;
            UpdateControls();
        }

        await Poll();
    }

    // Stop button handler. If the response is lost, the next click retries the same end event.

    /// <summary>Sends the end request for the current execution and keeps status polling active until media finalization is observed.</summary>
    private async Task StopRecording()
    {
        if (session is null)
            return;
        busy = true;
        UpdateControls();
        status.ForeColor = Color.FromArgb(0, 110, 100);
        status.Text = "A enviar o fim…";
        try
        {
            await session.StopAsync();
            endedAt = DateTimeOffset.UtcNow;
            Write($"Fim aceite: {session.ExecutionId}");
            status.Text = "Fim aceite. O serviço está a finalizar a gravação.";
        }
        catch (Exception error)when (error is HttpRequestException or TaskCanceledException)
        {
            status.ForeColor = Color.FromArgb(180, 83, 9);
            status.Text = "Não foi possível confirmar o fim. Volte a carregar em Parar gravação.";
            Write(status.Text + " " + (error is TaskCanceledException ? "Tempo de espera excedido." : error.Message));
        }
        finally
        {
            busy = false;
            UpdateControls();
        }

        await Poll();
    }

    // Separate HTTP acceptance from actual state by polling status and notifications. Polling failures do not mean recording stopped.

    /// <summary>Refreshes actual service state and notifications without allowing overlapping timer requests.</summary>
    private async Task Poll()
    {
        // A request failure is logged separately from recording state; losing HTTP access does not prove the remote capture stopped.
        if (busy || polling || session is null || !session.StartAttempted)
            return;
        var current = session;
        if (current.StartedAt is { } at)
            elapsed.Text = "Tempo desde o início: " + ((endedAt ?? DateTimeOffset.UtcNow) - at).ToString(@"hh\:mm\:ss");
        polling = true;
        try
        {
            var record = await current.StatusAsync();
            if (IsDisposed || current != session || record is null)
                return;
            status.Text = Describe(record.State, record.Detail);
            status.ForeColor = SimulatorLog.IsWarning(record.State, record.Detail) ? Color.FromArgb(180, 83, 9) : Color.FromArgb(0, 110, 100);
            if (current.RecordingTerminated)
            {
                endedAt ??= DateTimeOffset.UtcNow;
                UpdateControls();
            }

            try
            {
                var notifications = await current.NotificationsAsync();
                if (IsDisposed || current != session)
                    return;
                foreach (var notification in notifications)
                    Write(Describe(notification.State, notification.Detail), notification.AtUtc);
                if (notifications.Count > 0)
                    lastStatus = Describe(notifications[^1].State, notifications[^1].Detail);
                // Compatibility with services/executions without notification history.
                if (notifications.Count == 0 && lastStatus != status.Text)
                {
                    lastStatus = status.Text;
                    Write(status.Text);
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
    // Closing the window does not implicitly send an end: ask the user and await acknowledgment if they choose to send it.

    /// <summary>Coordinates form shutdown with an active execution, including the user&apos;s decision about ending a capture.</summary>
    private async void HandleClosing(object? sender, FormClosingEventArgs e)
    {
        // Do not dispose the session or close the UI halfway through an awaited stop operation.
        if (allowClose)
            return;
        if (busy)
        {
            e.Cancel = true;
            status.Text = "Aguarde a conclusão do pedido antes de fechar.";
            return;
        }

        SaveSettings();
        if (session is not { StartAttempted: true, Finished: false })
            return;
        e.Cancel = true;
        var answer = MessageBox.Show(this, "Existe uma execução sem fim confirmado.\n\nSim: enviar o fim e fechar.\nNão: fechar sem enviar o fim (a gravação poderá continuar).\nCancelar: manter a janela aberta.", "DriverSimulator", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (answer == DialogResult.Cancel)
            return;
        if (answer == DialogResult.Yes)
        {
            await StopRecording();
            if (!session.Finished)
                return;
        }

        allowClose = true;
        Close();
    }
}
