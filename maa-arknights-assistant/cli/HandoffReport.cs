// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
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
