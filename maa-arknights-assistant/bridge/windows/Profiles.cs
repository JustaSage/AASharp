using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

internal static partial class Gui
{
    // MAA launches its replacement at the end of Bootstrapper.OnExit, before
    // the original process releases the exclusive bridge mailbox.
    internal static async Task<FileStream> OpenMailbox(string path,bool handoff)
    {
        for (int n=0;;n++) {
            try { return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException) when (handoff && n<100) { await Task.Delay(100).ConfigureAwait(false); }
        }
    }

    static void RequireProfilePid(JsonElement req)
    {
        if (!req.TryGetProperty("pid",out var raw) || !raw.TryGetInt32(out var pid) || pid!=Environment.ProcessId)
            throw new Exception("配置请求需要当前 MAA 的进程 ID");
    }

    static string ActiveProfile => (string)Get(Get(Factory,"Root"),"Current");
    static bool HasProfile(string name) => (bool)Call(Factory,"ConfigurationExists",name)!;

    static string[] SavedHazards(object gui,object runtime,bool pc)
    {
        var result=new List<string>();
        foreach (var k in new[]{"PreRunScript","PostRunScript"})
            if (!string.IsNullOrWhiteSpace((string)Get(runtime,k))) result.Add(k);
        // Inactive profiles have no WPF view model. Read their own saved flags,
        // never the currently displayed queue's buttons or script contents.
        var flags=(Enum)Get(gui,"PostActions");
        foreach (var k in new[]{"Shutdown","Hibernate","Sleep","ExitArknights","ExitSelf","ExitEmulator",
            "ExitPCClient","LockScreen","BackToAndroidHome"}) {
            if (pc && (k is "ExitArknights" or "ExitEmulator" or "BackToAndroidHome") || !pc && k=="ExitPCClient") continue;
            if (flags.HasFlag((Enum)Enum.Parse(flags.GetType(),k))) result.Add(k);
        }
        return result.ToArray();
    }

    static object Profiles(JsonElement req)
    {
        RequireProfilePid(req);
        var configs=Get(Get(Factory,"Root"),"Configurations");
        var current=ActiveProfile;
        var profiles=((IEnumerable)Get(Factory,"ConfigKeys")).Cast<string>().Select(name=>{
            var cfg=Property(configs,"Item").GetValue(configs,[name])!;
            var gui=Get(cfg,"Gui"); var runtime=Get(gui,"RuntimeSettings"); var connect=Get(gui,"ConnectSettings");
            var client=Get(runtime,"ClientType").ToString() switch {
                "EN"=>"YoStarEN","JP"=>"YoStarJP","KR"=>"YoStarKR","Txwy"=>"txwy",var x=>x };
            bool pc=Get(connect,"Config").ToString()=="PC";
            var tasks=Items(cfg).Select((item,index)=>{
                string kind=Kind(item);
                var settings=Fields.GetValueOrDefault(kind,[]).Append("IsEnable").ToDictionary(k=>k,k=>Optional(item,k));
                return new { type=kind,enabled=Enabled(item),settings,index };
            }).ToArray();
            return new { name,snapshot=new { platform="windows",pid=Environment.ProcessId,profile=name,client,queue_selection=1,
                connection=pc ? "PC":"adb",address=Get(connect,"Address"),auto_detect=Get(connect,"AlwaysAutoDetect"),
                detect_once=Get(connect,"AutoDetect"),tasks,hazards=name==current ? Hazards() : SavedHazards(gui,runtime,pc) } };
        }).ToArray();
        return new { ok=true,pid=Environment.ProcessId,current,profiles };
    }

    internal sealed record ProfileSwitch(string From,string Target,double Expires,ProcessStartInfo Start,MethodInfo Restart);

    static object PrepareProfileSwitch(JsonElement req)
    {
        RequireProfilePid(req);
        var from=req.GetProperty("expected_profile").GetString();
        var target=req.GetProperty("profile").GetString();
        if (from is null || from!=ActiveProfile || string.IsNullOrEmpty(target) || !HasProfile(target))
            throw new Exception("活动配置已改变，或指定的官方配置不存在");
        if (Get(State,"Idle") is not true) throw new Exception("MAA 正在工作，不能切换配置");
        if (from==target) return new { ok=true,id=req.GetProperty("id").GetString(),pid=Environment.ProcessId,
            state="unchanged",profile=target };

        string dir=AppContext.BaseDirectory;
        string exe=Path.Combine(dir,"MAA.exe");
        string hook=typeof(StartupHook).Assembly.Location;
        if (!string.Equals(Environment.ProcessPath,exe,StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(exe) || !File.Exists(Path.Combine(dir,"MAA.dll")) || !File.Exists(hook))
            throw new Exception("无法核对当前 MAA.exe 或桥接 DLL，未切换配置");
        var boot=T("Main.Bootstrapper");
        var restart=boot.GetMethod("ShutdownAndRestartWith",[typeof(ProcessStartInfo),typeof(string)])
            ?? throw new Exception("当前 MAA 版本不支持安全重启后切换配置");
        var start=new ProcessStartInfo{ FileName=exe,WorkingDirectory=dir,UseShellExecute=false };
        foreach (var arg in (string[])Call(boot,"GetForwardableRestartArgs")!) start.ArgumentList.Add(arg);
        if (!start.ArgumentList.Contains("--skip-startup-auto-run"))
            start.ArgumentList.Add("--skip-startup-auto-run");
        // Initialize removed our hook from this process's environment. Supply
        // it only to the verified successor, preserving the original hook list.
        if (!StartupHook.Managed)
        {
            string? old=Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS");
            start.Environment["MAA_OLD_HOOKS"]=old ?? "";
            start.Environment["DOTNET_STARTUP_HOOKS"]=string.IsNullOrEmpty(old) ? hook : hook+Path.PathSeparator+old;
        }
        start.Environment["MAA_GUI_BRIDGE"]="1";
        AASharp.Cli.PrepareHostRestart(start);
        start.Environment["MAA_PROFILE_RESTART"]="1";
        start.Environment.Remove("AASHARP_PROFILE_HANDOFF");
        if (req.TryGetProperty("handoff_id", out var handoff))
            start.Environment["AASHARP_PROFILE_HANDOFF"]=AASharp.Cli.ConsumeHostedTicket(handoff.GetString(),from,target);
        return new ProfileSwitch(from,target,req.GetProperty("expires").GetDouble(),start,restart);
    }

    internal static bool RestartWithProfile(ProfileSwitch req)
    {
        // Publish the acknowledgement first. Recheck after it on the GUI
        // thread. The caller verifies the new process's actual profile.
        if (ActiveProfile!=req.From || !HasProfile(req.Target) || busy || !Idle || AASharp.Cli.ApplyingResources || Get(State,"Idle") is not true ||
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0>=req.Expires) return false;
        try {
            if (Call(Factory,"SwitchConfig",req.Target) is not true) return false;
            busy=true;
            req.Restart.Invoke(null,[req.Start,"MAA GUI bridge"]);
            return true;
        } catch {
            busy=false;
            if (ActiveProfile==req.Target) Call(Factory,"SwitchConfig",req.From);
            throw;
        }
    }
}
