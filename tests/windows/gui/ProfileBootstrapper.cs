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
            string id=File.ReadAllText(Path.Combine(dir,"mock-switch-id"));
            using var ack=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir,$"response-{id}.json")));
            if (ack.RootElement.GetProperty("state").GetString()!="restart_requested")
                throw new Exception("Missing profile restart acknowledgement");
            File.WriteAllText(Path.Combine(dir,"mock-selected-profile"),ConfigFactory.Root.Current);
            Process.Start(next);
            // Exercise the case where the new WPF application has initialized
            // before the predecessor releases the mailbox.
            Thread.Sleep(1100);
            Environment.Exit(0);
        }
    }
}
