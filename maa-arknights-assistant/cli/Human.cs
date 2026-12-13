// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    const string HumanHelp = """
        AA# for Arknights

          aa#                 Open MAA with AA#
          aa# bootstrap       Finish installation and check the game screen
          aa# setup           Set up MAA and the emulator
          aa# setup --resume  Continue after a prompt
          aa# verify          Check the game screen
          aa# desktop-status  Check setup progress
          aa# schedule        See MAA timers, wake times and conflicts
          aa# updates         See MAA and game resource update status
          aa# plan            Check tasks, limits and approvals without starting
          aa# plan --all      Preview the same tasks for every saved account
          aa# plan --profiles Check all MAA profiles or name them in order
          aa# plan --protect  Preview with inventory protection for this run
          aa# profiles        List MAA profile names and wake-up settings
          aa# status          Check connection and progress
          aa# start           Run the current MAA task list
          aa# stop            Stop the current run
          aa# call maa_status Call an MCP tool once and print JSON
        """;

    // Convenience forms only apply to previews. Never infer an execution
    // request, a login list, or consent from a human-readable command.
    static Obj ReadPlanOptions(string[] args)
    {
        var result=new Obj();
        if (args.Count(x=>x=="--protect")==1)
        {
            result["preserve_inventory"]=true;
            args=args.Where(x=>x!="--protect").ToArray();
            if (args.Length==0) return result;
        }
        if (args is ["--all"]) { result["scope"]="all"; return result; }
        if (args is ["--profiles",..])
        {
            var names=args[1..];
            Require(names.All(n=>!n.StartsWith("--",StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(n)),
                "请用 aa# plan --help 查看预览选项");
            result["scope"]="profiles";
            if (names.Length!=0) result["profiles"]=AccountStrings(names);
            return result;
        }
        throw new ArgumentException("Use aa# plan --help to check the preview options.");
    }

    static Obj OpenMaa()
    {
        using var guard=Lock();
        Require(!Active(),"A workflow is already running.");
        var gui=Connected(launch:true,skipAutoRun:true);
        return new() { ["ok"]=true, ["connected"]=true, ["pid"]=Int(gui,"pid"),
            ["idle"]=Flag(gui,"idle"), ["client"]=Str(gui,"client") };
    }

    static int PrintResult(string action,Obj result,bool machine)
    {
        Console.WriteLine(machine ? Json(result) : Human(action,result));
        return Flag(result,"ok") ? 0 : 1;
    }

    static string StateName(string state) => state switch {
        "idle"=>"Idle", "running"=>"Running", "starting"=>"Starting", "stopped"=>"Stopped",
        "completed"=>"Completed", "failed"=>"Failed", "queued"=>"Queued", "preparing"=>"Preparing",
        "needs_attention"=>"Action needed", "waiting_for_user"=>"Waiting for you", "scanning"=>"Checking accounts",
        "task"=>"Running task", "switch"=>"Switching accounts", "daily" or "remaining"=>"Running daily tasks",
        "stopping"=>"Stopping", "syncing"=>"Syncing accounts", "installed"=>"Installed", "verified"=>"Verified",
        "missing"=>"Missing", "registered"=>"Registered", "found"=>"Found", "available"=>"Update available",
        "in_progress"=>"Updating", "applied"=>"Updated", _=>"Unknown" };

    static string HumanFailure(string action, Obj r)
    {
        string code=Str(r,"code",Str(r,"reason")).ToUpperInvariant();
        if (code=="PERMISSION_DENIED") return "Access denied. Check the host's permissions.";
        if (r["connected"] is not null && !Flag(r,"connected"))
            return "MAA is disconnected. Open AA# and check the connection.";
        string message=code switch {
            "DESKTOP_RUNNING"=>"Close AA# and its MAA window before updating.",
            "MAA_DESTINATION_OCCUPIED"=>"AA# could not verify the MAA installation folder. Your files were kept. Check the folder before retrying.",
            "MAA_DOWNLOAD_FAILED" or "MAA_DOWNLOAD_TIMEOUT"=>"Could not download MAA. Check your connection and try again.",
            "INSUFFICIENT_SPACE"=>"Free up disk space and run setup again.",
            "MUMU_SETUP_REQUIRED"=>"Finish the MuMu installer, then run setup again.",
            "MUMU_DOWNLOAD_FAILED" or "MUMU_SIGNATURE_INVALID"=>"Could not verify the MuMu installer. Check the official download.",
            "MUMU_PLATFORM_UNVERIFIED"=>"Install a compatible emulator for this Windows device first.",
            "GAME_DOWNLOAD_FAILED"=>"Could not download Arknights. Check the official download and retry.",
            "MAA_GUIDE_UNVERIFIED" or "VERIFICATION_INCOMPLETE"=>"Check the AA# tab and the Arknights home screen.",
            "SETUP_INTERRUPTED"=>"Run the installation command again to continue.",
            "MAA_INSTALL_BUSY"=>"AA# is already setting up MAA. Wait for setup to finish.",
            "MAA_INVALID_PACKAGE"=>"The MAA package could not be verified. Use the original supported ZIP.",
            "RESOURCE_APPROVAL"=>"Check resource use in aa# plan. Nothing started.",
            "DEPOT_UNVERIFIED" or "NO_PROTECTED_TASKS"=>ReviewIssue(code,false)+".",
            "BUSY"=>"A task is in progress. Run aa# status to check it.",
            "MCP_DISABLED"=>"Enable local MCP control in AA#.",
            "DESKTOP_REQUIRED"=>"Open AA# from the Start menu.",
            "RECEIPT_UNKNOWN"=>"The request may have been accepted. Check aa# status before retrying.",
            "TIMEOUT" or "COMMAND_TIMEOUT"=>"Timed out. Check status before trying again.",
            "CANCELLED"=>"Cancelled.",
            "INVALID_ARGUMENT" or "INVALID_JSON"=>"Invalid arguments. Run aa# help.",
            "GAME_LOGIN_REQUIRED"=>"Sign in to Arknights in the emulator.",
            "GAME_WAKE_AVAILABLE"=>"A saved game account may be available. Run aa# setup.",
            "GAME_WAKE_UNVERIFIED"=>"Could not confirm that the game reached the home screen. Check the emulator.",
            "ACCOUNT_SELECTION_REQUIRED"=>"Choose a saved account in the game, then resume setup.",
            "MAA_AGREEMENT_REQUIRED"=>"Review the MAA agreement in the app before continuing.",
            "GAME_MISSING"=>"Install Arknights in the selected emulator.",
            "MUMU_NOT_FOUND" or "NO_INSTANCES"=>"No MuMu instance found. Check the emulator in AA#.",
            "SELECTION_REQUIRED" or "MANAGER_SELECTION_REQUIRED"=>"Select a MuMu instance in AA#.",
            "ADB_UNAUTHORIZED"=>"Approve the connection in the emulator.",
            "BOOT_TIMEOUT" or "ADB_NOT_READY" or "MANUAL_START_REQUIRED"=>"Start the emulator and wait for it to finish booting.",
            "BINDING_CONFLICT" or "TARGET_CHANGED" or "CONFIRM_DEVICE" or "UNBOUND_DEVICE"=>"Check the selected emulator in AA#.",
            "CAPTURE_NOT_CONNECTED" or "ADB_UNVERIFIED"=>"MAA is disconnected from the emulator. Check the device in AA#.",
            "MUMU_CAPTURE_UNVERIFIED"=>"Check MuMu capture settings in MAA.",
            "SCREEN_UNVERIFIED"=>"Open the Arknights home screen and try again.",
            "BRIDGE_UPDATE_REQUIRED"=>"Exit MAA when idle.",
            "BRIDGE_INCOMPLETE" or "VERSION_CONFLICT"=>"Reopen MAA from the installed AA# app.",
            "MAA_NOT_REGISTERED" or "MAA_MISSING" or "NO_CHECKPOINT"=>"Run aa# setup to get started.",
            "GUI_BUSY" or "BINARY_BUSY"=>"MAA is busy. Wait for it to finish.",
            "HOST_CONFLICT"=>"The existing skill was left unchanged. Review it in AA#.",
            "UPDATE_KEY_UNAVAILABLE" or "UNTRUSTED_RELEASE" or "UPDATE_REPLAY"=>"The update could not be verified.",
            "UPDATE_OFFLINE"=>"The update server is unreachable.",
            _ when Str(r,"state")=="update_in_progress"=>"MAA is updating. Wait for it to finish.",
            _ when action==""=>"Check the command and arguments with aa# help.",
            _ when action=="accounts"=>"Could not verify the account list. Check the login screen.",
            _ when action=="start"=>"Could not start. Check the task list and connection in AA#.",
            _ when action is "doctor" or "status"=>"Could not check MAA. Open AA# to review the connection.",
            _ when action=="desktop-status"=>"Open MAA with aa# and try again.",
            _ when Str(r,"state")=="waiting_for_user"=>"Open AA# to finish the current step.",
            _=>"Could not complete the request. Check AA# for details."
        };
        return action=="setup" && Str(r,"next_action")=="resume" ? message+" Then run aa# setup --resume." : message;
    }

    static string HumanStatus(Obj r)
    {
        var gui=r["gui"] as Obj ?? r;
        var job=r["workflow"] as Obj;
        bool offline=!Flag(r,"connected",true) || !Flag(gui,"connected",true) || !Flag(gui["mumu_capture"],"connected",true);
        var state=Str(job,"state",Str(r,"state"));
        var status=state switch {
            "failed"=>"Last run failed. Check MAA before restarting.",
            "needs_attention" or "waiting_for_user"=>"Action needed. Check the game screen and AA#.",
            "queued" or "preparing" or "scanning" or "switch" or "syncing" or "stopping" or "daily" or "remaining" or "task" or "running"=>StateName(state),
            _ when gui["idle"]!=null && !Flag(gui,"idle")=>"Running",
            "completed" or "stopped"=>"Idle. Last run: "+StateName(state).ToLowerInvariant()+".",
            _ when Flag(gui,"idle") || state=="idle"=>"Idle",
            _=>"Task status unknown"
        };
        if (Int(job,"total") is > 0 and var total && Int(job,"index") is > 0 and var index && index<=total)
            status+=$" ({(Str(job,"scope")=="profiles"?"profile":"account")} {index} of {total})";
        return offline ? "MAA is disconnected. Check the emulator in AA#."+ (status=="Idle"?"":"\n"+status)
            : "MAA connected. "+status;
    }

    static string HumanSchedule(Obj r)
    {
        if (r["next"] is not Obj next) return "No enabled MAA timers. Set one in MAA Settings.";
        var lines=new List<string> { $"Next MAA timer: {Str(next,"start_at").Replace('T',' ')} local time · {Str(next,"profile")}" };
        if (Flag(r,"wake_enabled"))
            lines.Add($"Wake: {Str(next,"wake_at").Replace('T',' ')} · Windows task {Str(r,"wake_registration").Replace('_',' ')}.");
        if (next["switch_at"]!=null) lines.Add($"Profile switch: {Str(next,"switch_at").Replace('T',' ')}.");
        foreach (var text in r["warnings"]!.AsArray().Select(w=>Str(w,"code") switch {
            "KEEP_MAA_OPEN"=>"Keep MAA running. Scheduled wake is off.",
            "FORCE_CAN_INTERRUPT"=>"Forced start may stop a running task.",
            "BUSY_MAY_SKIP"=>"MAA is busy. The timer may be skipped.",
            "DUPLICATE_TIME"=>$"Timers {Int(w,"other_slot")} and {Int(w,"slot")} share a start time. Only the first can run.",
            "PROFILE_TIME_COLLISION"=>$"Check timers {Int(w,"slot")} and {Int(w,"other_slot")}. A profile check overlaps a start time.",
            "PROFILE_MISSING"=>"A timer points to a missing profile.",
            "TEMPORARY_TIMER"=>"A temporary timer may be cleared on restart.",
            "RUN_ON_STARTUP"=>"Opening MAA directly can also start tasks.",
            "AUTO_LOAD_UNVERIFIED"=>"AA# auto-load has not been verified.",
            "SWITCH_MISSED_CHECK_PROFILE" or "SWITCH_MISSED_SKIP"=>"The profile switch time has passed. Check the active profile.",
            _=>""
        }).Where(line=>line.Length>0).Distinct()) lines.Add(text);
        return string.Join(Environment.NewLine,lines);
    }

    static string Human(string action,Obj r)
    {
        if (action=="plan" && r["review"] is Obj) return ReviewText(r,false);
        if (!Flag(r,"ok")) return HumanFailure(action,r);
        static string Instances(JsonNode? n) => n?["instances"] is Arr rows
            ? $"MuMu: {rows.Count} found, {rows.Count(x=>Str(x,"state")=="running")} running."
            : "No emulator information available.";
        return action switch {
            "open" or "doctor" or "status"=>HumanStatus(r),
            "schedule"=>HumanSchedule(r),
            "bootstrap" when Flag(r,"ready")=>"AA# is ready. MAA is connected and the Arknights home screen was verified.",
            "bootstrap" when Str(r,"state")=="installed"=>"AA# installed. Open the AA# tab in MAA to set up the game.",
            "bootstrap"=>"AA# is setting up MAA. Run aa# bootstrap --status to check progress.",
            "install" when Str(r,"state")=="updated"=>"AA# updated. Run aa# to open MAA.",
            "install" when Str(r,"state")=="current"=>"AA# is up to date.",
            "install"=>"AA# installed. Open it from the Start menu.",
            "desktop-status" when r["setup"] is Obj setup=>Human("setup",setup),
            "desktop-status"=>Flag(r,"authorized")?"MAA is hosting AA#. MCP control is on.":"MAA is hosting AA#. MCP control is off.",
            "inventory"=>$"AA# {BuildVersion.Split('+')[0]} | MAA: {StateName(Str(r["maa"],"state"))}\n"+Instances(r["emulators"]),
            "emulators"=>Instances(r),
            "connect"=>"Emulator connected. No tasks started.",
            "setup" or "verify" when Str(r,"state")=="preparing"=>"Setting up MAA. Run aa# desktop-status to check progress.",
            "setup" or "verify" when Str(r,"state")=="verified"=>"MAA connected. Arknights home screen verified.",
            "profiles"=>string.Join(Environment.NewLine,r["profiles"]!.AsArray().Select(p=>
                (Str(p,"name")==Str(r,"current")?"* ":"  ")+VisibleLabel(Str(p,"name"))+" · "+
                (Flag(p,"account_configured")?"login set":"check Wake up")+" · "+
                string.Join(" > ",ReviewValues(p!["tasks"]).Select(k=>ReviewLabel(k,false))))),
            "start"=>"Queued. Run aa# status to check progress.",
            "stop"=>Str(r,"state")=="idle"?"No tasks are running.":"Stop requested.",
            "screenshot"=>"Screenshot saved to "+Str(r,"screenshot"),
            "catalog"=>HumanHelp,
            "docs"=>$"Documentation matches: {(r["hits"] as Arr)?.Count ?? 0}.",
            "plan"=>"Preview only. "+TaskSummary(r)+PlanWarnings(r),
            "settings"=>TaskSummary(r["gui"] ?? r),
            "accounts"=>$"Accounts verified: {(r["accounts"] as Arr)?.Count ?? Int(r,"count")}.",
            "wait_event"=>$"Progress updates: {(r["events"] as Arr)?.Count ?? 0}.",
            "updates"=>UpdateSummary(r),
            "capture_test"=>$"Capture verified: {Int(r,"width")} x {Int(r,"height")}.",
            "self-update" when Str(r,"state")=="available"=>"An update is available.",
            "self-update" when Str(r,"state")=="current"=>"AA# is up to date.",
            _=>"Done."
        };
    }

    static string UpdateSummary(Obj result)
    {
        var updates=result["updates"];
        var live=result["resource_update"];
        string progress=Str(live,"state") switch
        {
            "disabled"=>"Automatic downloads are off in MAA settings.",
            "watching"=>"Automatic downloads are on.",
            "pending"=>"Waiting for MAA to be idle.",
            "updating"=>"Updating with MAA.",
            "loading"=>"Downloaded. Waiting for MAA to load the update.",
            "applied"=>"Updated and loaded.",
            "retry" when DateTimeOffset.TryParse(Str(live,"retry_at"),out var next)=>
                $"Update incomplete. Retrying at {next.ToLocalTime():HH:mm}.",
            "unverified"=>"Reload unconfirmed. Check MAA update settings.",
            _=>StateName(Str(updates,"resources","unknown"))
        };
        string version=DateTimeOffset.TryParse(Str(live,"version_utc"),out var stamp)
            ? $" ({stamp.ToLocalTime():yyyy-MM-dd HH:mm})" : "";
        string route=Str(live,"download_source") is "GitHub" or "MirrorChyan"
            ? $" via {Str(live,"download_source")}" : "";
        string program=Str(live,"program_notice")=="mirror_requires_cdk"
            ? "MirrorChyan needs a CDK for app updates. GitHub is also available in Update Settings."
            : StateName(Str(updates,"program","unknown"));
        return $"MAA: {program}\nGame resources{version}{route}: {progress}";
    }

    static string PlanWarnings(Obj plan)
    {
        if (plan["hazards"] is Arr {Count:>0})
            return "\nCheck MAA's scripts and completion actions before starting.";
        if (plan["missing_allow"] is not Arr {Count:>0} missing) return "";
        return "\nNeeds approval for "+string.Join(", ",missing.Select(x=>x?.ToString() switch {
            "stone"=>"Originite Prime", "medicine"=>"sanity potions", "free_gacha"=>"free pulls", _=>"resource use"
        }))+".";
    }

    static string TaskSummary(JsonNode g)
    {
        if (g["runs"] is Arr runs) return $"Profiles: {runs.Count}.";
        var rows=g["tasks"] as Arr ?? g["selected"] as Arr;
        if (rows==null) return "Check the task list in MAA.";
        string Name(string kind) => kind switch {
            "StartUp"=>"Wake up","Fight"=>"Combat","Mall"=>"Credit store","Infrast"=>"Base","Recruit"=>"Recruitment",
            "Award"=>"Rewards","Roguelike"=>"Integrated Strategies",_=>"Other" };
        var tasks=rows.Where(x=>x is not Obj || Flag(x,"enabled",true))
            .Select(x=>Name(x is Obj ? Str(x,"type") : x?.ToString() ?? "")).ToArray();
        return tasks.Length==0 ? "No tasks selected." : string.Join(" > ",tasks.Take(4))+(tasks.Length>4 ? $" and {tasks.Length-4} more." : "");
    }
}
