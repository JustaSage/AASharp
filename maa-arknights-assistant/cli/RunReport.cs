// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // Freeze the number of operations before the first profile switch. The
    // current checkboxes are not evidence of what a previous host actually ran.
    static Arr ProfilePhases(Obj plan) => new(plan["runs"]!.AsArray().Select(row =>
        (JsonNode?)JsonValue.Create(row!["tasks"]!.AsArray().Count > 1)).ToArray());

    static bool RunId(string value) => Regex.IsMatch(value,@"\A[0-9a-f]{32}\z");

    static RunProgress.Report? ReadProgress(Obj job)
    {
        try
        {
            string scope=Str(job,"scope"), state=Str(job,"state");
            bool active=ActiveStates.Contains(state);
            if (!RunId(Str(job,"id")) || Int(job,"worker_protocol")!=1 ||
                !active && state is not ("failed" or "stopped" or "needs_attention" or "completed") ||
                job["request"] is not Obj request || Str(request,"scope","current")!=scope ||
                job["completed"] is not Arr completed || job["receipts"] is not (null or Arr)) return null;
            bool pending=job["submission_pending"]?.GetValue<bool>() ?? false;
            string last=job["receipt"]?.GetValue<string>() ?? "";
            if (last!="" && (!RunId(last) || job["submission_pending"]==null)) return null;
            int current=job["index"]?.GetValue<int>() ?? 0;
            int total=job["total"]?.GetValue<int>() ?? 0;
            var done=completed.Select(value=>value!.GetValue<int>()).ToArray();
            var entries=job["receipts"] as Arr ?? new Arr();
            var phases=new List<string[]>();
            switch (scope)
            {
                case "profiles":
                    if (request["profiles"] is not Arr { Count: > 0 } names ||
                        job["profile_phases"] is not Arr steps || steps.Count!=names.Count ||
                        total!=names.Count || names.Any(n=>string.IsNullOrWhiteSpace(n?.GetValue<string>())) ||
                        names.Select(n=>n!.GetValue<string>()).Distinct().Count()!=total) return null;
                    foreach (var step in steps) phases.Add(step!.GetValue<bool>() ? ["switch","remaining"] : ["switch"]);
                    break;
                case "all":
                    // Before the roster scan there is no trustworthy number of items.
                    if (total is < 1 or > 100) return null;
                    for (int i=0;i<total;i++) phases.Add(["switch", Str(request,"task")==""?"remaining":"task"]);
                    break;
                case "current":
                    if (job.ContainsKey("index") || job.ContainsKey("total")) return null;
                    current=1;
                    phases.Add([Str(request,"task")==""?"daily":"task"]);
                    break;
                default: return null;
            }
            var receipts=new List<RunProgress.Receipt>();
            foreach (var node in entries)
            {
                if (node is not Obj row || !RunId(Str(row,"id"))) return null;
                string op=Str(row,"mode");
                if (op=="task" && Str(row,"task")!=Str(request,"task")) return null;
                receipts.Add(new(scope=="current" && !row.ContainsKey("index") ? 1 : Int(row,"index"),
                    op, Str(row,"id"), op!="switch" || Str(row,"account_verification") is "current_ocr" or "selected_row"));
            }
            if (job["failed_receipt"]!=null && (last=="" || last!=Str(job,"failed_receipt") ||
                receipts.Any(r=>r.Id==last))) return null;
            return RunProgress.Assess(phases,done,receipts,current,last,pending,active,state=="completed");
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or NullReferenceException or OverflowException)
        {
            return null;
        }
    }

    // Only for a complete item whose operation order, account proof and receipt
    // IDs have already been checked by ReadProgress. Never infer amounts or drops.
    static Arr? CompletedTasks(Obj job,int index)
    {
        if (job["receipts"] is not Arr receipts) return null;
        var names=new List<string>();
        foreach (var receipt in receipts)
        {
            if (Int(receipt,"index",1)!=index) continue;
            string mode=Str(receipt,"mode");
            if (receipt?["evidence"] is not Arr {Count: >0 and <=64} evidence) return null;
            var submitted=receipt["submitted_tasks"] as Arr;
            if (mode is "switch" or "task" ? evidence.Count!=1 : submitted?.Count!=evidence.Count) return null;
            for (int i=0;i<evidence.Count;i++)
            {
                string kind=mode switch {
                    "switch"=>"StartUp", "task"=>Str(receipt,"task"),
                    _=>submitted![i] is JsonValue task && task.TryGetValue<string>(out var text) ? text : ""
                };
                if ((!Tasks.Contains(kind) && kind is not ("DepotMaintain" or "OperProgress" or "SwitchTheme" or "UserDataUpdate")) ||
                    (mode=="remaining" && (kind=="StartUp" || Str(job,"scope")=="all" && !DailyTask(kind))) ||
                    evidence[i] is not JsonValue result || !result.TryGetValue<string>(out var value) ||
                    value!=kind+":Completed") return null;
                if (!names.Contains(kind)) names.Add(kind);
            }
        }
        return names.Count==0 ? null : JsonSerializer.SerializeToNode(names)!.AsArray();
    }

    const string LocalInstant="yyyy-MM-dd'T'HH:mm:ss.fffzzz";

    static void SetMoment(Obj record,string key,RunTimeline.Moment time)
    {
        record[key+"_at"]=time.Local.ToString(LocalInstant,CultureInfo.InvariantCulture);
        record[key+"_day_offset"]=time.DayOffset;
    }

    static string MomentText(JsonNode? record,string key,bool zh,bool showOffset=false,bool seconds=false)
    {
        if (!DateTimeOffset.TryParseExact(Str(record,key+"_at"),LocalInstant,CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var local)) return "";
        string day=Int(record,key+"_day_offset",int.MinValue) switch {
            0=>zh?"今天":"Today", -1=>zh?"昨天":"Yesterday",
            _=>local.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)
        };
        string format=seconds?"HH:mm:ss":"HH:mm";
        if (showOffset || TimeZoneInfo.Local.IsAmbiguousTime(local)) format+=" zzz";
        return day+" "+local.ToString(format,CultureInfo.InvariantCulture);
    }

    static RunTimeline.Window? WorkflowTimes(Obj job,DateTimeOffset now,Dictionary<int,int>? last)
    {
        static DateTimeOffset ReadTime(Obj row,string name)
        {
            double seconds=Num(row,name);
            if (!(seconds>0)) throw new FormatException();
            return DateTimeOffset.FromUnixTimeMilliseconds(checked((long)Math.Round(seconds*1000)));
        }
        try
        {
            var created=ReadTime(job,"created");
            DateTimeOffset? updated=job.ContainsKey("updated") ? ReadTime(job,"updated") : null;
            var times=new List<DateTimeOffset?>();
            if (last!=null && job["receipts"] is Arr receipts)
                foreach (var row in receipts.OfType<Obj>())
                {
                    last[Int(row,"index",1)]=times.Count;
                    times.Add(row.ContainsKey("confirmed_time") ? ReadTime(row,"confirmed_time") : null);
                }
            return RunTimeline.Project(created,updated,times,now,TimeZoneInfo.Local);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or OverflowException)
        { return null; } // Never change queue verification or authorization because of timestamps.
    }

    static Obj WorkflowTimeline(Obj job,Arr? items)
    {
        var clock=new Obj { ["source"]="aa_workflow", ["state"]="inconsistent" };
        if (!job.ContainsKey("created")) { clock["state"]="missing"; return clock; }
        var last=new Dictionary<int,int>();
        var range=WorkflowTimes(job,DateTimeOffset.UtcNow,items==null ? null : last);
        if (range==null) return clock;
        SetMoment(clock,"submitted",range.First);
        if (range.Last is {} end)
        {
            SetMoment(clock,"updated",end);
            clock["spans_dates"]=range.SpansDates;
            clock["offset_changed"]=range.OffsetChanged;
        }
        clock["state"]="recorded";
        if (items!=null)
            foreach (var item in items.OfType<Obj>())
                if (Str(item,"state")=="completed" && last.TryGetValue(Int(item,"index"),out int receipt) &&
                    range.Checkpoints[receipt] is {} confirmed) SetMoment(item,"confirmed",confirmed);
        return clock;
    }

    static Obj? DescribeProgress(Obj job,Func<IEnumerable<string>>? lookup=null,bool includeEarlier=true)
    {
        var scope=Str(job,"scope");
        if (scope is not ("current" or "all" or "profiles")) return null;
        if (ReadProgress(job) is not {} report)
            return new Obj { ["state"]=scope=="all" && job["total"]==null ? "roster_unknown" : "unverified",
                ["timeline"]=WorkflowTimeline(job,null), ["can_preview_remaining"]=false, ["next_action"]="check_run" };
        bool continuation=scope=="profiles" && report.AtBoundary;
        var items=new Arr();
        for (int i=1;i<=report.Total;i++)
        {
            string state=report.State(i) switch {
                RunProgress.ItemState.Completed=>"completed", RunProgress.ItemState.InProgress=>"active",
                RunProgress.ItemState.Check=>"check", _=>"not_started" };
            var item=new Obj { ["index"]=i, ["state"]=state };
            if (scope=="profiles") item["profile"]=job["request"]!["profiles"]![i-1]!.DeepClone();
            if (state=="check" && report.ReviewStep is {} step)
            {
                bool rotation=scope is "profiles" or "all";
                var detail=new Obj {
                    ["operation"]=step.Operation ?? "finalize",
                    ["state"]=step.Reason switch {
                        RunProgress.Gap.SubmissionUnknown=>"submission_unknown",
                        RunProgress.Gap.ResultUnknown=>"result_unknown",
                        RunProgress.Gap.BetweenOperations=>"between_operations",
                        _=>"not_finalized"
                    },
                    ["next_action"]=rotation && step.Confirmed==0 ? "check_account" : "check_queue"
                };
                if (rotation) detail["switch_confirmed"]=step.Confirmed>0;
                item["review_step"]=detail;
            }
            if (state=="completed" && CompletedTasks(job,i) is Arr tasks) item["completed_tasks"]=tasks;
            items.Add(item);
        }
        string next=report.Running ? "wait" : report.Check!=0 ? "check_run" :
            continuation ? "preview_remaining" : Str(job,"state")=="completed" ? "done" : "check_run";
        var result=new Obj { ["state"]=report.Running ? "running" : report.Check!=0 ? "needs_review" :
                report.Total==report.Completed ? "queues_completed" : "interrupted",
            ["scope"]=scope, ["total"]=report.Total, ["confirmed"]=report.Completed, ["timeline"]=WorkflowTimeline(job,items),
            ["not_started"]=report.Total-report.FirstUnstarted+1, ["items"]=items,
            ["next_action"]=next, ["can_preview_remaining"]=continuation };
        if (scope=="profiles" && job.ContainsKey("continued_from"))
            result["rotation"]=RotationProgress(job,report,items,lookup,includeEarlier);
        if (SavedHandoff(job,report,items,DateTimeOffset.UtcNow) is {} handoff)
        {
            result["handoff"]=handoff;
            result["next_action"]=Str(handoff,"next_action");
        }
        if (ProfileReturn(job,report) is {} restored)
        {
            result["profile_return"]=new Obj { ["state"]=restored,["source"]="aa_workflow" };
            if (restored=="unconfirmed") result["next_action"]="check_run";
        }
        return result;
    }

    static bool StopRequested(Obj job) => Str(job,"state")=="stopping" ||
        (ActiveStates.Contains(Str(job,"state")) && RunId(Str(job,"id")) && File.Exists(StopPath(job)));

    static bool UnconfirmedRun(Obj? progress) => Str(progress,"state") is "unverified" or "roster_unknown";

    static Obj ActivityReport(Obj job,Obj? gui)
    {
        string id=Str(job,"id");
        bool active=ActiveStates.Contains(Str(job,"state"));
        bool? idle=gui?["idle"] is JsonValue flag && flag.TryGetValue<bool>(out bool value) ? value : null;
        string? live=gui!=null && gui["run"] is Obj run && Str(run,"state")=="running" &&
            !Flag(job,"submission_pending") && JsonNode.DeepEquals(Identity(gui),job["target"]) ? Str(run,"id") : null;
        var observation=RunProgress.Observe(idle,active,StopRequested(job),Str(job,"receipt"),live);
        var (state,next)=observation switch {
            RunProgress.Activity.Idle=>("idle","none"),
            RunProgress.Activity.Busy=>("maa_busy","check_maa"),
            RunProgress.Activity.Running=>("running","wait"),
            RunProgress.Activity.Stopping=>("stopping","wait"),
            RunProgress.Activity.BetweenSteps=>("workflow","wait"),
            RunProgress.Activity.Unavailable=>("unavailable","check_status"),
            _=>("unverified","check_run")
        };
        if (job["progress"] is Obj current && current["handoff"] is Obj handoff)
        {
            // A busy GUI is not proof of a successful handoff. Keep live
            // observation and the saved request distinct.
            bool restarting=Flag(gui,"profile_restart_pending") && Int(gui,"pid")>0 &&
                Int(gui,"pid")==Int(job,"worker_pid") && Str(gui?["run"],"state")!="running" &&
                Str(handoff,"state")=="waiting";
            if (idle==false && state!="stopping" && restarting) state="workflow";
            else if (idle==false && state!="stopping")
            {
                handoff["state"]="unverified";
                handoff["next_action"]="check_run";
            }
            current["next_action"]=next=Str(handoff,"next_action","check_run");
        }
        var report=new Obj { ["state"]=state, ["workflow_active"]=active, ["next_action"]=next };
        if (active && RunId(id))
        {
            report["workflow_id"]=id;
            if (state!="stopping") report["stop_request"]=StopRequest(id);
        }
        // Prior receipts do not describe a busy GUI or prove a workflow
        // can be resumed on a disconnected host.
        if (idle!=true && job["progress"] is Obj progress && Flag(progress,"can_preview_remaining"))
        {
            progress["can_preview_remaining"]=false;
            progress["next_action"]=next;
        }
        return report;
    }

    // Use the same progress and live-run checks as status. Nothing from the
    // raw workflow or host snapshot is copied wholesale into the short view.
    static Obj BriefStatus()
    {
        Obj? gui;
        try { gui=Connected(activityOnly:true); }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or IOException)
        { gui=null; }
        var job=PublicWorkflow(includeEarlier:false);
        var activity=ActivityReport(job,gui);
        var brief=new Obj { ["state"]=Str(job,"state","idle") };
        if (RunId(Str(job,"id"))) brief["id"]=Str(job,"id");
        if (Str(job,"scope") is "current" or "all" or "profiles") brief["scope"]=Str(job,"scope");
        if (job["progress"] is Obj progress) brief["progress"]=progress.DeepClone();
        var result=new Obj { ["ok"]=gui!=null,["view"]="brief",["live"]=gui!=null,
            ["activity"]=activity,["workflow"]=brief };
        if (gui==null)
        {
            result["code"]="LIVE_STATUS_UNVERIFIED";
            result["message"]="无法核对实时状态，仅显示保存的 AA# 记录。"+
                (brief["progress"]?["handoff"] is Obj info ? HandoffText(info,true) : "");
            result["next_action"]=Str(activity,"next_action","check_status");
        }
        return result;
    }

    static Obj PublicWorkflow(Obj? gui=null,bool includeEarlier=true)
    {
        var job=Current();
        job.Remove("progress");
        if (DescribeProgress(job,gui==null ? null : ()=>LiveReceiptNames(Int(gui,"pid")),includeEarlier) is Obj progress)
            job["progress"]=progress;
        job.Remove("prior_receipts");
        job.Remove("rotation_trace");
        if (job["receipts"] is Arr receipts)
            foreach (var receipt in receipts.OfType<Obj>())
            {
                receipt.Remove("submitted_tasks");
                receipt.Remove("confirmed_time");
            }
        // Only the in-process worker may use the saved request and handoff data.
        foreach (var key in new[]{"profile_pins","profile_phases","profile_host","queue_pin","roster_pin","plan_submission",
            "hosted_handoff","hosted_origin","next_profile","request"})
            job.Remove(key);
        return job;
    }

    static string StepReviewText(Obj step,bool zh)
    {
        string state=Str(step,"state");
        if (Str(step,"operation")=="switch")
        {
            string status=state=="submission_unknown"
                ? (zh?"切号请求是否送达未知。":"Switch submission unconfirmed.")
                : (zh?"切号结果未核实。":"Account switch unverified.");
            return status+(zh?"请先核对游戏当前账号，未见后续任务提交记录。":
                " Check the account in the game. No follow-up submission recorded.");
        }
        string prefix=Flag(step,"switch_confirmed") ? zh?"切号已核实。":"Account switch confirmed. " : "";
        return prefix+(state switch {
            "between_operations"=>zh?"未见后续任务提交记录，请核对 MAA 日志。":
                "No follow-up submission recorded. Check the MAA log.",
            "submission_unknown"=>zh?"无法确认任务是否送达，请在 MAA 核对，勿重复提交。":
                "Submission unconfirmed. Check MAA before sending anything again.",
            "not_finalized"=>zh?"已收到各步骤回执，整项结果未登记。请核对 MAA 日志。":
                "Step receipts recorded. Check the final result in MAA.",
            _=>zh?"任务结果未核实，请检查 MAA 日志和实际消耗。":
                "Outcome unverified. Check the MAA log and actual costs."
        });
    }

    static string RotationLabel(JsonNode? item,bool zh)
    {
        int index=Int(item,"rotation_index");
        string name=VisibleLabel(Str(item,"profile"));
        if (index<1) return name;
        return name!="" ? $"{index}. {name}" : zh?$"第 {index} 份配置":$"Profile {index}";
    }

    static string ProgressText(Obj? progress,bool zh)
    {
        if (progress==null) return "";
        var clock=progress["timeline"];
        bool offsets=Flag(clock,"offset_changed");
        var lines=new List<string>();
        var handoff=progress["handoff"] as Obj;
        if (handoff!=null) lines.Add(HandoffText(handoff,zh));
        if (progress["profile_return"] is Obj) lines.Add(ProfileReturnText(CheckStartingProfile(progress),zh));
        var rotation=progress["rotation"] as Obj;
        if (rotation!=null) lines.Add(RotationText(rotation,zh));
        bool combat=false;
        void PrintItem(JsonNode? item,bool single,bool earlier)
        {
            string name=RotationLabel(item,zh);
            if (name=="" && Str(progress,"scope")=="all")
                name=zh?$"第 {Int(item,"index")} 个账号":$"Account {Int(item,"index")}";
            if (name=="" && !single) name=(zh?"第 ":"Queue ")+Int(item,"index")+(zh?" 份":"");
            string detail=earlier ? (zh?"接续前已完成":"completed earlier") : Str(item,"state") switch {
                "completed"=>zh?"已完成":"completed",
                "active" when handoff!=null=>Str(handoff,"state")=="waiting" ? (zh?"等待切换配置":"waiting for profile") :
                    (zh?"切换结果待核对":"profile change unconfirmed"),
                "active"=>zh?"处理中":"in progress",
                "check"=>zh?"结果待核对，请勿重跑":"check result before retrying", _=>zh?"尚未开始":"not started" };
            if (item?["completed_tasks"] is Arr tasks)
            {
                var kinds=ReviewValues(tasks).ToArray();
                combat|=kinds.Contains("Fight") || kinds.Contains("DepotMaintain");
                var labels=string.Join(zh?"、":", ",kinds.Select(kind=>ReviewLabel(kind,zh)));
                detail=single && name=="" ? labels : detail+" · "+labels;
            }
            if (MomentText(item,"confirmed",zh,offsets) is { Length:>0 } at)
                detail+=zh?$" · {at} 确认":$" · Confirmed {at}";
            lines.Add(name==""?detail:name+" · "+detail);
            if (item?["review_step"] is Obj step) lines.Add("   "+StepReviewText(step,zh));
        }
        const int limit=12;
        int shown=0;
        if (rotation?["earlier"] is Arr previous && progress["items"] is Arr current)
        {
            // Keep room for the current run, including any item requiring attention.
            shown=Math.Min(previous.Count,Math.Max(limit/2,limit-current.Count));
            foreach (var item in previous.Take(shown)) PrintItem(item,false,true);
            int more=previous.Count-shown;
            if (more>0) lines.Add(zh?$"接续前另有 {more} 份已完成":$"{more} more completed earlier");
        }
        if (Str(clock,"state")=="recorded")
        {
            string from=MomentText(clock,"submitted",zh,offsets),to=MomentText(clock,"updated",zh,offsets);
            string when=zh?$"AA# · {from} 提交":$"AA# · Submitted {from}";
            if (to!="" && to!=from) when+=zh?$" · {to} 更新":$" · Updated {to}";
            lines.Add(when);
        }
        else if (clock!=null)
            lines.Add(zh?"AA# · 无法核对本轮时间。":"AA# · Run time unavailable.");
        if (progress["items"] is not Arr items)
        {
            lines.Add(Str(progress,"state")=="roster_unknown"
                ? (zh?"账号名单尚未确认。":"Account list not confirmed yet.")
                : (zh?"无法核对上次回执，请先查看 MAA 日志。":"Receipts could not be verified. Check MAA before restarting."));
            return string.Join("\n",lines);
        }
        int done=Int(progress,"confirmed"), total=items.Count;
        string header=zh?$"已核对完成 {done} / {total}":$"Confirmed {done} of {total}";
        bool single=total==1 && done==1;
        if (single && progress["rotation"]==null && items[0]?["completed_tasks"]==null && items[0]?["confirmed_at"]==null)
            return string.Join("\n",lines);
        if (progress["rotation"]!=null) lines.Add((zh?"本次接续 · ":"This run · ")+header);
        else if (!single) lines.Add(header);
        var visible=items.Take(limit-shown).ToList();
        // Keep the affected item visible even in a long rotation.
        if (items.FirstOrDefault(x=>Str(x,"state") is "check" or "active") is Obj focus &&
            !visible.Contains(focus)) visible[^1]=focus;
        foreach (var item in visible) PrintItem(item,single,false);
        if (items.Count>visible.Count) lines.Add(zh?$"另有 {items.Count-visible.Count} 份":$"{items.Count-visible.Count} more");
        if (combat) lines.Add(zh?"回执未提供作战次数、掉落或实际消耗。":"Receipts omit battle counts, drops and actual costs.");
        if (Flag(progress,"can_preview_remaining"))
            lines.Add(zh?"可单独预览未开始的配置。":"Preview unstarted profiles with aa# plan --remaining.");
        return string.Join("\n",lines);
    }
}
