// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // Display-only data stays outside the canonical plan hash and job file.
    static Obj PreviewPlan(Obj gui,Obj input,ReviewContext? before=null)
    {
        if (input.ContainsKey("remaining_from")) return PreviewRemaining(gui,input,before);
        if (Str(input,"scope")=="profiles")
        {
            var (plan,pins)=ProfilePlan(gui,input,inspect:true);
            if (plan["review"] is Obj review) AttachReceiptReview(Current(),review,true,DateTimeOffset.UtcNow,TimeZoneInfo.Local);
            return RememberPlan(before,gui,input,plan,pins);
        }
        var normalized=ExpandDailyOptions(gui,input);
        var result=Plan(gui,normalized);
        var summary=ReviewItem(Str(gui,"profile"),result,gui,normalized,[]);
        result["review"]=BuildReview(gui,input,new Arr(summary));
        return RememberPlan(before,gui,input,result,null);
    }

    // Names are labels, not proof of the logged-in account. Never change the
    // queue, a permission check or the reviewed request based on past activity.
    static void AttachReceiptReview(Obj job,Obj review,bool includeTimers,DateTimeOffset now,TimeZoneInfo zone)
    {
        // A single immutable observation covers every profile, even near a
        // reset. A continuation compares timers against its interruption instead.
        now=DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        var archive=ReceiptSnapshot(job,now,out bool check);
        bool incomplete=false;
        TimerRun[] observed=includeTimers ? ReviewTimerWindow(now,out incomplete) : [];
        var items=review["items"]!.AsArray().OfType<Obj>().ToArray();
        Obj Summary()=>new() { ["includes_native_timers"]=includeTimers,
            ["matching_profiles"]=0,["unknown_profiles"]=0,["limited"]=false };
        var today=Summary();
        today["date"]=TimeZoneInfo.ConvertTime(now,zone).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var game=Summary();
        game["as_of"]=TimeZoneInfo.ConvertTime(now,zone).ToString(LocalInstant,CultureInfo.InvariantCulture);
        game["unavailable_profiles"]=items.Count(i=>GameClock.OffsetHours(Str(i,"client"))==null);
        Compare(items,today,null);
        var days=new List<ServiceDay>();
        foreach (var group in items.GroupBy(i=>Str(i,"client")))
        {
            if (GameClock.For(group.Key,now) is not {} clock) continue;
            days.Add(clock.Day);
            Compare(group,game,clock);
        }
        if (ServiceDay.CommonWindow(days) is {} span)
        {
            string Local(DateTimeOffset at)=>TimeZoneInfo.ConvertTime(at,zone).ToString(LocalInstant,CultureInfo.InvariantCulture);
            game["latest_reset_at"]=Local(span.Start);
            game["next_reset_at"]=Local(span.End);
            game["reset_during_review"]=span.End-now<=ReviewLifetime;
        }
        review["today"]=today;
        review["game_day"]=game;

        void Compare(IEnumerable<Obj> group,Obj summary,GameClock? clock)
        {
            var day=SelectReceiptWindow(archive,check,now,zone,now-clock?.Day.Start);
            bool limited=day.Limited || incomplete ||
                (clock==null && includeTimers && RunTimeline.At(now.AddHours(-24),now,zone).DayOffset==0);
            if (limited) summary["limited"]=true;
            var aa=day.Rows.Where(r=>r.Detail.Scope=="profiles").ToLookup(r=>r.Detail.ProfileKey);
            bool InDay(DateTimeOffset at)=>clock?.Day.Contains(at) ?? RunTimeline.At(at,now,zone).DayOffset==0;
            var timers=observed.Where(r=>r.Result=="completed" && r.End is long ms &&
                InDay(DateTimeOffset.FromUnixTimeMilliseconds(ms))).ToLookup(r=>r.ProfileKey);
            foreach (var item in group)
            {
                var results=new Arr();
                if (clock!=null)
                {
                    var info=clock.Describe(zone);
                    info["sources"]=results;
                    info["limited"]=limited;
                    item["game_day"]=info;
                }
                string name=Str(item,"profile");
                var plan=ReviewValues(item["tasks"]).Where(kind=>kind!="StartUp").ToArray();
                if (name=="" || plan.Length==0) continue;
                string key=DiagnosticHash(name);
                void Add(string source,IEnumerable<(DateTimeOffset When,IEnumerable<string>? Tasks)> rows)
                {
                    var hit=ReceiptBook.Compare(plan,rows,StringComparer.Ordinal);
                    if (hit.Matches==0 && hit.MissingDetails==0) return;
                    var result=new Obj { ["source"]=source,["count"]=hit.Matches,
                        ["matching_tasks"]=AccountStrings(hit.Common),["unknown"]=hit.MissingDetails };
                    if (hit.LastMatch is {} at) SetMoment(result,"last_match",RunTimeline.At(at,now,zone));
                    if (clock!=null && source=="maa_native_timer" && hit.Matches>0)
                    {
                        // Only the queue has a known start and finish. Mark the
                        // matching types without assigning a day to each task.
                        var across=ReceiptBook.Compare(plan,timers[key].Where(clock.SpansReset)
                            .Select(t=>(DateTimeOffset.FromUnixTimeMilliseconds(t.End!.Value),(IEnumerable<string>?)t.Tasks)),
                            StringComparer.Ordinal);
                        if (across.Matches>0)
                        {
                            result["reset_crossings"]=across.Matches;
                            result["crossing_tasks"]=AccountStrings(across.Common);
                        }
                    }
                    results.Add(result);
                }
                Add("aa_workflow",aa[key].Select(r=>(r.When,
                    r.Detail.Kinds=="" ? null : (IEnumerable<string>)r.Detail.Kinds.Split(','))));
                Add("maa_native_timer",timers[key].Select(r=>(DateTimeOffset.FromUnixTimeMilliseconds(r.End!.Value),
                    r.Tasks.Length==0 ? null : (IEnumerable<string>)r.Tasks)));
                if (clock==null && results.Count>0) item["today"]=results;
                if (results.Any(x=>Int(x,"count")>0)) summary["matching_profiles"]=Int(summary,"matching_profiles")+1;
                if (results.Any(x=>Int(x,"unknown")>0)) summary["unknown_profiles"]=Int(summary,"unknown_profiles")+1;
            }
        }
    }

    static Obj ReviewItem(string profile,Obj? plan,Obj? gui,Obj request,List<string> issues)
    {
        var steps=new Arr();
        var fights=new Arr();
        var skipped=new List<string>();
        var risks=new HashSet<string>(StringComparer.Ordinal);
        var effects=new HashSet<string>(StringComparer.Ordinal);
        string scope=Str(request,"scope","current"), task=Str(request,"task");
        if (plan!=null)
        {
            if (scope=="all") steps.Add("StartUp");
            foreach (var row in TaskRows(plan))
            {
                var kind=Str(row,"type");
                var settings=row["settings"]!.AsObject();
                steps.Add(kind);
                risks.UnionWith(QueueReview.Permissions(kind,settings));
                effects.UnionWith(QueueReview.Effects(kind,settings));
                if (kind=="Fight") fights.Add(QueueReview.Combat(settings));
            }
            if (gui!=null && task.Length==0)
                foreach (var row in TaskRows(gui))
                {
                    var kind=Str(row,"type");
                    if (!Flag(row,"enabled") || (scope=="all" && kind=="StartUp")) continue;
                    if (!SelectedForRun(row,scope,task,request["overrides"] as Obj)) skipped.Add(kind);
                }
        }
        var item=new Obj {
            ["profile"]=profile, ["tasks"]=steps, ["combat"]=fights, ["skipped"]=AccountStrings(skipped),
            ["uses"]=SortedSetArray(risks), ["effects"]=SortedSetArray(effects),
            ["missing_allow"]=plan?["missing_allow"]?.DeepClone() ?? new Arr(),
            ["hazards"]=gui?["hazards"]?.DeepClone() ?? new Arr(), ["issues"]=AccountStrings(issues)
        };
        if (Str(plan,"scope")=="profiles" && GameClock.OffsetHours(Str(gui,"client"))!=null)
            item["client"]=Str(gui,"client");
        return item;
    }

    static void AddConflict(Obj item,Obj other)
    {
        var issues=item["issues"]!.AsArray();
        if (item["conflicts_with"]==null)
        {
            issues.Add("LOGIN_OVERLAP");
            item["conflicts_with"]=new Arr();
        }
        item["conflicts_with"]!.AsArray().Add(Str(other,"profile"));
    }

    // Advisory only. Never attach the native job, credentials or another
    // profile's settings to the manual request, approval or persisted workflow.
    static Obj ReviewTimers(Obj gui,Arr items)
    {
        var unavailable=new Obj { ["state"]="unavailable" };
        if (gui["plan_timers"] is not Obj raw || !Flag(raw,"ok") ||
            Int(gui,"pid")<=0 || Int(raw,"pid")!=Int(gui,"pid") || Str(raw,"profile")!=Str(gui,"profile") ||
            raw["slots"] is not Arr {Count:<=8}) return unavailable;
        try
        {
            var plan=DescribeSchedule(raw,DateTime.Now,"unchecked");
            int count=Int(plan,"enabled_count");
            var notice=new Obj { ["enabled_count"]=count,["forced"]=Flag(plan,"forced"),
                ["state"]=count==0 ? "off" : "check_schedule" };
            if (plan["warnings"]!.AsArray().Any(w=>Str(w,"code")=="INVALID_TIME")) return unavailable;
            if (plan["first_action"] is not Obj first) return notice;
            var action=first.DeepClone().AsObject();
            if (Str(action,"profile_relation")=="profile")
            {
                bool selected=items.Any(row=>Str(row,"profile")==Str(action,"profile"));
                action["profile_relation"]=selected?"in_review":"other_profile";
                if (!selected) action.Remove("profile");
            }
            notice["state"]="upcoming";
            notice["first"]=action;
            return notice;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or JsonException)
        {
            return unavailable;
        }
    }

    static Obj BuildReview(Obj gui,Obj request,Arr items)
    {
        string scope=Str(request,"scope","current");
        bool busy=!Flag(gui,"idle") || Active() || SettingUp;
        int blocked=0, approval=0;
        foreach (var item in items.OfType<Obj>())
        {
            bool invalid=item["issues"] is Arr {Count:>0} || item["hazards"] is Arr {Count:>0};
            bool missing=item["missing_allow"] is Arr {Count:>0};
            if (invalid) blocked++;
            if (missing) approval++;
            if (item["issues"] is Arr {Count:>0} issues)
                item["guidance"]=AccountStrings(ReviewValues(issues).Select(code=>ReviewIssue(code,true)));
            item["state"]=invalid ? "blocked" : missing ? "needs_approval" : scope=="all" ? "scan_pending" : "ready";
        }
        var summary=new Obj {
            ["state"]=busy || blocked>0 ? "blocked" : approval>0 ? "needs_approval" : scope=="all" ? "scan_pending" : "ready",
            ["native_run_tracking"]=Flag(gui,"native_run_tracking"),
            ["native_timers"]=ReviewTimers(gui,items),
            ["busy"]=busy, ["blocked_count"]=blocked, ["approval_count"]=approval,
            ["preserve_inventory"]=Flag(request,"preserve_inventory"), ["items"]=items
        };
        if (scope=="profiles")
        {
            summary["restore_profile"]=Str(gui,"profile");
            summary["all_saved_profiles"]=!request.ContainsKey("profiles");
            if (RotationUpdate(gui,items.OfType<Obj>().Select(item=>Str(item,"profile"))) is {} program)
                summary["program_update"]=program;
        }
        if (scope=="all")
        {
            summary["accounts_scanned"]=false;
            if (request["expected_accounts"] is Arr expected) summary["expected_count"]=expected.Count;
        }
        return summary;
    }

    static string ReviewIssue(string code,bool zh) => code switch
    {
        "UNSUPPORTED_CLIENT"=>zh?"请使用支持切号的安卓客户端":"Select an Android client with account switching",
        "FIX_DEVICE"=>zh?"请固定设备地址并关闭自动检测":"Set a fixed device and turn off auto-detect",
        "TEMPORARY_TASK"=>zh?"单次勾选会在重启后重置，请改为固定勾选":"Replace one-time selections before restarting",
        "CUSTOM_TASK"=>zh?"自定义脚本任务请在 MAA 中手动运行":"Run custom scripts manually in MAA",
        "ENABLE_STARTUP"=>zh?"请保留并启用一项开始唤醒":"Enable exactly one Wake up task",
        "ENABLE_SWITCH"=>zh?"请在开始唤醒中开启账号切换":"Turn on account switching in Wake up",
        "SET_LOGIN"=>zh?"请在开始唤醒中填写有效的登录名":"Set the login name in Wake up",
        "PROFILE_MISSING"=>zh?"未找到该配置，请核对全名":"Profile not found. Check its full name",
        "LOGIN_OVERLAP"=>zh?"同一设备的登录名相同或互相包含":"Overlapping logins on the same device",
        "DEPOT_UNVERIFIED"=>zh?"无法核对库存保持的补给，更新 AA# 或排除此任务":"Update AA# or exclude depot maintenance to avoid unverified refills",
        "NO_PROTECTED_TASKS"=>zh?"保护仓库后没有可执行的日常任务":"No daily tasks remain with inventory protection on",
        _=>zh?"核对已选任务和本次临时设置":"Check selected tasks and temporary settings"
    };
}
