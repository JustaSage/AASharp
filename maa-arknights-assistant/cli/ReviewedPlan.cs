// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // Only the authorized desktop host keeps these fingerprints. No saved
    // requests, login names, client connections or permissions are retained.
    static long nativeRevision;
    internal static void RecordQueueStart() => Interlocked.Increment(ref nativeRevision);
    static long QueueRevision => Interlocked.Read(ref nativeRevision);
    sealed record ReviewedPlan(string LastRun,string Selection,string Target,string Roster,int Expected)
    {
        public long Revision { get; init; }=QueueRevision;
    }
    static readonly ReviewWindow<ReviewedPlan> Reviews = new(TimeSpan.FromMinutes(15),64);
    // The local page and remote clients cannot consume one another's previews.
    static readonly ReviewWindow<ReviewedPlan> PageReviews = new(TimeSpan.FromMinutes(15),1);
    sealed record ReviewContext(string LastRun,ReviewWindow<ReviewedPlan> Window)
    {
        public long Revision { get; }=QueueRevision;
    }

    static Obj StartFields(Obj request)
    {
        var fields=request.DeepClone().AsObject();
        foreach (string key in new[]{"allow","expected_accounts","plan_id"}) fields.Remove(key);
        if (!fields.ContainsKey("scope")) fields["scope"]="current";
        return fields;
    }

    static string PlanTarget(Obj gui,Obj result,Obj? pins)
    {
        // The profile pins bind the masked selectors to the effective queues.
        // An account scan for scope=all is deliberately still deferred.
        var target=new Arr(Identity(gui),ProfileHost(gui),Str(gui["run"],"id"),
            Str(gui,"adb"),Str(gui,"emulator"),Flag(gui,"auto_detect"),Flag(gui,"detect_once"),
            Int(gui,"queue_selection"),result["hazards"]?.DeepClone(),result["tasks"]?.DeepClone(),pins?.DeepClone());
        return Pin(CanonicalPlan(target)!);
    }

    static Obj RememberPlan(ReviewContext? before,Obj gui,Obj request,Obj result,Obj? pins)
    {
        if (before==null || (before.Window==Reviews && !AllowMcp) || !Flag(result,"ok") || result["review"] is not Obj review ||
            Str(review,"state") is not ("ready" or "needs_approval" or "scan_pending") ||
            Flag(review,"all_saved_profiles")) return result;
        if (before.LastRun!=Str(Current(),"id") || before.Revision!=QueueRevision) return InterveningRun();
        var fields=StartFields(request);
        var expected=request["expected_accounts"] as Arr;
        var stamp=new ReviewedPlan(before.LastRun,Pin(CanonicalPlan(fields)!),PlanTarget(gui,result,pins),
            expected==null ? "" : RosterPin(expected,Str(gui,"client")),expected?.Count ?? 0) { Revision=before.Revision };
        fields["plan_id"]=before.Window.Add(stamp);
        result["start_request"]=fields;
        return result;
    }

    static Obj PreviewOnHost(Obj p,ReviewWindow<ReviewedPlan>? window=null)
    {
        var before=new ReviewContext(Str(Current(),"id"),window ?? Reviews);
        return PreviewPlan(Connected(withTimers:true),p,before);
    }

    static bool ProtectedRequest(Obj request) =>
        request.Count==3 && Str(request,"scope") is "all" or "current" &&
        Flag(request,"preserve_inventory") && RunId(Str(request,"plan_id"));

    static Obj? ProtectedSelection(Obj result)
    {
        if (!Flag(result,"ok") || result["start_request"] is not Obj selected || !ProtectedRequest(selected) ||
            result["review"] is not Obj summary || !Flag(summary,"preserve_inventory") || Flag(summary,"busy") ||
            Str(result,"scope")!=Str(selected,"scope") || summary["items"] is not Arr {Count:1} items ||
            items[0] is not Obj row || row["tasks"] is not Arr {Count:>0} tasks ||
            tasks.Any(t=>t?.GetValue<string>() is not ("StartUp" or "Fight" or "Mall" or "Recruit" or "Award")) ||
            row["issues"] is not Arr {Count:0} || row["hazards"] is not Arr {Count:0} ||
            row["uses"] is not Arr {Count:0} || row["missing_allow"] is not Arr {Count:0} ||
            result["missing_allow"] is not Arr {Count:0} || !IsPrintable(Str(row,"profile"))) return null;
        string expected=Str(selected,"scope")=="all" ? "scan_pending" : "ready";
        return Str(summary,"state")==expected && Str(row,"state")==expected ? selected.DeepClone().AsObject() : null;
    }

    static bool PageRequest(Obj request) => ProtectedRequest(request) ||
        (Str(request,"scope")=="profiles" && RunId(Str(request,"remaining_from")) &&
         RunId(Str(request,"plan_id")) && !request.ContainsKey("allow") && request["profiles"] is Arr {Count:>0});

    static Obj SubmitPageSelection(Obj request)
    {
        try
        {
            if (!PageRequest(request)) return ExpiredPlan();
            ReconcileWorker();
            return Submit(request,PageReviews);
        }
        catch (Exception ex) { return Failure(ex); }
        finally { PageReviews.Take(Str(request,"plan_id")); }
    }

    static Obj ExpiredPlan() => Problem("PLAN_EXPIRED",
        "预览已失效。请先查 maa_status，确认没有提交过再重新预览。","plan","check_run");

    static Obj InterveningRun() => Problem("PLAN_CHANGED",
        "预览后 MAA 已开始过其他任务。请核对执行结果并重新预览，未重复提交。","plan","check_run");

    static Obj ChangedPlan(string id,ReviewWindow<ReviewedPlan> window)
    {
        window.Take(id);
        return Problem("PLAN_CHANGED","预览后任务、登录配置或设备已变化。请重新预览并确认。未提交任务。",
            "plan","preview_again");
    }

    static string SubmissionMark(string id) => Pin(JsonValue.Create(id)!);

    static Obj? MatchReview(Obj job,Obj input,string id,ReviewWindow<ReviewedPlan> window,out ReviewedPlan? stamp)
    {
        stamp=null;
        if (!RunId(id)) return ExpiredPlan();
        if (Str(job,"plan_submission")==SubmissionMark(id))
        {
            var duplicate=Problem("PLAN_SUBMITTED","这份预览已经提交过。请查原任务进度，没有重复提交。",
                "plan","check_run");
            duplicate["workflow"]=new Obj { ["id"]=Str(job,"id"), ["state"]=Str(job,"state") };
            return duplicate;
        }
        stamp=window.Read(id);
        if (stamp==null) return ExpiredPlan();
        if (stamp.Revision!=QueueRevision)
        {
            window.Take(id);
            return InterveningRun();
        }
        if (stamp.LastRun!=Str(job,"id")) return ChangedPlan(id,window);
        if (stamp.Selection!=Pin(CanonicalPlan(StartFields(input))!))
            return Problem("PLAN_ARGUMENTS","请原样使用 maa_plan 返回的 start_request，只另加本次获准的 allow。若要更改计划，请重新预览。",
                "plan","preview_again");
        return null;
    }
}
