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
        if (Str(result,"code")=="PERMISSION_DENIED")
        {
            // Older records may lack the action, or still advertise a retry.
            var denied=PermissionDenied(Str(result,"stage","access"));
            if (result["id"]!=null) denied["id"]=result["id"]!.DeepClone();
            result=denied;
        }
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

    // Only a live reader or the private cache can add a transfer. Never copy
    // byte counts or paths from an old bootstrap receipt or another process.
    static Obj SavedTransfer(Obj brief,Obj? previous=null)
    {
        string code=Str(brief,"code");
        bool interrupted=code=="RECEIPT_UNKNOWN" && Str(previous,"version")==BuildVersion &&
            Str(previous,"stage")=="maa" && Str(previous,"state")=="preparing";
        if (!interrupted && code is not ("DESKTOP_REQUIRED" or "MAA_DOWNLOAD_FAILED" or
            "MAA_DOWNLOAD_TIMEOUT" or "MAA_DOWNLOAD_PAUSED" or "MAA_INSTALL_BUSY")) return brief;
        string dest=Path.GetDirectoryName(PrivateMaaExe)!;
        if (File.Exists(Path.Combine(Path.GetDirectoryName(dest)!,".maa-install.claim")) ||
            MaaProgress.Saved(dest) is not {} saved) return brief;
        bool network=code is "MAA_DOWNLOAD_FAILED" or "MAA_DOWNLOAD_TIMEOUT";
        var note=(network ? "请检查网络连接。" : "")+saved.Summary(true)+"。可打开 AA# 或请助手继续安装。";
        var result=Problem(network ? code : "MAA_DOWNLOAD_SAVED",note,"maa","resume",true);
        if (Flag(brief,"installed")) result=SetupBrief(result);
        result["transfer"]=saved.Payload();
        return result;
    }

    static Obj BootstrapStatus(Obj? desktop=null)
    {
        if (Str(desktop,"code")=="PERMISSION_DENIED") return SetupBrief(desktop!);
        var saved=ReadObject(BootstrapRecord,32768);
        if ((desktop==null || Str(desktop,"code")=="DESKTOP_REQUIRED") &&
            MaaTransferView.Read(Path.Combine(LocalPrograms,"AASharp")) is {} progress)
        {
            var brief=SetupBrief(Preparing("maa"));
            brief["transfer"]=progress.Payload();
            brief["message"]=progress.Summary(true)+"。请稍后再查询进度。";
            return brief;
        }
        // The host can still be displaying the previous receipt while a new
        // installation is preparing MAA or performing the final verification.
        if (Mutex.TryOpenExisting(BootstrapMutex,out var current))
        {
            current.Dispose();
            return SetupBrief(Preparing(Str(saved,"stage","maa")));
        }
        var status=desktop ?? DesktopRequest("desktop-status",new());
        var result=ResolveBootstrap(saved,status);
        return Str(status,"code")=="DESKTOP_REQUIRED" ? SavedTransfer(result,saved) : result;
    }

    static Obj ResolveBootstrap(Obj? saved,Obj status)
    {
        if (Str(saved,"version")!=BuildVersion) saved=null;
        bool online=Flag(status,"ok");
        if (!online && Str(status,"code")!="DESKTOP_REQUIRED") return SetupBrief(status);
        if (online)
        {
            if (Str(status,"version")!=BuildVersion || Str(status,"host")!="MAA" ||
                !Flag(status,"private_maa") || !Flag(status,"auto_load"))
                return SetupBrief(Problem("BRIDGE_UPDATE_REQUIRED","请等 MAA 空闲后退出，再从 AA# 打开。","desktop","open_desktop",true),status);
            if (!Flag(status,"tab_ready"))
                return SetupBrief(Problem("BRIDGE_INCOMPLETE","请等待 MAA 加载 AA# 标签页。","desktop","check_status"),status);
            if (!Flag(status,"authorized"))
                return SetupBrief(Problem("MCP_DISABLED","请在 AA# 标签页查看本机控制授权。","desktop","enable_mcp",true),status);
            // A later GUI installation can succeed without writing a bootstrap
            // receipt. A verified current host supersedes download failures only.
            if (Str(saved,"code") is "MAA_DOWNLOAD_FAILED" or "MAA_DOWNLOAD_TIMEOUT" or
                "MAA_DOWNLOAD_PAUSED" or "MAA_INSTALL_BUSY" or "MAA_INVALID_PACKAGE" ||
                (Str(saved,"state")=="preparing" && Str(saved,"stage")=="maa")) saved=null;
        }
        var live=online ? status["setup"] as Obj : null;
        if (Str(live,"state")=="preparing") return SetupBrief(live!,status);

        // A new operation can start directly in MAA, without going through
        // this bootstrapper. An older id-less failure must not mask its result.
        // A failed *final* check of the same ticket still wins over the
        // original setup success. Never treat a cached success as live proof.
        if (saved!=null && (!Flag(saved,"ok") || Str(saved,"state")=="preparing"))
        {
            bool pending=Str(saved,"state")=="preparing";
            bool same=Str(saved,"id")!="" && Str(saved,"id")==Str(live,"id");
            bool newer=Num(status,"setup_changed_at")>Num(saved,"recorded_at");
            bool final=same && !pending && Str(saved,"code")!="RECEIPT_UNKNOWN";
            if (live==null || final || (!newer && !(same && pending)))
            {
                if (!pending) return SetupBrief(saved,status);
                return SetupBrief(Problem("RECEIPT_UNKNOWN","上次准备结果尚未确认，请查看 MAA，不要重复提交。","setup","check_status"),status);
            }
        }
        if (live!=null) return SetupBrief(live,status);
        if (!online) return SetupBrief(status);
        return SetupBrief(new Obj { ["ok"]=true,["code"]="INSTALLED",["state"]="installed",["next_action"]="setup" },status);
    }

    static Obj DesktopReadiness(Obj status)
    {
        Obj brief;
        try { brief=BootstrapStatus(status); }
        catch (Exception ex) when (AccessDenied(ex) || ex is IOException or InvalidOperationException or JsonException)
        {
            brief=Failure(ex);
        }
        var summary=new Obj { ["ready"]=Flag(brief,"ready") };
        foreach (string key in new[]{"state","code","stage","next_action","requires_user","retryable","transfer"})
            if (brief[key]!=null) summary[key]=brief[key]!.DeepClone();
        if (Flag(brief,"ready") && status["setup_changed_at"]!=null)
            summary["verified_at"]=status["setup_changed_at"]!.DeepClone();
        status["readiness"]=summary;
        if (Distribution.GuideHealth() is Obj guides) status["guide_health"]=guides;
        if (Str(summary,"code")=="PERMISSION_DENIED" || (Str(status,"code")=="DESKTOP_REQUIRED" &&
            Flag(summary["transfer"],"can_resume")))
        {
            // An offline desktop is not an instruction to launch after denial.
            foreach (string key in new[]{"next_action","requires_user","retryable","message"})
                status[key]=brief[key]!.DeepClone();
        }
        else if (Str(status,"code")=="DESKTOP_REQUIRED" && Str(summary,"next_action")=="check_status")
        {
            // The installer can already be running before the first desktop
            // connection. Do not give clients contradictory instructions.
            status["next_action"]="check_status";
            status["requires_user"]=false;
            status["message"]=summary["transfer"]!=null ? Str(brief,"message") : Str(summary,"state")=="preparing"
                ? "正在准备 MAA，请稍后再查询进度。" : "准备结果尚未确认，请先核对状态。";
        }
        if (Str(status,"code")=="DESKTOP_REQUIRED" && status["error"]!=null && status["message"]!=null)
            status["error"]=status["message"]!.DeepClone();
        return status;
    }

    static Obj Bootstrap(string option,string? zip=null)
    {
        var installed=InstalledAssistant(new());
        if (!Flag(installed,"ok")) return installed;
        if (!string.Equals(Str(installed,"path"),Self,StringComparison.OrdinalIgnoreCase)
            || Str(installed,"bridge_sha256")!=BundledDigest)
            return InstallFailure("VERSION_CONFLICT","请从当前用户安装的 AA# 启动。");
        Obj result;
        try { result=RunBootstrap(option,zip); }
        catch (Exception ex) when (AccessDenied(ex))
        {
            result=SetupBrief(PermissionDenied(option=="--status"?"status":"setup"));
        }
        if (Distribution.GuideHealth() is Obj guides) result["guide_health"]=guides;
        return result;
    }

    static Obj RunBootstrap(string option,string? zip)
    {
        if (option=="--status") return BootstrapStatus();
        using var running=new Mutex(false,BootstrapMutex,out bool owner);
        if (!owner) return BootstrapStatus();
        Obj Save(Obj result,Obj? host=null)
        {
            var brief=SetupBrief(result,host);
            var record=brief.DeepClone().AsObject();
            record["recorded_at"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Atomic(BootstrapRecord,record);
            return brief;
        }
        try
        {
            if (Active()) return Save(Problem("BUSY","请等待当前任务完成。","preflight","check_status"));
            Save(Preparing("maa"));
            var dependency=EnsureMaa(true,zip);
            if (!Flag(dependency,"ok")) return SavedTransfer(Save(dependency));
            if (!Flag(dependency,"registered") || !Flag(dependency,"auto_load"))
                return Save(Problem("BRIDGE_INCOMPLETE","无法确认 MAA 自动加载组件。","maa","inspect"));
            Save(Preparing("desktop"));
            var desktop=DesktopRequest("desktop-status",new());
            if (Str(desktop,"code")=="DESKTOP_REQUIRED")
            {
                var gui=OpenMaa();
                desktop=WaitForDesktop();
                if (Str(desktop,"code")=="PERMISSION_DENIED") return Save(desktop);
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
                if (Str(desktop,"code")=="PERMISSION_DENIED") return Save(desktop);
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
            string ticket=Str(result,"id");
            var waiting=Preparing("setup");
            waiting["id"]=ticket;
            Save(waiting,desktop);
            var clock=Stopwatch.StartNew();
            do
            {
                Thread.Sleep(1000);
                desktop=DesktopRequest("desktop-status",new());
                if (Str(desktop,"code")=="PERMISSION_DENIED") return Save(desktop);
                if (Int(desktop,"pid")!=pid || desktop["setup"] is not Obj next || Str(next,"id")!=ticket)
                {
                    var lost=Problem("RECEIPT_UNKNOWN","请核对正在执行的安装步骤，未重复提交。","setup","check_status");
                    lost["id"]=ticket;
                    return Save(lost);
                }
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
