// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // Only the authorized desktop host keeps these fingerprints. No saved
    // requests, login names, client connections or permissions are retained.
    sealed record ReviewedPlan(string LastRun,string Selection,string Target,string Roster,int Expected);
    static readonly ReviewWindow<ReviewedPlan> Reviews = new(TimeSpan.FromMinutes(15),64);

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

    static Obj RememberPlan(string? before,Obj gui,Obj request,Obj result,Obj? pins)
    {
        if (before==null || !AllowMcp || !Flag(result,"ok") || result["review"] is not Obj review ||
            Str(review,"state") is not ("ready" or "needs_approval" or "scan_pending") ||
            Flag(review,"all_saved_profiles") || before!=Str(Current(),"id")) return result;
        var fields=StartFields(request);
        var expected=request["expected_accounts"] as Arr;
        var stamp=new ReviewedPlan(before,Pin(CanonicalPlan(fields)!),PlanTarget(gui,result,pins),
            expected==null ? "" : RosterPin(expected,Str(gui,"client")),expected?.Count ?? 0);
        fields["plan_id"]=Reviews.Add(stamp);
        result["start_request"]=fields;
        return result;
    }

    static Obj PreviewOnHost(Obj p)
    {
        string before=Str(Current(),"id");
        return PreviewPlan(Connected(),p,before);
    }

    static Obj ExpiredPlan() => Problem("PLAN_EXPIRED",
        "预览已失效。请先查 maa_status，确认没有提交过再重新预览。","plan","check_run");

    static Obj ChangedPlan(string id)
    {
        Reviews.Take(id);
        return Problem("PLAN_CHANGED","预览后任务、登录配置或设备已变化。请重新预览并确认。未提交任务。",
            "plan","preview_again");
    }

    static string SubmissionMark(string id) => Pin(JsonValue.Create(id)!);

    static Obj? MatchReview(Obj job,Obj input,string id,out ReviewedPlan? stamp)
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
        stamp=Reviews.Read(id);
        if (stamp==null) return ExpiredPlan();
        if (stamp.LastRun!=Str(job,"id")) return ChangedPlan(id);
        if (stamp.Selection!=Pin(CanonicalPlan(StartFields(input))!))
            return Problem("PLAN_ARGUMENTS","请原样使用 maa_plan 返回的 start_request，只另加本次获准的 allow。若要更改计划，请重新预览。",
                "plan","preview_again");
        return null;
    }
}
