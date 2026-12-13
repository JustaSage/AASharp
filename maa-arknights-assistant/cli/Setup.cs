// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    static Obj Problem(string code,string message,string stage="request",string next="inspect",bool user=false)
        => new() { ["ok"]=false, ["state"]=user?"waiting_for_user":"needs_attention", ["code"]=code,
            ["stage"]=stage, ["message"]=message, ["error"]=message, ["requires_user"]=user, ["retryable"]=false,
            ["next_action"]=next };

    static Obj Failure(Exception ex) => ex switch {
        QueueReview.DepotUnavailableException => Problem("DEPOT_UNVERIFIED",ex.Message,"plan","check_depot"),
        NoProtectedTasksException => Problem("NO_PROTECTED_TASKS",ex.Message,"plan","check_tasks"),
        UnauthorizedAccessException or System.ComponentModel.Win32Exception { NativeErrorCode: 5 or 740 or 1260 } =>
            Problem("PERMISSION_DENIED","当前宿主未允许该操作。保留安全策略，未改用其他通道。","access","review_host_policy",true),
        JsonException => Problem("INVALID_JSON","JSON 格式无效或包含重复字段"),
        TimeoutException => Problem("TIMEOUT",ex.Message,"runtime","check_status"),
        OperationCanceledException => Problem("CANCELLED","操作已取消，先核对状态再继续"),
        _ => Problem("OPERATION_FAILED",ex.Message)
    };

    static void Options(Obj p, params string[] allowed)
    {
        foreach (var (key,value) in p)
        {
            Require(allowed.Contains(key), "未知参数 "+key);
            Require(value is JsonValue v && (key switch {
                "upgrade" or "migrate" or "terminal" or "resume" or "replace" or "create" or "apply" or "rollback" or "accept" => v.TryGetValue<bool>(out _),
                "index" => v.TryGetValue<int>(out int n) && n is >=0 and <=999999,
                _ => v.TryGetValue<string>(out string? s) && s.Length is >0 and <=2048 && !s.Any(char.IsControl)
            }),"参数类型或范围无效 "+key);
        }
        if (p.ContainsKey("client")) Require(EmulatorGames.ContainsKey(Str(p,"client")),"不支持的游戏客户端");
        if (p.ContainsKey("provider")) Require(Str(p,"provider") is "mumu" or "adb","不支持的模拟器");
    }

    static void SetupOptions(Obj p)
    {
        Options(p,"host","provider","manager","index","client","replace","resume","create","offline_maa","apk","account");
        if (p.ContainsKey("account"))
            Require(Str(p,"account").Length<=128,"请提供完整的脱敏登录名");
    }

    static Obj Invoke(string action,Obj p)
    {
        try
        {
            switch (action)
            {
                case "desktop-status": Options(p); return DesktopRequest("desktop-status",p);
                case "install": Options(p,"host","migrate","upgrade","terminal"); return InstallAssistant(p);
                case "self-update":
                    Options(p,"apply","rollback","manifest");
                    Require(!Flag(p,"apply") || !Flag(p,"rollback"),"不能同时升级和回滚");
                    if (Flag(p,"apply") || Flag(p,"rollback")) Require(!Active(),"工作流尚未结束");
                    return SelfUpdate(p);
                case "inventory":
                    Options(p,"host");
                    return new Obj { ["ok"]=true,["state"]="inventory_only",["live_bridge"]="unverified",
                        ["bundle"]=BundleInfo(), ["installation"]=InstalledAssistant(p), ["maa"]=EnsureMaa(false),
                        ["emulators"]=Emulators(new()) };
                case "emulators": return Emulators(p);
                case "connect": Options(p,"provider","manager","index","client","replace"); return Provision(action,p);
                case "verify": Options(p,"host"); return Provision(action,p);
                case "setup":
                    SetupOptions(p);
                    return Provision(action,p);
                default:
                    if (action is "start" or "status" or "doctor") ReconcileWorker();
                    return Dispatch(action,p);
            }
        }
        catch (Exception e) { return Failure(e); }
    }

    static string ResumeFile => Path.Combine(Dir,"setup-v1.json");
    static Obj Provision(string action,Obj input,bool connectForCheck=false)
    {
        using var lease=Lock();
        if (Active()) return Problem("BUSY","存在进行中的工作流，保留现场","preflight","check_status");
        bool setup=action=="setup", inspect=action=="verify";
        var p=input.DeepClone().AsObject();
        var saved=Flag(p,"resume") ? ReadObject(ResumeFile,32768) : null;
        if (Flag(p,"resume") && (saved?["selection"] is not Obj || Str(saved,"version")!=BuildVersion))
            return Problem("NO_CHECKPOINT","未找到同版本的接续记录，请重新盘点","preflight","inventory");
        if (saved?["selection"] is Obj previous)
            foreach (var (k,v) in previous)
                if (k is "host" or "client" or "index" or "provider" or "manager")
                {
                    if (p.ContainsKey(k) && !JsonNode.DeepEquals(p[k],v))
                        return Problem("TARGET_CHANGED","选择与上次安装不符，请重新开始安装","preflight");
                    p[k]=v?.DeepClone();
                }
        string stage="install";
        Obj report=new() { ["version"]=BuildVersion,["mode"]=action,["live_bridge"]="unverified" };
        void Save(string state)
        {
            if (!setup) return;
            var selection=new Obj();
            foreach (string key in new[]{"host","client","index","provider","manager"})
                if (p.ContainsKey(key)) selection[key]=p[key]?.DeepClone();
            Atomic(ResumeFile,new Obj { ["version"]=BuildVersion,["stage"]=stage,["state"]=state,
                ["selection"]=selection, ["created"]=report["created"]?.DeepClone() ?? saved?["created"]?.DeepClone(),
                ["updated"]=Now() });
        }
        Obj Finish(Obj result)
        {
            result["stage"]??=stage;
            result["requires_user"]??=false;
            result["retryable"]??=false;
            result["next_action"]??=Flag(result,"ok")?"none":"inspect";
            foreach(var (key,value) in report) if(!result.ContainsKey(key)) result[key]=value?.DeepClone();
            if (Str(result,"code")!="PERMISSION_DENIED") Save(Str(result,"code"));
            return result;
        }
        try
        {
            if (!InMaaHost && (setup || p.ContainsKey("host")))
            {
                var installation=setup?InstallAssistant(p):InstalledAssistant(p);
                if (!Flag(installation,"ok")) return Finish(installation);
                if (Str(installation,"sha256")!=BinaryHash(Self))
                    return Finish(Problem("VERSION_CONFLICT","当前入口不是已登记的同版命令",stage));
                report["host_state"]=Str(installation,"host_state");
                report["cli"]=Str(installation,"path");
            }
            else report["host_state"]="standalone";
            if (!InMaaHost) report["bundle"]=BundleInfo();
            stage="maa"; Save("CHECKING_MAA");
            var maa=EnsureMaa(setup,Str(p,"offline_maa") is {Length:>0} local ? local : null);
            if (!Flag(maa,"ok")) return Finish(maa);
            if (!Flag(maa,"registered")) return Finish(Problem("MAA_NOT_REGISTERED","尚未安装 AA# 安装的 MAA",stage,"setup"));
            report["maa_version"]=Str(maa,"version");
            stage="bridge";
            var gui=Connected(!inspect,true);
            if (!Flag(gui,"idle")) return Finish(Problem("BUSY","MAA 正忙，未更改配置",stage,"check_status"));
            report["live_bridge"]="connected";
            report["pid"]=Int(gui,"pid");
            if (!Flag(gui["injected_label"],"window") || !Flag(gui["injected_label"],"tray"))
                return Finish(Problem("BRIDGE_INCOMPLETE","未能核对窗口和托盘的桥接标记",stage));
            if (Str(gui,"connection")!="adb") return Finish(Problem("UNSUPPORTED_PROVIDER","保留现有非安卓目标",stage));
            if (inspect && (Str(gui,"address")=="" || Str(gui,"adb")=="" || Flag(gui,"auto_detect") || Flag(gui,"detect_once")))
                return Finish(Problem("UNBOUND_DEVICE","未固定安卓目标，请核对连接",stage,"connect"));
            stage="emulator"; Save("CHECKING_EMULATOR");
            p["create"]=setup && !p.ContainsKey("index") && Flag(input,"create",true) && Str(gui,"address")=="";
            if (saved?["created"]!=null) p["expected_created"]=saved["created"]!.DeepClone();
            var device=PrepareEmulator(p,gui,!inspect,false);
            if (!Flag(device,"ok"))
            {
                if (setup && Str(device,"code")=="MUMU_NOT_FOUND" && Str(gui,"address")=="" &&
                    !p.ContainsKey("manager") && !p.ContainsKey("index")) return Finish(ProvideMuMu());
                return Finish(device);
            }
            if (saved?["created"]!=null && !JsonNode.DeepEquals(device["created"],saved["created"]))
                return Finish(Problem("TARGET_CHANGED","原实例已更换，未安装或启动游戏",stage));
            foreach (var key in new[]{"index","client","provider","manager"})
                if(device[key]!=null) p[key]=device[key]!.DeepClone();
            if (device["created"]!=null) p["expected_created"]=device["created"]!.DeepClone();
            foreach (var key in new[]{"provider","index","client","game","created","keep_alive"})
                report[key]=device[key]?.DeepClone();
            if (Str(device,"game")=="missing" && setup)
            {
                stage="game"; Save("GAME_MISSING");
                var installed=ProvideGame(device,Str(p,"apk"));
                if (!Flag(installed,"ok")) return Finish(installed);
                var refreshed=PrepareEmulator(p,gui,false,false);
                if (!Flag(refreshed,"ok")) return Finish(refreshed);
                if (!SameDevice(device,refreshed)) return Finish(Problem("TARGET_CHANGED","安装期间目标改变",stage));
                device=refreshed;
                report["game"]=Str(device,"game");
            }
            if (Str(device,"game")!="installed") return Finish(Problem("GAME_MISSING","未确认指定客户端已安装","game","setup"));
            stage="connection";
            bool enhance=Str(device,"provider")=="mumu" && Flag(device,"keep_alive",true);
            bool matched=DeviceMatches(device,gui) && !Flag(gui,"auto_detect") && !Flag(gui,"detect_once")
                && (!enhance || (Flag(gui["mumu_capture"],"preset_active") && Flag(gui["mumu_capture"],"enabled") &&
                    Str(gui["mumu_capture"],"touch_mode")=="MumuExtras"));
            if (!matched)
            {
                if (inspect || Str(device,"provider")!="mumu" || (!Flag(p,"replace") &&
                    (Str(gui,"address")!="" || Str(gui,"adb")!="")))
                    return Finish(Problem("BINDING_CONFLICT","已有配置与目标不符。保留设置，需确认目标后再连接",stage,"review_target",true));
                if (Int(gui,"connection_api")!=1 ||
                    (enhance && !Flag(gui["mumu_capture"],"enabled") && !Flag(gui,"mumu_direct_enable")))
                    return Finish(Problem("BRIDGE_UPDATE_REQUIRED","请在空闲时正常退出旧版 MAA，再用新版入口接续",stage,"resume",true));
                var request=new Obj { ["pid"]=Int(gui,"pid"),["expected_profile"]=Str(gui,"profile"),
                    ["expected_address"]=Str(gui,"address"),["expected_adb"]=Str(gui,"configured_adb"),
                    ["expected_client"]=Str(gui,"client"),["expected_detect"]=Flag(gui,"detect_once"),
                    ["expected_always"]=Flag(gui,"auto_detect"),["replace"]=Flag(p,"replace"),["enhance"]=enhance };
                foreach(string k in new[]{"root","address","adb","client"}) request[k]=device[k]?.DeepClone();
                try { Rpc("bind_connection",request,30); }
                catch(TimeoutException)
                {
                    return Finish(Problem("RECEIPT_UNKNOWN","请在 MAA 中核对当前连接，未重复绑定",stage,"verify",true));
                }
            }
            var bound=Connected();
            if (!DeviceMatches(device,bound) || Int(gui,"pid")!=Int(bound,"pid") || Str(gui,"profile")!=Str(bound,"profile")
                || !Flag(bound,"idle") || Flag(bound,"auto_detect") || Flag(bound,"detect_once"))
                return Finish(Problem("TARGET_CHANGED","连接回读与原目标不一致",stage));
            if (!inspect) RememberEmulator(device,bound);
            report["profile_count"]=ProfileInventory(bound).Count;
            if (action=="connect") return Finish(new Obj{["ok"]=true,["state"]="bound",["code"]="BOUND"});
            if (setup)
            {
                stage="game"; Save("OPENING_GAME");
                var opened=PrepareEmulator(p,bound,true,true);
                if (!Flag(opened,"ok")) return Finish(opened);
                if (!SameDevice(opened,device)) return Finish(Problem("TARGET_CHANGED","游戏启动期间目标变化",stage));
            }
            stage="verify"; Save("CHECKING_SCREEN");
            var verified=VerifyScreen(bound,device,setup,report,connectForCheck,Str(p,"account"));
            return Finish(verified);
        }
        catch(Exception error)
        {
            var result=Failure(error);
            if (Str(result,"stage")!="access") result["stage"]=stage;
            return Finish(result);
        }
    }

    static bool SameDevice(Obj first,Obj next) => new[]{"manager","index","created","client","address","adb","provider"}
        .All(k=>JsonNode.DeepEquals(first[k],next[k]));

    static Obj VerifyScreen(Obj gui,Obj device,bool setup,Obj report,bool connectForCheck,string account="",bool afterWake=false)
    {
        if (!Flag(gui["mumu_capture"],"connected"))
        {
            if (!setup && !connectForCheck) return Problem("CAPTURE_NOT_CONNECTED","MAA 尚未连接设备，未发起截图测试","verify","setup");
            if (Flag(gui["mumu_capture"],"bridge_connection"))
                return Problem("CONFIRM_DEVICE","请先确认桥接索引对应的实例","verify","review_target",true);
            var response=Rpc("capture_connect",new Obj { ["pid"]=Int(gui,"pid"), ["address"]=Str(gui,"address"),
                ["client"]=Str(gui,"client") },45);
            Require(Int(response,"pid")==Int(gui,"pid") && Str(response,"address")==Str(gui,"address")
                && Str(response,"client")==Str(gui,"client"),"引擎连接目标不一致");
        }
        bool Stable()
        {
            var current=Connected();
            return Same(gui,current) && Flag(current,"idle") && DeviceMatches(device,current) &&
                Str(current["run"],"id")==Str(gui["run"],"id") && !Flag(current,"auto_detect") && !Flag(current,"detect_once");
        }
        var clock=Stopwatch.StartNew();
        bool first=true;
        string page;
        do
        {
            if (!Stable()) return Problem("TARGET_CHANGED","验收期间目标已改变","verify");
            var png=CaptureFrame(gui);
            var seen=AccountReader.Vision(png,Str(gui,"maa_dir"),Str(gui,"client"));
            page=seen.Sensitive ? "authentication" : seen.Step switch {
                "主界面设置"=>"home","账号管理" or "帳號管理" or "进入标题页"=>"title","展开账号列表" or "展开登录记录"=>"account_manager",
                "关卡快捷菜单"=>"stage","返回标题入口"=>"settings",_=>seen.Rows.Length>0?"account_manager":"unknown" };
            report["screen"]=new Obj { ["source"]="MaaCore", ["width"]=PngInt(png,16), ["height"]=PngInt(png,20), ["page"]=page };
            if (!Stable()) return Problem("TARGET_CHANGED","验收期间目标已改变","verify");
            if (first)
            {
                first=false;
                var cap=CaptureDiagnostic(Connected());
                report["capture"]=new Obj { ["method"]=Str(cap,"selected_method"), ["input"]=Str(cap,"input_status") };
                if (Str(device,"provider")=="mumu" && Flag(device,"keep_alive",true) &&
                    !(Str(cap,"selected_method")=="MumuExtras" && Str(cap,"display_target")=="package" &&
                      Str(cap,"display_client")==Str(gui,"client") && Str(cap,"input_status")=="ready" &&
                      Str(gui["mumu_capture"],"touch_mode")=="MumuExtras" && Int(cap,"instance_index",-1)==Int(device,"index")))
                    return Problem("MUMU_CAPTURE_UNVERIFIED","未同时确认游戏显示屏、增强截图和触控就绪","verify","review_capture");
#if MAA_HOST
                // The MAA guide belongs to the configured desktop. Game authentication
                // and account selection are separate steps and must not hold it open.
                if (!afterWake && FinishFirstRun(gui,report,setup,account) is Obj blocked) return blocked;
#endif
            }
            if (page!="unknown" || !setup || clock.Elapsed.TotalSeconds>=90) break;
            Thread.Sleep(1500);
        } while(true);
        if (page=="authentication")
            return Problem("GAME_LOGIN_REQUIRED","游戏要求身份验证，请在模拟器里完成后继续。","verify","resume",true);
        if (page is "title" or "account_manager")
        {
            if (afterWake) return Problem("GAME_WAKE_UNVERIFIED","唤醒后仍停在登录页，未重复提交。","wake","review_screen",true);
            if (!SupportsAccounts(Str(gui,"client")))
                return Problem("ACCOUNT_SELECTION_REQUIRED","该客户端不支持自动选择账号，请在游戏中进入主页。","verify","resume",true);
            if (!setup) return Problem("GAME_WAKE_AVAILABLE","游戏位于标题或账号管理页。运行准备环境可识别并唤醒已保存账号。","verify","setup");
            return WakeForSetup(gui,device,report,account);
        }
        if (page!="home") return Problem("SCREEN_UNVERIFIED","未确认游戏主界面，请核对当前游戏画面。","verify","review_screen",true);
        return new Obj { ["ok"]=true, ["state"]="verified", ["code"]="VERIFIED" };
    }

    static Obj WakeForSetup(Obj gui,Obj device,Obj report,string account)
    {
        string client=Str(gui,"client");
        void BeforeWake()
        {
            var current=Connected();
            Require(Same(gui,current) && DeviceMatches(device,current) && Flag(current,"idle") &&
                !Flag(current,"auto_detect") && !Flag(current,"detect_once") &&
                Str(current["run"],"id")==Str(gui["run"],"id"),"准备期间目标或任务已改变，未唤醒账号");
        }
        var found=Scan(gui,BeforeWake,prepareSwitch:true,setupOnly:true);
        if (Flag(found,"sensitive"))
            return Problem("GAME_LOGIN_REQUIRED","游戏要求身份验证，请在模拟器里完成后继续。","wake","resume",true);
        if (!Flag(found,"ok") || !Flag(found,"complete"))
            return Problem("ACCOUNT_SCAN_INCOMPLETE",Str(found,"reason","未能核对已保存的账号，请检查游戏画面。"),"wake","review_screen",true);
        var names=ValidateAccounts(found["accounts"],client);
        report["account_count"]=names.Length;
        int index=account=="" ? Int(found,"current_index",-1) : Array.IndexOf(names,account);
        if (index<0 || index>=names.Length)
            return Problem("ACCOUNT_SELECTION_REQUIRED","请从已保存账号中选择完整的脱敏登录名，再通过 account 指定。","wake","select_account",true);
        string selector=Selectors(found["accounts"],client)[index];
        BeforeWake();
        var proof=new SwitchProof(gui,selector);
        var args=new Obj { ["pid"]=Int(gui,"pid"), ["mode"]="switch", ["account"]=selector,
            ["expected_profile"]=Str(gui,"profile"), ["client"]=client, ["address"]=Str(gui,"address") };
        report["wake"]="submitted";
        string receipt;
        try { receipt=Str(Rpc("start",args),"id"); }
        catch (TimeoutException) { receipt=""; }
        if (receipt=="") return Problem("RECEIPT_UNKNOWN","未收到唤醒回执，请核对 MAA，勿重复提交。","wake","check_status");
        var clock=Stopwatch.StartNew();
        while (true)
        {
            var current=Connected();
            var run=current["run"];
            if (!Same(gui,current) || !DeviceMatches(device,current) || Str(run,"id")!=receipt)
                return Problem("TARGET_CHANGED","唤醒期间目标或任务已改变，已停止核对。","wake","check_status");
            if (Flag(current,"idle"))
            {
                if (Str(run,"state")=="completed")
                {
                    try { report["wake"]=proof.Verify(()=>{}); }
                    catch (InvalidOperationException) { report["wake"]="unverified"; }
                }
                else report["wake"]=Str(run,"state","unverified");
                var result=VerifyScreen(current,device,true,report,true,afterWake:true);
                if (Flag(result,"ok") && Str(report,"wake") is not ("current_ocr" or "selected_row"))
                    return Problem("GAME_WAKE_UNVERIFIED","已看到游戏主页，但未核对唤醒账号，请检查 MAA。","wake","review_screen",true);
                return result;
            }
            if (clock.Elapsed>=TimeSpan.FromMinutes(3))
            {
                Rpc("stop",new Obj { ["pid"]=Int(gui,"pid"), ["expected_receipt"]=receipt });
                return Problem("GAME_WAKE_TIMEOUT","已请求停止超时的唤醒，请核对 MAA 和游戏画面。","wake","review_screen",true);
            }
            Thread.Sleep(500);
        }
    }
}
