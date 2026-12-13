// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // The overview and topic pages share the same names and descriptions.
    static readonly (string Usage,string Summary)[] QuickCommands=[
        ("","Open MAA with AA#"),
        ("bootstrap","Finish installation and check the game screen"),
        ("setup","Set up MAA and the emulator"),
        ("setup --resume","Continue after a prompt"),
        ("verify","Check the game screen"),
        ("desktop-status","Check setup progress"),
        ("schedule","See MAA timers, wake times and conflicts"),
        ("schedule --recent","Review timer outcomes over the past 24 hours"),
        ("updates","Check MAA and game resource updates"),
        ("self-update --check-rollback","Check whether you can restore the previous AA# version"),
        ("plan","Review tasks, limits and approvals before starting"),
        ("plan --all","Preview the same tasks for every saved account"),
        ("plan --profiles","Review all MAA profiles or name them in order"),
        ("plan --remaining","Review unstarted profiles after an interruption"),
        ("plan --protect","Preview with inventory protection for this run"),
        ("profiles","List profiles and wake-up settings"),
        ("status","Check the connection and current progress"),
        ("status --brief","Show activity and confirmed counts"),
        ("status --today","See AA# completions for the local calendar day"),
        ("status --recent","See AA# and MAA timer completions over 24 hours"),
        ("status --game-day [client]","See completions since the last server reset"),
        ("examples","List reusable C# examples"),
        ("examples --export","Save a CC0 source ZIP"),
        ("examples --verify FILE.zip","Check a ZIP against this build without extracting it"),
        ("start","Run the current MAA task list"),
        ("stop","Stop the current queue"),
        ("stop --run ID","Cancel only the specified AA# run"),
        ("mcp --check","Check the local MCP connection to MAA"),
        ("mcp --config","Print the settings to import in your assistant"),
        ("call maa_status","Call one MCP tool and print JSON")
    ];

    static string CommandRows(string? topic=null,int column=25)
    {
        var rows=QuickCommands.Where(r=>topic==null || r.Usage==topic ||
            r.Usage.StartsWith(topic+" ",StringComparison.Ordinal));
        return string.Join("\n",rows.Select(r=>{
            string text="  aa# "+r.Usage;
            return (text.Length<=column-2 ? text.PadRight(column) : text+"\n"+new string(' ',column))+r.Summary;
        }));
    }

    static string HumanHelp=>"AA# for Arknights\n\n"+CommandRows()+
        "\n\nTry aa# help status or aa# help plan. Use --json for scripts.";

    static string? LocalTopic(string topic)=>topic switch
    {
        "mcp"=>McpHelp,
        "bootstrap"=>CommandRows(topic,31)+"\n"+
            "  aa# bootstrap --status       Check progress without starting setup\n"+
            "  aa# bootstrap --install-only Install AA# and open MAA\n"+
            "  aa# bootstrap --queue        Hand setup to AA# and return early\n"+
            "  aa# bootstrap --install-only --maa-zip <path>\n"+
            $"      Use the full local path to {MaaZipName(WindowsArch)}.",
        "call"=>CommandRows(topic)+"\n  aa# call maa_status '{\"view\":\"recent\"}'\n"+
            "Use - in place of JSON to read arguments from standard input.",
        "install"=>"  aa# install              Install for this user\n"+
            "  aa# install --terminal   Also add the command to the user PATH\n"+
            "  aa# install --upgrade    Upgrade an existing installation",
        "self-update"=>"  aa# self-update                    Check for an AA# update\n"+
            "  aa# self-update --check-rollback   Check the previous version without making changes\n"+
            "  aa# self-update --rollback         Restore the previous AA# version and keep MAA",
        "uninstall"=>"  aa# uninstall    Open the uninstaller for this user",
        "open" or "desktop"=>"  aa# open    Open MAA with AA# and skip automatic tasks on this launch",
        "version"=>"  aa# --version    Show the version of this executable",
        _=>null
    };

    // Convenience forms only apply to previews. Never infer an execution
    // request, a login list, or consent from a human-readable command.
    static Obj ReadPlanOptions(string[] args)
    {
        if (args is ["--remaining"]) return new Obj { ["remaining_from"]="latest" };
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
        Console.WriteLine(machine ? Json(result) : Human(action,result)+GuideHint(result));
        return Flag(result,"ok") ? 0 : 1;
    }

    static string GuideHint(Obj result)
    {
        if (result["guide_health"] is not Obj guides) return "";
        return Str(guides,"state") switch
        {
            "review"=>$"\nAssistant guides · {Int(guides,"outdated")} outdated, {Int(guides,"preserved")} unverified, {Int(guides,"missing")} missing. Check your assistant's SKILL.md.",
            "unverified"=>"\nCould not check the installed assistant guides.",
            _=>""
        };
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
            "NO_PREVIOUS_VERSION"=>"No previous AA# version is saved on this PC.",
            "NOT_INSTALLED"=>"Install AA# before checking or changing versions.",
            "INVALID_CANDIDATE" when action=="self-update"=>"AA# could not verify the saved version. Your current version is unchanged.",
            "ROLLBACK_MAA_VERSION"=>"The saved AA# version hasn't been verified with this MAA version. Keep your current setup.",
            "ROLLBACK_COMPONENT_UNAVAILABLE"=>"The saved AA# version is missing its original MAA component. Your current setup is unchanged.",
            "ROLLBACK_UPDATE_UNVERIFIED"=>"Check the pending package in MAA Update Settings before restoring the previous AA# version.",
            "ROLLBACK_PENDING_UPDATE"=>$"MAA {Str(r,"pending_maa_version")} is queued for the next launch. Keep your current AA# version.",
            "DESKTOP_RUNNING"=>"Close AA# and its MAA window before updating.",
            "MAA_DESTINATION_OCCUPIED"=>"AA# could not verify the MAA installation folder. Your files were kept. Check the folder before retrying.",
            "MAA_DOWNLOAD_FAILED" or "MAA_DOWNLOAD_TIMEOUT"=>"Could not download MAA. Check your connection and try again.",
            "INSUFFICIENT_SPACE"=>"Free up disk space and run setup again.",
            "MUMU_SETUP_REQUIRED"=>"Finish the MuMu installer, then run setup again.",
            "MUMU_DOWNLOAD_FAILED" or "MUMU_SIGNATURE_INVALID"=>"Could not verify the MuMu installer. Check the official download.",
            "MUMU_PLATFORM_UNVERIFIED"=>"Install a compatible emulator for this Windows device first.",
            "GAME_DOWNLOAD_FAILED"=>"Could not download Arknights. Check the official download and retry.",
            "MAA_GUIDE_UNVERIFIED"=>"Check the AA# tab and the Arknights home screen.",
            "SETUP_INTERRUPTED"=>"Run the installation command again to continue.",
            "MAA_INSTALL_BUSY"=>"AA# is already setting up MAA. Wait for setup to finish.",
            "MAA_INVALID_PACKAGE"=>$"The MAA package could not be verified. Use the full official {MaaZipName(WindowsArch)}.",
            "RESOURCE_APPROVAL"=>"Check resource use in aa# plan. Nothing started.",
            "REMAINING_STALE" or "REMAINING_CHANGED"=>"The previous run or profile settings changed. Review aa# status and make a new plan.",
            "REMAINING_UNAVAILABLE"=>"No confirmed break between profiles. Check aa# status before restarting.",
            "REMAINING_ARGUMENTS"=>"Check the exact remaining profiles and options with aa# plan --remaining.",
            "DEPOT_UNVERIFIED" or "NO_PROTECTED_TASKS"=>ReviewIssue(code,false)+".",
            "BUSY"=>"A task is in progress. Run aa# status to check it.",
            "MCP_DISABLED"=>"Enable local MCP control in AA#.",
            "GAME_CLOCK_REQUIRED"=>"Choose a reference clock. For example, run aa# status --game-day Official.\n"+
                "Available clients: "+string.Join(", ",GameClock.Clients)+".",
            "STATUS_USAGE"=>"Choose one status view. Only --game-day takes a client. Run aa# help status.",
            "DESKTOP_REQUIRED"=>"Open AA# from the Start menu.",
            "PLAN_REQUIRED" or "PLAN_ARGUMENTS"=>"Preview the task with maa_plan and use its start_request.",
            "PLAN_CHANGED" when Str(r,"reason")=="game_day_changed"=>"A selected profile changed game days. Check the new receipts with aa# plan --profiles before starting.",
            "PLAN_CHANGED" when Str(r,"reason")=="pending_update_changed"=>
                "The pending MAA update changed. Check the plan again before switching profiles.",
            "PLAN_CHANGED"=>"The tasks, account settings or device changed. Review them again before starting.",
            "PLAN_SUBMITTED"=>"This plan was already submitted. Run aa# status to check the original task.",
            "PLAN_EXPIRED"=>"This preview expired. Check aa# status before requesting a new one.",
            "WORKFLOW_CHANGED"=>"That run ended or changed. Other tasks were left alone. Run aa# status.",
            "RECEIPT_UNKNOWN" when action is "bootstrap" or "desktop-status" or "setup"=>
                "Setup may still be running. Check aa# desktop-status. Do not submit it again.",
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
            "BRIDGE_UPDATE_REQUIRED"=>"Exit MAA when idle, then reopen it with aa#.",
            "BRIDGE_INCOMPLETE" when Str(r,"next_action")=="check_status"=>"Wait for the AA# tab to load, then check aa# desktop-status.",
            "VERIFICATION_INCOMPLETE"=>"Check the AA# tab and the game home screen, then run aa# verify.",
            "MAA_AGREEMENT_DECLINED"=>"Setup stopped. Review the MAA agreement in the app to continue.",
            "VERSION_CONFLICT" when action=="install"=>Str(r,"version_relation") switch {
                "same"=>"Same AA# version, different files. Your installation was kept. Open AA# from the Start menu.",
                "older"=>"A newer AA# is already installed. Open AA# from the Start menu.",
                "newer"=>"To update, wait for tasks to finish, exit MAA and run this installer with install --upgrade.",
                _=>"Could not compare AA# versions. Check the installed version and the installer source. Nothing changed."
            },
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

    static string HumanBrief(Obj result)
    {
        string activity=!Flag(result,"live") ? "Live status unavailable. Showing saved AA# records." :
            Str(result["activity"],"state") switch {
                "idle"=>"No active AA# run.",
                "maa_busy"=>"MAA is busy. No active AA# run.",
                "running"=>"AA# is running.",
                "stopping"=>"Stop requested. Waiting for confirmation.",
                "workflow"=>"AA# is between steps.",
                _=>"Current task unconfirmed. Check MAA before retrying."
            };
        if (result["workflow"]?["progress"] is not Obj progress)
            return Flag(result,"live") ? activity : "Live status unavailable. No saved AA# progress.";
        if (progress["items"] is not Arr items) return activity+"\n"+ProgressText(progress,false);
        if (progress["handoff"] is Obj handoff)
            activity=(Flag(result,"live")?"":"Live status unavailable. Saved request · ")+HandoffText(handoff,false);
        string when=MomentText(progress["timeline"],"updated",false);
        int total=Int(progress,"total"),check=items.Count(i=>Str(i,"state")=="check");
        string units=Str(progress,"scope")=="profiles" ? (total==1?"profile":"profiles") : (total==1?"account":"accounts");
        string state=Str(result["workflow"],"state");
        string detail=!CheckStartingProfile(progress) && state is ("failed" or "stopped" or "needs_attention")
            ? StateName(state)+" · " : "";
        detail+=$"{Int(progress,"confirmed")} of {total} {units} confirmed";
        if (check>0) detail+=$" · {check} to check";
        if (Int(progress,"not_started")>0) detail+=$" · {Int(progress,"not_started")} not started";
        detail+=" · "+(when==""?"Update time unavailable":when);
        if (progress["rotation"] is Obj rotation)
            detail=RotationText(rotation,false)+"\nThis run · "+detail;
        if (progress["profile_return"] is Obj)
            detail+="\n"+ProfileReturnText(CheckStartingProfile(progress),false);
        if (items.FirstOrDefault(row=>Str(row,"state")=="check") is Obj item && item["review_step"] is Obj step)
        {
            string label=Str(progress,"scope") switch {
                "profiles" when Int(item,"rotation_index")>0=>$"Profile {Int(item,"rotation_index")} (this run {Int(item,"index")}) · ",
                "profiles"=>$"Profile {Int(item,"index")} · ", "all"=>$"Account {Int(item,"index")} · ", _=>""
            };
            detail+="\n"+label+StepReviewText(step,false);
        }
        if (Flag(progress,"can_preview_remaining")) detail+="\nPreview the remaining profiles with aa# plan --remaining.";
        return activity+"\n"+detail;
    }

    static string HumanStatus(Obj r)
    {
        var gui=r["gui"] as Obj ?? r;
        var job=r["workflow"] as Obj;
        if (job?["progress"] is Obj switching && switching["handoff"] is Obj)
            return ProgressText(switching,false);
        switch (Str(r["activity"],"state"))
        {
            case "maa_busy": return "MAA is busy. AA# has no active run.";
            case "stopping": return "Stop requested. Waiting for AA# to confirm.";
            case "unverified": return "An AA# run is active. Its current MAA task is unconfirmed. Check MAA before retrying.";
        }
        if (job?["progress"] is Obj finished && CheckStartingProfile(finished)) return ProgressText(finished,false);
        bool offline=!Flag(r,"connected",true) || !Flag(gui,"connected",true) || !Flag(gui["mumu_capture"],"connected",true);
        var state=Str(job,"state",Str(r,"state"));
        var status=state switch {
            "failed"=>"Last run failed. Check MAA before restarting.",
            "needs_attention" or "waiting_for_user"=>"Action needed. Check the game screen and AA#.",
            "queued" or "preparing" or "scanning" or "switch" or "syncing" or "stopping" or "daily" or "remaining" or "task" or "running"=>StateName(state),
            _ when gui["idle"]!=null && !Flag(gui,"idle")=>"Running",
            "completed" when UnconfirmedRun(job?["progress"] as Obj)=>"Last run needs review.",
            "completed" or "stopped"=>"Idle. Last run: "+StateName(state).ToLowerInvariant()+".",
            _ when Flag(gui,"idle") || state=="idle"=>"Idle",
            _=>"Task status unknown"
        };
        if (Int(job,"total") is > 0 and var total && Int(job,"index") is > 0 and var index && index<=total &&
            ActiveStates.Contains(state))
            status+=$" ({(job?["progress"]?["rotation"]!=null?"this run · ":"")}{(Str(job,"scope")=="profiles"?"profile":"account")} {index} of {total})";
        string progress=ProgressText(job?["progress"] as Obj,false);
        if (progress!="") status+="\n"+progress;
        return offline ? "MAA is disconnected. Check the emulator in AA#."+ (status=="Idle"?"":"\n"+status)
            : "MAA connected. "+status;
    }

    static string HumanSchedule(Obj plan) => ScheduleText(plan,false);

    static string GuideSummary(Obj result)
    {
        if (result["skills"] is not Obj skills) return "";
        var lines=new List<string>();
        foreach (var (key,description) in new[]{ ("updated","updated"), ("restored","restored"),
            ("preserved","left untouched for review"), ("missing","missing and left uninstalled") })
        {
            int count=Int(skills,key);
            if (count>0) lines.Add($"{count} assistant {(count==1?"guide":"guides")} {description}.");
        }
        return lines.Count==0 ? "" : "\n"+string.Join(" ",lines);
    }

    static string Human(string action,Obj r)
    {
        if (action=="examples") return Str(r,"message","Could not load examples. Check your AA# installation.");
        if (action=="mcp-check") return Str(r,"message","Could not check the local MCP connection.");
        if (action is "desktop-status" or "bootstrap")
        {
            var receipt=action=="bootstrap" ? r : r["readiness"] as Obj;
            if (receipt?["transfer"] is Obj data &&
                Enum.TryParse<MaaStep>(Str(data,"phase"),true,out var step) && Enum.IsDefined(step) &&
                data["bytes"] is JsonValue b && b.TryGetValue<long>(out long bytes) &&
                data["total_bytes"] is JsonValue t && t.TryGetValue<long>(out long total) &&
                data["reused_bytes"] is JsonValue u && u.TryGetValue<long>(out long reused) &&
                total is >0 and <=long.MaxValue/100 && bytes>=0 && bytes<=total && reused>=0 && reused<=bytes)
            {
                var item=new MaaProgress(step,bytes,total,reused,false);
                int done=Int(data,"files_done",-1), count=Int(data,"total_files");
                if (step is MaaStep.Extracting or MaaStep.Installing && count>0 && done>=0 && done<=count)
                    item=item with {Files=done,FileCount=count};
                string next=step==MaaStep.Saved
                    ? (Str(receipt,"code") is "MAA_DOWNLOAD_FAILED" or "MAA_DOWNLOAD_TIMEOUT"
                        ? "Check your connection and open AA# to continue." : "Open AA# to continue setup.")
                    : "Setup is running. Check aa# desktop-status later.";
                return item.Summary(false)+Environment.NewLine+next;
            }
        }
        if (action=="desktop-status" && r["readiness"] is Obj check)
        {
            if (Flag(check,"ready")) return "MAA is open. The last check confirmed the Arknights home screen.";
            if (Str(check,"state")=="preparing") return "Setup in progress. Check aa# desktop-status later.";
            if (Str(check,"code")=="INSTALLED") return "AA# is open in MAA. Run aa# setup to check the game.";
            return HumanFailure(action,check);
        }
        if (action=="plan" && r["review"] is Obj) return ReviewText(r,false);
        if (action=="status" && Str(r,"view")=="brief") return HumanBrief(r);
        if (action=="status" && Str(r,"view") is "today" or "recent" or "game_day") return ReceiptText(r,false);
        if (action=="status" && !Flag(r,"ok") && r["workflow"]?["progress"] is Obj progress)
            return (progress["handoff"] is Obj ? "Live status unavailable. Showing saved AA# records." :
                HumanFailure(action,r))+"\n"+ProgressText(progress,false);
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
            "install" when Str(r,"state")=="updated"=>"AA# updated. Run aa# to open MAA."+GuideSummary(r),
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
            "self-update" when Str(r,"state")=="rollback_available"=>
                $"You can restore AA# {Str(r,"candidate_version","(previous version)")}. No changes made.\n"+
                (r["pending_maa_version"]!=null ? $"MAA {Str(r,"pending_maa_version")} is queued for the next launch.\n" : "")+
                "To restore it, run aa# self-update --rollback.",
            "self-update" when Str(r,"state")=="available"=>"An update is available.",
            "self-update" when Str(r,"state")=="current"=>"AA# is up to date.",
            "self-update" when Str(r,"state")=="rolled_back"=>"Previous version restored."+GuideSummary(r),
            "self-update" when Str(r,"state")=="updated"=>"AA# updated. Reopen it and check your assistant guides.",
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
            "checking"=>"Checking game resources after the MAA update.",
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
        var update=result["program_update"] as Obj;
        string notice=ProgramNotice(update,false);
        string app;
        if (notice!="") app=notice;
        else if (update==null) app=$"MAA: {program}";
        else if (Str(update,"source")=="saved")
            app=$"MAA {Str(update,"installed_version")} is installed. No saved update is queued.";
        else app=program=="Unknown" ? $"MAA {Str(update,"running_version")} is running." :
            $"MAA {Str(update,"running_version")} · {program}";
        if (notice!="" && Str(live,"program_notice")=="mirror_requires_cdk") app+="\n"+program;
        return $"{app}\nGame resources{version}{route}: {progress}";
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
