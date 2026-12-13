// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // Queue receipts and the return to this submission's starting profile
    // are separate outcomes. The saved host identity is historical. Do not
    // check today's active profile or infer which game account is logged in.
    static string? ProfileReturn(Obj job,RunProgress.Report? report)
    {
        if (Str(job,"scope")!="profiles" || report is not {Running:false,HasOpenStep:false} done ||
            done.Completed!=done.Total) return null;
        if (Str(job,"state")!="completed") return "unconfirmed";
        if (!job.ContainsKey("hosted_origin")) return null; // older or externally driven workflow
        if (job["hosted_origin"] is not Arr { Count:6 } origin || job["target"] is not Arr { Count:6 } last ||
            origin[1] is not JsonValue start || !start.TryGetValue<int>(out int initialPid) || initialPid<=0 ||
            last[1] is not JsonValue end || !end.TryGetValue<int>(out int finalPid) ||
            finalPid<=0 || finalPid!=Int(job,"worker_pid") || job["hosted_handoff"]!=null) return "unconfirmed";
        for (int i=0;i<origin.Count;i++)
        {
            if (i==1) continue; // MAA restarts when switching profiles.
            if (origin[i] is not JsonValue field || !field.TryGetValue<string>(out string? value) ||
                !JsonNode.DeepEquals(origin[i],last[i]) || i==0 && value!="windows" ||
                i is 2 or 3 or 4 && string.IsNullOrWhiteSpace(value)) return "unconfirmed";
        }
        return "confirmed";
    }

    static bool CheckStartingProfile(Obj? progress) => Str(progress?["profile_return"],"state")=="unconfirmed";

    static string ProfileReturnText(bool check,bool zh) => check
        ? (zh?"队列已完成，未能确认恢复本轮起始配置。请核对 MAA 当前配置，无需重跑。":
            "Queues complete. Check the starting profile in MAA. Do not rerun the queues.")
        : (zh?"结束时已核对 MAA 处于本轮起始配置。":"MAA was on this run's starting profile at completion.");

    // This is a description of a saved request. Only the next MAA process can
    // authenticate and accept it. Never call a launcher or advance the worker here.
    static Obj? SavedHandoff(Obj job,RunProgress.Report report,Arr items,DateTimeOffset now)
    {
        if (Str(job,"scope")!="profiles" || Str(job,"state")!="preparing" || !job.ContainsKey("hosted_handoff"))
            return null;
        var unknown=new Obj { ["state"]="unverified",["source"]="saved_checkpoint",["next_action"]="check_run" };
        try
        {
            if (report.HasOpenStep || !report.Running || job["failed_receipt"]!=null ||
                job["hosted_handoff"] is not Obj transfer || Str(transfer,"version")!=BuildVersion ||
                Str(transfer,"mac") is not {Length:64} mac || !mac.All(char.IsAsciiHexDigit) ||
                job["target"] is not Arr {Count:6} from || job["hosted_origin"] is not Arr {Count:6} origin ||
                from[0]?.GetValue<string>()!="windows" || origin[0]?.GetValue<string>()!="windows" ||
                Int(job,"worker_pid")<=0 || from[1]?.GetValue<int>()!=Int(job,"worker_pid") ||
                !(job["worker_birth"]?.GetValue<long>()>0) ||
                WorkflowTimes(job,now,new())?.Last is not {} last) return unknown;
            bool restoring=report.Completed==report.Total;
            int index=restoring ? report.Total : report.Completed+1;
            var item=items[index-1];
            string name=restoring ? origin[2]?.GetValue<string>()??"" : Str(item,"profile");
            if (Int(job,"index")!=index || !DisplayableProfile(name) ||
                name!=Str(job,"next_profile") || from[2]?.GetValue<string>()==name) return unknown;
            var expires=DateTimeOffset.FromUnixTimeMilliseconds(checked((long)Math.Round(Num(transfer,"expires")*1000)));
            var span=expires-last.Local;
            // The worker samples the clock separately for updated and expires.
            if (span<TimeSpan.FromSeconds(ProfileHandoffSeconds) ||
                span>TimeSpan.FromSeconds(ProfileHandoffSeconds+1)) return unknown;
            bool stopping=StopRequested(job), expired=now>=expires;
            var info=new Obj { ["source"]="saved_checkpoint",["phase"]=restoring?"restore_profile":"switch_profile",
                ["state"]=stopping?"stopping":expired?"expired":"waiting",
                ["next_action"]=!stopping && expired?"check_run":"check_status" };
            if (!restoring)
            {
                info["index"]=index;
                if (item?["rotation_index"] is {} position) info["rotation_index"]=position.DeepClone();
            }
            SetMoment(info,"expires",RunTimeline.At(expires,now,TimeZoneInfo.Local));
            return info;
        }
        catch (Exception ex) when (DiagnosticReadError(ex) || ex is FormatException) { return unknown; }
    }

    static string HandoffText(Obj info,bool zh)
    {
        if (Str(info,"state")=="unverified") return zh?"无法核对配置切换记录。请查看 MAA，勿重复提交。":
            "Profile change unverified. Check MAA before resubmitting.";
        if (Str(info,"state")=="stopping") return zh?"切换期间已请求停止。请稍后核对状态。":
            "Stop requested during the profile change. Check status again shortly.";
        bool restore=Str(info,"phase")=="restore_profile";
        int index=Int(info,"rotation_index",Int(info,"index"));
        if (Str(info,"state")=="expired")
            return restore ? (zh?"队列已完成，恢复初始配置超时。请核对 MAA 当前配置，勿重跑。":
                "Queues complete. Restoring the original profile timed out. Check MAA. Do not repeat the queues.") :
                (zh?$"切换到第 {index} 份配置的等待时间已过。请核对 MAA，勿重复提交。":
                    $"The wait for profile {index} has expired. Check MAA before resubmitting.");
        string at=MomentText(info,"expires",zh,seconds:true);
        string phase=restore ? (zh?"队列已完成，等待 MAA 恢复初始配置": "Queues complete. Waiting for MAA to restore the original profile") :
            (zh?$"等待 MAA 切换到第 {index} 份配置":$"Waiting for MAA to switch to profile {index}");
        return zh?$"{phase}，最晚等到{at}。可稍后查看状态。":$"{phase}. Deadline · {at}. Check status again shortly.";
    }
}
