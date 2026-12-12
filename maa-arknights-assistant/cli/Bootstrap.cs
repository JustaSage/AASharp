// SPDX-License-Identifier: CC0-1.0
#if !MAA_HOST
namespace AASharp;

internal static partial class Cli
{
    // The web installer only authenticates the release and registers the package.
    // All device decisions, continuation and verification belong to the installed app.
    static string BootstrapRecord=>Path.Combine(Dir,"bootstrap-v1.json");
    static string BootstrapMutex=>DesktopId+".Bootstrap";

    static Obj SetupBrief(Obj result,Obj? host=null)
    {
        var summary=new Obj { ["installed"]=true,["version"]=BuildVersion,["ready"]=false };
        foreach (string key in new[]{"ok","state","code","stage","message","requires_user","next_action","retryable",
            "guide","screen","capture","client","index","provider","account_count","id"})
            if (result[key]!=null) summary[key]=result[key]!.DeepClone();
        if (host!=null)
            foreach (string key in new[]{"host","private_maa","tab_ready","auto_load","authorized"})
                if (host[key]!=null) summary[key]=host[key]!.DeepClone();
        if (Str(result,"state")=="preparing") summary["code"]="PREPARING";
        if (Str(result,"code")=="VERIFIED")
        {
            bool verified=Flag(result,"ok") && Str(result,"state")=="verified" && Str(result["screen"],"page")=="home"
                && Str(result["screen"],"source")=="MaaCore" && Str(host,"host")=="MAA"
                && Flag(host,"tab_ready") && Flag(host,"private_maa") && Flag(host,"auto_load") && Flag(host,"authorized")
                && Str(host,"version")==BuildVersion;
            if (!verified) return SetupBrief(Problem("VERIFICATION_INCOMPLETE","请核对 AA# 页面和游戏主页。","verify","verify",true),host);
            summary["ready"]=true;
        }
        return summary;
    }

    static Obj Preparing(string stage)=>new() { ["ok"]=true,["code"]="PREPARING",["state"]="preparing",
        ["stage"]=stage,["next_action"]="check_status" };

    static Obj BootstrapStatus()
    {
        var saved=ReadObject(BootstrapRecord,32768);
        // The host can still be displaying the previous receipt while a new
        // installation is preparing MAA or performing the final verification.
        if (Mutex.TryOpenExisting(BootstrapMutex,out var current))
        {
            current.Dispose();
            return SetupBrief(Preparing(Str(saved,"stage","maa")));
        }
        var status=DesktopRequest("desktop-status",new());
        var live=Flag(status,"ok") && Str(status,"version")==BuildVersion ? status["setup"] as Obj : null;
        if (live!=null && Str(live,"state")=="preparing") return SetupBrief(live,status);
        if (saved!=null && Str(saved,"version")==BuildVersion && !Flag(saved,"ok") &&
            (live==null || Str(saved,"id")=="" || Str(saved,"id")==Str(live,"id")))
            return SetupBrief(saved,status);
        if (live!=null) return SetupBrief(live,status);
        if (Flag(status,"ok") && Str(status,"version")==BuildVersion && Flag(status,"tab_ready") && Flag(status,"auto_load"))
            return SetupBrief(new Obj { ["ok"]=true,["code"]="INSTALLED",["state"]="installed",["next_action"]="setup" },status);
        return SetupBrief(Problem("SETUP_INTERRUPTED","当前没有正在准备的 AA#。请重新运行安装命令。","install","resume",true));
    }

    static Obj Bootstrap(string option,string? zip=null)
    {
        var installed=InstalledAssistant(new());
        if (!Flag(installed,"ok")) return installed;
        if (!string.Equals(Str(installed,"path"),Self,StringComparison.OrdinalIgnoreCase)
            || Str(installed,"bridge_sha256")!=BundledDigest)
            return InstallFailure("VERSION_CONFLICT","请从当前用户安装的 AA# 启动。");
        if (option=="--status") return BootstrapStatus();
        using var running=new Mutex(false,BootstrapMutex,out bool owner);
        if (!owner) return BootstrapStatus();
        Obj Save(Obj result,Obj? host=null)
        {
            var brief=SetupBrief(result,host);
            Atomic(BootstrapRecord,brief);
            return brief;
        }
        try
        {
            if (Active()) return Save(Problem("BUSY","请等待当前任务完成。","preflight","check_status"));
            Save(Preparing("maa"));
            var dependency=EnsureMaa(true,zip);
            if (!Flag(dependency,"ok")) return Save(dependency);
            if (!Flag(dependency,"registered") || !Flag(dependency,"auto_load"))
                return Save(Problem("BRIDGE_INCOMPLETE","无法确认 MAA 自动加载组件。","maa","inspect"));
            Save(Preparing("desktop"));
            var desktop=DesktopRequest("desktop-status",new());
            if (Str(desktop,"code")=="DESKTOP_REQUIRED")
            {
                var gui=OpenMaa();
                desktop=WaitForDesktop();
                if (Int(desktop,"pid")!=Int(gui,"pid")) return Save(Problem("BRIDGE_UPDATE_REQUIRED",
                    "请等 MAA 空闲后正常退出，再运行安装命令。","desktop","resume",true));
            }
            if (!Flag(desktop,"ok")) return Save(desktop);
            if (Str(desktop,"host")!="MAA" || !Flag(desktop,"private_maa") || !Flag(desktop,"auto_load")
                || Str(desktop,"version")!=BuildVersion)
                return Save(Problem("BRIDGE_UPDATE_REQUIRED","请等 MAA 空闲后正常退出，再运行安装命令。","desktop","resume",true));
            int pid=Int(desktop,"pid");
            for (int n=0;n<80 && !Flag(desktop,"tab_ready");n++)
            {
                Thread.Sleep(250);
                desktop=DesktopRequest("desktop-status",new());
                if (Int(desktop,"pid")!=pid) return Save(Problem("TARGET_CHANGED","MAA 已切换进程，请重新核对。","desktop","check_status"));
            }
            if (!Flag(desktop,"tab_ready")) return Save(Problem("BRIDGE_INCOMPLETE","AA# 页面尚未就绪，请检查 MAA 窗口。",
                "desktop","check_status",true),desktop);
            if (option=="--install-only")
                return Save(new Obj { ["ok"]=true,["state"]="installed",["code"]="INSTALLED",["next_action"]="setup" },desktop);
            if (!Flag(desktop,"authorized")) return Save(Problem("MCP_DISABLED","请在 AA# 标签页允许本机助手控制 MAA。",
                "desktop","enable_mcp",true),desktop);
            var checkpoint=ReadObject(ResumeFile,32768);
            var input=new Obj();
            if (Str(checkpoint,"version")==BuildVersion && checkpoint?["selection"] is Obj) input["resume"]=true;
            // A live operation owns its receipt. Reconnect to it, never start a
            // second installation or repeat an ambiguous game wake.
            var result=desktop["setup"] is Obj pending && Str(pending,"state")=="preparing"
                ? pending : DesktopRequest("setup",input);
            if (option=="--queue" || Str(result,"state")!="preparing") return Save(result,desktop);
            Save(Preparing("setup"),desktop);
            string ticket=Str(result,"id");
            var clock=Stopwatch.StartNew();
            do
            {
                Thread.Sleep(1000);
                desktop=DesktopRequest("desktop-status",new());
                if (Int(desktop,"pid")!=pid || desktop["setup"] is not Obj next || Str(next,"id")!=ticket)
                    return Save(Problem("RECEIPT_UNKNOWN","请核对正在执行的安装步骤，未重复提交。","setup","check_status"));
                result=next;
            } while (Str(result,"state")=="preparing" && clock.Elapsed<TimeSpan.FromMinutes(10));
            if (Str(result,"code")!="VERIFIED") return Save(result,desktop);
            // Final read-only check is deliberately separate from setup.
            var verified=DesktopRequest("verify",new());
            verified["id"]=ticket;
            return Save(verified,desktop);
        }
        catch(Exception error) { return Save(Failure(error)); }
    }
}
#endif
