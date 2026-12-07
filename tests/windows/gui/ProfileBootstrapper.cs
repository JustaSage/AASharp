using System.Diagnostics;
using System.Text.Json;
using MaaWpfGui.Configuration.Factory;

namespace MaaWpfGui.Configuration.Factory {
    [Flags]
    public enum MockActions { None=0,ExitArknights=1,BackToAndroidHome=2,ExitEmulator=4,ExitSelf=8,
        Hibernate=32,Shutdown=64,Sleep=128,LockScreen=512,ExitPCClient=1024 }
}

namespace MaaWpfGui.Main {
    public static class Bootstrapper {
        public static string[] GetForwardableRestartArgs()=>[];
        public static void ShutdownAndRestartWith(ProcessStartInfo next,string caller) {
            string dir=Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!;
            if (!Connection.Mode("mock-profiles") ||
                !(next.FileName==Environment.ProcessPath && next.WorkingDirectory==AppContext.BaseDirectory &&
                next.UseShellExecute==false && next.ArgumentList.SequenceEqual(new[]{"--skip-startup-auto-run"}) &&
                next.Environment["MAA_GUI_BRIDGE"]=="1" && Environment.GetEnvironmentVariable("MAA_GUI_BRIDGE")==null))
                throw new Exception("Unexpected profile restart parameters");
            if (!Connection.Mode("mock-host")) {
                string id=File.ReadAllText(Path.Combine(dir,"mock-switch-id"));
                using var ack=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir,$"response-{id}.json")));
                if (ack.RootElement.GetProperty("state").GetString()!="restart_requested")
                    throw new Exception("Missing profile restart acknowledgement");
            } else {
                foreach (var key in new[] {"AASHARP_HOST_EXE","AASHARP_HOST_SHA256","AASHARP_PROFILE_HANDOFF"})
                    if (string.IsNullOrEmpty(next.Environment[key]) || Environment.GetEnvironmentVariable(key)!=null)
                        throw new Exception("Host credentials must be scoped to the verified successor");
                if (Connection.Mode("mock-hold-restart")) {
                    File.WriteAllText(Path.Combine(dir,"mock-restart-ready"),"");
                    for (int i=0;Connection.Mode("mock-hold-restart");i++) {
                        if (i>=400) throw new TimeoutException("Mock restart was never released");
                        Thread.Sleep(50);
                    }
                }
            }
            File.WriteAllText(Path.Combine(dir,"mock-selected-profile"),ConfigFactory.Root.Current);
            Process.Start(next);
            // Exercise the case where the new WPF application has initialized
            // before the predecessor releases the mailbox.
            Thread.Sleep(1100);
            Environment.Exit(0);
        }
    }
}
