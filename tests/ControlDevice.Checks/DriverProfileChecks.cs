using System.Reflection;
using System.Text.Json;
using DriverSimulator;

/// <summary>Checks isolated Driver profiles, concurrent saves, legacy migration and real profile controls.</summary>
internal static class DriverProfileChecks
{

    /// <summary>Exercises protected keys per machine and profile switching with temporary local settings.</summary>
    public static void Run(string root)
    {
        Exception? failure=null;
        var thread=new Thread(()=>
        {
            try
            {
                var home=Path.Combine(root,"driver-profiles");Environment.SetEnvironmentVariable("DRIVERSIMULATOR_HOME",home);
                var first=new SimulatorSettings{ServiceUrl="tls://127.0.0.1:1",Machine=Guid.NewGuid().ToString(),MachineName="CNC A",Program="A.NC",Work="A"};
                var second=new SimulatorSettings{ServiceUrl=first.ServiceUrl,Machine=Guid.NewGuid().ToString(),MachineName="CNC B",Program="B.NC",Work="B"};
                first.Save(new string('A',64));second.Save(new string('B',64));
                var profiles=SimulatorSettings.LoadProfiles();
                if(profiles.Length!=2||profiles.Single(p=>p.Machine==first.Machine).ReadKey()!=new string('A',64)||profiles.Single(p=>p.Machine==second.Machine).ReadKey()!=new string('B',64))throw new Exception("Saving a second machine overwrote another Driver key.");
                Parallel.Invoke(()=>first.Save(new string('A',64)),()=>second.Save(new string('B',64)));
                if(SimulatorSettings.LoadProfiles().Length!=2)throw new Exception("Concurrent saves lost a machine profile.");
                if(Directory.GetFiles(home,"*.json",SearchOption.AllDirectories).Any(f=>File.ReadAllText(f).Contains(new string('A',64),StringComparison.Ordinal)||File.ReadAllText(f).Contains(new string('B',64),StringComparison.Ordinal)))throw new Exception("A Driver key was stored in plaintext.");
                var legacy=Path.Combine(root,"legacy-driver-profile");Directory.CreateDirectory(legacy);Environment.SetEnvironmentVariable("DRIVERSIMULATOR_HOME",legacy);
                File.WriteAllText(SimulatorSettings.SettingsPath,JsonSerializer.Serialize(first));
                if(SimulatorSettings.LoadProfiles().Single().ReadKey()!=new string('A',64))throw new Exception("Legacy profile migration lost its protected key.");
                Environment.SetEnvironmentVariable("DRIVERSIMULATOR_HOME",home);Environment.SetEnvironmentVariable("DRIVERSIMULATOR_QUEUE_HOME",Path.Combine(root,"driver-profile-ui-queues"));
                using var form=new DriverSimulator.SimulatorForm();var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                var selector=(ComboBox)typeof(DriverSimulator.SimulatorForm).GetField("profiles",flags)!.GetValue(form)!;
                var key=(TextBox)typeof(DriverSimulator.SimulatorForm).GetField("key",flags)!.GetValue(form)!;
                selector.SelectedItem=selector.Items.Cast<SimulatorSettings>().Single(p=>p.Machine==first.Machine);
                if(key.Text!=new string('A',64))throw new Exception("First Driver selection restored the wrong key.");
                var log=(TextBox)typeof(DriverSimulator.SimulatorForm).GetField("log",flags)!.GetValue(form)!;log.Text="previous-driver-log";
                selector.SelectedItem=selector.Items.Cast<SimulatorSettings>().Single(p=>p.Machine==second.Machine);
                if(log.Text.Contains("previous-driver-log",StringComparison.Ordinal))throw new Exception("Switching Driver profile retained its old log.");
                if(key.Text!=new string('B',64))throw new Exception("Second Driver selection restored the wrong key.");
                ((System.Windows.Forms.Timer)typeof(DriverSimulator.SimulatorForm).GetField("pollTimer",flags)!.GetValue(form)!).Stop();
                ((System.Windows.Forms.Timer)typeof(DriverSimulator.SimulatorForm).GetField("saveTimer",flags)!.GetValue(form)!).Stop();
                form.Show();Application.DoEvents();
                using(var bitmap=new System.Drawing.Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new System.Drawing.Rectangle(System.Drawing.Point.Empty,form.Size));bitmap.Save(Path.Combine(Directory.GetCurrentDirectory(),"..","driver-profiles-v161.png"));}
                ((SimulationSession?)typeof(DriverSimulator.SimulatorForm).GetField("session",flags)!.GetValue(form))?.Dispose();
                Console.WriteLine("PASS: separate protected Driver keys, concurrent profile saves, legacy migration and actual machine profile selection.");
            }
            catch(Exception error){failure=error;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();if(failure is not null)throw failure;
    }
}
