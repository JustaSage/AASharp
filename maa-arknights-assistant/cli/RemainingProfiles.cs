// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    static string ProfileHost(Obj gui) => Pin(new Arr(BuildVersion,Str(gui,"platform"),
        Path.TrimEndingDirectorySeparator(Str(gui,"maa_dir")).ToUpperInvariant()));

    static Obj RemainingProblem(string code) => Problem(code,code switch {
        "REMAINING_CHANGED"=>"原配置、顺序、设备或队列已变化，请重新预览。没有执行任务。",
        "REMAINING_STALE"=>"上次工作流已变化，请重新查看任务进度。",
        "REMAINING_ARGUMENTS"=>"预览只需传 remaining_from。开始时请按预览逐项确认剩余配置，重新核对资源授权。",
        _=>"没有可单独接续的配置，或上次执行结果仍需核对。请先查看任务进度。"
    },"plan","check_run");

    // An explicit new submission, not a background replay. Only completed
    // prefixes ending between profiles can be skipped. A disk record cannot
    // grant permissions or select the new request on behalf of the caller.
    static (Obj? Request, Obj? Error) RemainingProfiles(Obj gui,Obj input,bool preview,
        out Dictionary<string,Obj>? configs,out Obj job)
    {
        configs=null;
        string source=Str(input,"remaining_from");
        job=Current();
        if (!(preview && source=="latest") && (!RunId(source) || source!=Str(job,"id")))
            return (null, RemainingProblem("REMAINING_STALE"));
        if (preview && input.Count!=1) return (null, RemainingProblem("REMAINING_ARGUMENTS"));
        if (Str(job,"scope")!="profiles" || job["hosted_handoff"]!=null || job["failed_receipt"]!=null ||
            ReadProgress(job) is not { AtBoundary:true } progress || job["request"] is not Obj previous ||
            previous["profiles"] is not Arr names)
            return (null, RemainingProblem("REMAINING_UNAVAILABLE"));
        if (Str(job,"profile_host")!=ProfileHost(gui)) return (null, RemainingProblem("REMAINING_CHANGED"));
        var expected=previous.DeepClone().AsObject();
        expected.Remove("allow");
        expected["profiles"]=new Arr(names.Skip(progress.Completed).Select(n=>n!.DeepClone()).ToArray());
        expected["remaining_from"]=Str(job,"id");
        if (!preview)
        {
            var supplied=input.DeepClone().AsObject();
            supplied.Remove("allow");
            if (!JsonNode.DeepEquals(supplied,expected)) return (null, RemainingProblem("REMAINING_ARGUMENTS"));
        }
        // Compare the *entire* initial rotation, including finished profiles.
        // Old permissions enter this comparison only, never the new plan or run.
        try
        {
            configs=ProfileInventory(gui);
            var (plan,pins)=ProfilePlan(gui,previous,inventory:configs);
            if (!JsonNode.DeepEquals(pins,job["profile_pins"]) ||
                !JsonNode.DeepEquals(ProfilePhases(plan),job["profile_phases"]))
                return (null, RemainingProblem("REMAINING_CHANGED"));
        }
        catch (InvalidOperationException) { return (null, RemainingProblem("REMAINING_CHANGED")); }
        if (preview) return (expected,null);
        var next=input.DeepClone().AsObject();
        next.Remove("remaining_from");
        return (next,null);
    }

    static Obj PreviewRemaining(Obj gui,Obj input,ReviewContext? before)
    {
        var (request,error)=RemainingProfiles(gui,input,true,out var configs,out var job);
        if (error!=null) return error;
        var selected=request!.DeepClone().AsObject();
        selected.Remove("remaining_from");
        var (result,pins)=ProfilePlan(gui,selected,inspect:true,inventory:configs);
        if (Flag(result,"ok")) result["remaining_request"]=request;
        if (result["review"] is Obj review)
        {
            AttachRotationReview(job,review,configs!.Keys);
            AttachReceiptReview(job,review,false,DateTimeOffset.UtcNow,TimeZoneInfo.Local);
            AttachTimerHistory(job,review);
        }
        return RememberPlan(before,gui,request,result,pins);
    }

    // Completed rows are context for a new decision, never selectable work.
    // The inventory was already checked by RemainingProfiles. Do not read MAA
    // again or copy review fields back into the request or profile pins.
    static void AttachRotationReview(Obj job,Obj review,IEnumerable<string> names)
    {
        if (review["items"] is not Arr {Count:>0} selected ||
            DescribeProgress(job,()=>names) is not Obj progress || !Flag(progress,"can_preview_remaining") ||
            progress["items"] is not Arr last) return;
        int offset=Int(progress,"confirmed");
        if (offset<1 || last.Count-offset!=selected.Count) return;
        for (int i=0;i<selected.Count;i++)
            if (selected[i] is not Obj row || Str(last[offset+i],"state")!="not_started" ||
                Str(last[offset+i],"profile")!=Str(row,"profile")) return;
        var prior=progress["rotation"] as Obj;
        if (prior!=null && Str(prior,"state")!="tracked")
        {
            review["rotation"]=new Obj { ["state"]="unavailable",["last_run_confirmed"]=offset };
            return;
        }
        int run=Int(prior,"runs",1);
        var completed=prior?["earlier"]?.DeepClone().AsArray() ?? new Arr();
        for (int i=0;i<offset;i++)
        {
            var row=last[i]!.DeepClone().AsObject();
            row["run"]=run;
            row["rotation_index"]=completed.Count+1;
            completed.Add(row);
        }
        for (int i=0;i<selected.Count;i++) selected[i]!["rotation_index"]=completed.Count+i+1;
        review["rotation"]=new Obj { ["state"]="tracked",["runs"]=run,["confirmed"]=completed.Count,
            ["total"]=completed.Count+selected.Count,["remaining"]=selected.Count,["completed_items"]=completed };
    }

    // "Not started" belongs to a single AA# workflow. A native timer may
    // have used that profile independently. This is display-only evidence.
    static void AttachTimerHistory(Obj job,Obj review)
    {
        var now=DateTimeOffset.UtcNow;
        var history=new Obj { ["source"]="maa_native_timer",["state"]="unknown_time" };
        review["timer_history"]=history;
        if (WorkflowTimes(job,now,new())?.Last is not {} boundary) return;
        SetMoment(history,"since",boundary);
        var observed=ReviewTimerWindow(now,out bool limited);
        limited|=now-boundary.Local>TimeSpan.FromDays(1);
        history["limited"]=limited;
        int matches=0;
        foreach (var item in review["items"]!.AsArray().OfType<Obj>())
        {
            string name=Str(item,"profile");
            if (name.Length==0) continue;
            string key=DiagnosticHash(name);
            var confirmed=new HashSet<string>(StringComparer.Ordinal);
            Obj? activity=null;
            int count=0;
            foreach (var run in observed)
            {
                if (run.ProfileKey!=key) continue;
                var start=DateTimeOffset.FromUnixTimeMilliseconds(run.Start);
                DateTimeOffset? end=run.End is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
                var timing=RunTimeline.CompareActivity(boundary.Local,start,end,now);
                if (timing is not (RunTimeline.Timing.After or RunTimeline.Timing.Overlap)) continue;
                count++;
                if (run.Result=="completed") confirmed.UnionWith(run.Tasks);
                if (activity!=null) continue; // The most recent observed start represents this profile.
                activity=new Obj {
                    ["state"]=run.Result,["timing"]=timing==RunTimeline.Timing.After ? "after" : "overlap"
                };
                SetMoment(activity,"started",RunTimeline.At(start,now,TimeZoneInfo.Local));
                if (end is {} finish) SetMoment(activity,"ended",RunTimeline.At(finish,now,TimeZoneInfo.Local));
            }
            if (activity==null) continue;
            activity["count"]=count;
            activity["matching_tasks"]=AccountStrings(ReviewValues(item["tasks"]).Where(confirmed.Contains).Distinct());
            item["timer_activity"]=activity;
            matches++;
        }
        history["matching_profiles"]=matches;
        history["state"]=matches>0 ? "review" : limited && observed.Length==0 ? "unavailable" : "no_match";
    }
}
