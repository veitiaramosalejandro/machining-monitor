using System.Reflection;
using ControlDeviceSimulator;

/// <summary>Checks the actual named machine selector and renders the global simulator form.</summary>
internal static class ControlDeviceUiChecks
{

    /// <summary>Runs the WinForms checks on an STA thread with temporary settings and no network connection.</summary>
    public static void Run(string root)
    {
        Exception? failure=null;
        var thread=new Thread(()=>
        {
            try
            {
                Environment.SetEnvironmentVariable("CONTROLDEVICESIMULATOR_HOME",Path.Combine(root,"ui-settings"));
                using var form=new SimulatorForm();form.Show();Application.DoEvents();
                var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                var selector=(ComboBox)typeof(SimulatorForm).GetField("machine",flags)!.GetValue(form)!;
                if(selector.DropDownStyle!=ComboBoxStyle.DropDownList)throw new Exception("Machine selection permits manual identity input.");
                var first=Guid.NewGuid();var second=Guid.NewGuid();
                var refresh=typeof(SimulatorForm).GetMethod("RefreshMachines",flags)!;
                refresh.Invoke(form,[new[]{new ControlDeviceMachine(first,"CNC A"),new ControlDeviceMachine(second,"CNC B")}]);
                if(selector.Items.Count!=2||selector.Items[0]!.ToString()!="CNC A")throw new Exception("Received machine names are not displayed.");
                var log=(TextBox)typeof(SimulatorForm).GetField("log",flags)!.GetValue(form)!;log.Text="previous-machine-log";
                selector.SelectedIndex=1;
                if(log.Text.Contains("previous-machine-log",StringComparison.Ordinal))throw new Exception("Switching the machine retained its old log.");
                log.Text="current-machine-log";
                if(((ControlDeviceMachine)selector.SelectedItem!).MachineId!=second)throw new Exception("Displayed choice lost its received identity.");
                refresh.Invoke(form,[new[]{new ControlDeviceMachine(first,"CNC A"),new ControlDeviceMachine(second,"Renamed CNC B")}]);
                if(((ControlDeviceMachine)selector.SelectedItem!).MachineId!=second||selector.SelectedItem.ToString()!="Renamed CNC B")throw new Exception("Rename discarded the selected identity.");
                if(!log.Text.Contains("current-machine-log",StringComparison.Ordinal))throw new Exception("Renaming the same machine cleared its log.");
                var contextA=new MachiningMonitor.Contracts.MachiningContext{MachineId=first,DriverSessionId=Guid.NewGuid(),ContextId=Guid.NewGuid(),ExecutionId="A",Sequence=1,OccurredAtUtc=DateTimeOffset.UtcNow,MachineState=MachiningMonitor.Contracts.MachineState.Running};
                var contextB=MachiningMonitor.Contracts.AnalysisContextJson.Read(MachiningMonitor.Contracts.AnalysisContextJson.Write(contextA));contextB.MachineId=second;contextB.ContextId=Guid.NewGuid();contextB.ExecutionId="B";
                var frameA=System.Text.Json.JsonSerializer.SerializeToElement(new{kind="context",context=MachiningMonitor.Contracts.AnalysisContextJson.Write(contextA)});
                var frameB=System.Text.Json.JsonSerializer.SerializeToElement(new{kind="context",context=MachiningMonitor.Contracts.AnalysisContextJson.Write(contextB)});
                var loggerA=new DeviceServiceLog();var loggerB=new DeviceServiceLog();
                if(loggerA.Receive(frameA,first).Length==0||loggerB.Receive(frameA,second).Length!=0||loggerA.Receive(frameB,first).Length!=0||loggerB.Receive(frameB,second).Length==0)throw new Exception("Global instances display another machine's context log.");
                var eventA=System.Text.Json.JsonSerializer.SerializeToElement(new{kind="event",@event=new MachiningMonitor.Contracts.MachiningEvent{MachineId=first,EventId=Guid.NewGuid(),DriverSessionId=contextA.DriverSessionId,ExecutionId="A",Sequence=2,OccurredAtUtc=DateTimeOffset.UtcNow,Occurrence=MachiningMonitor.Contracts.EventOccurrence.MachineStateChanged,Value=System.Text.Json.JsonSerializer.SerializeToElement(2)}},MachiningMonitor.Contracts.SocketProtocol.Json);
                if(loggerA.Receive(eventA,first).Length!=1||loggerB.Receive(eventA,second).Length!=0||loggerA.Receive(frameA,Guid.Empty).Length!=0)throw new Exception("Event logs or an empty selection bypass machine filtering.");
                var mirrorA=System.Text.Json.JsonSerializer.SerializeToElement(new{kind="context",data=MachiningMonitor.Contracts.AnalysisContextJson.Write(contextA)});
                if(new DeviceServiceLog().Receive(mirrorA,first).Length==0||loggerB.Receive(mirrorA,second).Length!=0)throw new Exception("Analysis/playback context logs bypass machine filtering.");
                var directory=System.Text.Json.JsonSerializer.SerializeToElement(new{kind="machineList",machines=Array.Empty<object>()});
                if(loggerA.Receive(directory,first).Length!=1||loggerB.Receive(directory,second).Length!=1)throw new Exception("Global list receipt was incorrectly hidden.");
                form.CreateControl();form.PerformLayout();
                using(var bitmap=new System.Drawing.Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new System.Drawing.Rectangle(System.Drawing.Point.Empty,form.Size));bitmap.Save(Path.Combine(Directory.GetCurrentDirectory(),"..","control-device-v161.png"));}
                refresh.Invoke(form,[new[]{new ControlDeviceMachine(first,"CNC A")}]);
                if(selector.SelectedItem is not null)throw new Exception("Removed machine remained selected.");
                Console.WriteLine("PASS: actual name selector, received identities, rename preservation, removal and simulator layout.");
            }
            catch(Exception error){failure=error;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(failure is not null)throw failure;
    }
}
