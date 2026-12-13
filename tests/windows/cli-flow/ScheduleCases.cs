// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
namespace AASharp;

internal static partial class Cli
{
    internal static int ScheduleCases()
    {
        static Obj Timer(int index,int h,int m,string profile="Default")=>new() {
            ["slot"]=index,["hour"]=h,["minute"]=m,["profile"]=profile,
            ["profile_exists"]=profile!="removed",["different_config"]=profile!="Default"
        };
        var start=new DateTime(2026,12,31,23,41,47);
        var raw=new Obj {["ok"]=true,["auto_load"]=true,["profile"]="Default",["custom_profile"]=true,
            ["wake_enabled"]=true,["forced"]=true,["busy"]=true,["task_name"]="private",
            ["slots"]=new Arr(Timer(1,0,1,"Morning"),Timer(2,0,1),Timer(3,12,33,"removed")) };
        raw["slots"]![1]!["temporary"]=true;
        var before=Json(raw);
        var plan=DescribeSchedule(raw,start,"missing");
        static bool Has(Obj result,string code)=>result["warnings"]!.AsArray().Any(w=>Str(w,"code")==code);
        Require(Str(plan["next"],"start_at")=="2027-01-01T00:01" && Str(plan["next"],"wake_at")=="2026-12-31T23:56"
            && Str(plan["next"],"switch_at")=="2026-12-31T23:59","cross-midnight lead");
        Require(Json(raw)==before && !Json(plan).Contains("private"),"read-only schedule");
        Require(Int(plan["slots"]![1],"shadowed_by")==1 && Has(plan,"DUPLICATE_TIME") && Has(plan,"PROFILE_MISSING")
            && Has(plan,"WAKE_MISSING") && Has(plan,"TEMPORARY_TIMER") && Has(plan,"FORCE_CAN_INTERRUPT"),"warnings");
        raw["slots"]!.AsArray().Add(Timer(4,23,59));
        raw["slots"]!.AsArray().Add(Timer(5,24,23));
        plan=DescribeSchedule(raw,start,"verified");
        Require(Int(plan["next"],"slot")==4 && Has(plan,"PROFILE_TIME_COLLISION") && Has(plan,"INVALID_TIME"),"overlap");
        raw["forced"]=false;
        raw["wake_enabled"]=false;
        plan=DescribeSchedule(raw,new DateTime(2027,1,1,0,1,59),"off");
        Require(Has(plan,"BUSY_MAY_SKIP") && Has(plan,"KEEP_MAA_OPEN") && Flag(plan["next"],"current_minute")
            && Has(plan,"SWITCH_MISSED_CHECK_PROFILE") && plan["next"]!["wake_at"]==null,"missed switch");
        raw["slots"]=new Arr();
        plan=DescribeSchedule(raw,start,"off");
        Require(plan["next"]==null && Int(plan,"enabled_count")==0 && HumanSchedule(plan).Contains("No enabled"),"empty");
        // Two different targets one minute apart: the second pre-switch
        // happens before the first start, even when the first target was active.
        raw["slots"]=new Arr(Timer(1,0,5),Timer(2,0,6,"Morning"));
        var near=DescribeSchedule(raw,start,"off");
        Require(Has(near,"PROFILE_MISMATCH_RISK") && Str(near["slots"]![0],"projected_profile")=="Morning",
            "a later pre-switch can redirect an earlier native timer");
        var original=new Obj{ ["tasks"]=new Arr(new Obj{["type"]="Award",["enabled"]=true,["settings"]=new Obj()}) };
        var alternate=new Obj{ ["tasks"]=new Arr(
            new Obj{["type"]="StartUp",["enabled"]=true,
                ["settings"]=new Obj{ ["AccountSwitchEnabled"]=true,["AccountName"]="never-share" }},
            new Obj{["type"]="Fight",["enabled"]=true,
                ["settings"]=new Obj{ ["StagePlan"]=new Arr("1-7"),["UseStone"]=true,["StoneCount"]=2 }},
            new Obj{["type"]="Recruit",["enabled"]=false,["settings"]=new Obj{["UseExpedited"]=true}}) };
        var profileData=new Dictionary<string,Obj>{{"Default",original},{"Morning",alternate}};
        AttachScheduledQueues(near,profileData);
        Require(Str(near["next"]!["projected_queue"],"account_mode")=="configured" &&
            Json(near["next"]!["queue"]!["tasks"]!)=="[\"Award\"]" &&
            Json(near["next"]!["projected_queue"]!["uses"]!)=="[\"stone\"]" && !Json(near).Contains("never-share")
            && !Json(near).Contains("expedited") && HumanSchedule(near).Contains("1-7") &&
            ScheduleText(near,true).Contains("可能改跑"), "show the projected queue without disclosing the selector");
        var degraded=DescribeSchedule(raw,start,"off");
        AttachScheduledQueues(degraded,null);
        Require(Has(degraded,"QUEUE_UNAVAILABLE") && Str(degraded["next"],"time")=="00:05",
            "missing tasks do not erase timer diagnostics");
        raw["forced"]=true;
        Require(Has(DescribeSchedule(raw,start,"off"),"PROFILE_MISMATCH_SKIP"),
            "forced timer must not be shown running the wrong profile");
        raw["slots"]=new Arr(Timer(1,0,5,"Morning"),Timer(2,0,50));
        Require(Str(DescribeSchedule(raw,start,"off")["slots"]![1],"switch_at")=="2027-01-01T00:48",
            "return to the initial profile still needs a switch");
        raw["slots"]=new Arr(Timer(1,0,1,"Morning"),Timer(2,23,59));
        var crossed=DescribeSchedule(raw,start,"off");
        Require(Int(crossed["slots"]![1],"start_preempted_by")==1,"higher priority pre-switch wins");
        raw["slots"]=new Arr(Timer(1,23,59),Timer(2,0,1,"Morning"));
        crossed=DescribeSchedule(raw,start,"off");
        Require(Int(crossed["slots"]![1],"switch_preempted_by")==1,"higher priority start wins");
        raw["slots"]=new Arr(Timer(2,0,5),Timer(1,21,40,"Morning"),Timer(3,25,0));
        plan=DescribeSchedule(raw,start,"off");
        Require(Json(plan["order"]!)=="[2,1]" && Has(plan,"INVALID_TIME"),"time order and invalid slot");
        raw["custom_profile"]=false;
        raw["slots"]=new Arr(Timer(1,0,1,"Morning"),Timer(2,23,59));
        plan=DescribeSchedule(raw,start,"off");
        Require(Int(plan["slots"]![1],"start_preempted_by")==1 && plan["slots"]![0]!["switch_at"]==null &&
            Str(plan["slots"]![0],"projected_profile")=="Default","non-custom checks reserve a minute without switching");
        const string exe=@"C:\app\MAA.exe";
        const string xml="""
            <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><CalendarTrigger><StartBoundary>2000-01-01T23:56:00</StartBoundary><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger></Triggers>
              <Settings><WakeToRun>true</WakeToRun></Settings>
              <Actions><Exec><Command>C:\app\MAA.exe</Command><Arguments>--skip-startup-auto-run --keep-awake 10</Arguments><WorkingDirectory>C:\app</WorkingDirectory></Exec></Actions>
            </Task>
            """;
        var timers=new Arr(Timer(1,0,1));
        Require(MatchWakeTask(xml,exe,timers)=="verified","right MAA and trigger");
        foreach (var changed in new[]{"23:56","--skip-startup-auto-run","true","MAA.exe","DaysInterval>1"})
            Require(MatchWakeTask(xml.Replace(changed,changed+"X"),exe,timers)=="mismatch","wrong wake schedule");
        Require(MatchWakeTask(xml.Replace("<Settings>","<Settings><Enabled>false</Enabled>"),exe,timers)=="disabled","disabled");
        Require(!Flag(SetupBrief(new Obj { ["ok"]=true,["state"]="verified",["code"]="VERIFIED" }),"ready"),"false success");
        Console.WriteLine("Schedule, timer collisions, bootstrap readiness and Windows wake settings passed.");
        return 0;
    }
}
