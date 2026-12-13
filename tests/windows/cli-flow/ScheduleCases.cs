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
        // A clock tick may have started without a task ever entering a queue.
        var clock=raw.DeepClone().AsObject();
        clock["slots"]=new Arr(Timer(1,23,41));
        clock["last_timer_minute"]="2026-12-31T23:41";
        var seen=DescribeSchedule(clock,start,"off",TimeZoneInfo.Utc);
        Require(seen["next"]==null && Int(seen,"enabled_count")==1 && Has(seen,"CLOCK_VISITED") &&
            Str(seen["slots"]![0],"projection")=="clock_blocked" && HumanSchedule(seen).Contains("minute already seen") &&
            ForecastText(seen,true).Contains("本分钟已到") && !HumanSchedule(seen).Contains("No enabled"),"current tick");
        clock["slots"]=new Arr(Timer(1,23,42,"Morning"),Timer(2,0,3,"Morning"));
        clock["last_timer_minute"]="2027-01-01T00:01";
        clock["wake_enabled"]=true;
        var held=DescribeSchedule(clock,start,"verified",TimeZoneInfo.Utc);
        Require(Has(held,"CLOCK_ROLLBACK") && Has(held,"CLOCK_BEHIND") && Int(held["next"],"slot")==2 &&
            Str(held["next"],"switch_clock")=="behind" && held["next"]!["wake_clock"]==null &&
            Str(held["next"],"projection")=="check_profile" && Str(held["next"],"projected_profile")=="Default" &&
            HumanSchedule(held).Contains("2027-01-01 00:01"),"clock rollback, independent Windows wake");
        clock["last_timer_minute"]="unreadable private date";
        var unknown=DescribeSchedule(clock,start,"verified",TimeZoneInfo.Utc);
        Require(!Has(unknown,"CLOCK_ROLLBACK") && !Json(unknown).Contains("private") && Int(unknown["next"],"slot")==1,
            "unavailable callback must preserve configured times");
        var atTwo=new DateTime(1,1,1,2,0,0);
        var season=TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new(2026,1,1),new(2026,12,31),TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(atTwo,3,8),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(atTwo,11,1));
        var zone=TimeZoneInfo.CreateCustomTimeZone("Timers",TimeSpan.FromHours(-5),"Timers","STD","DST",[season]);
        clock["slots"]=new Arr(Timer(1,2,58,"Morning"),Timer(2,3,0,"Morning"));
        var jump=DescribeSchedule(clock,new DateTime(2026,3,8,1,55,0),"verified",zone);
        Require(Int(jump["next"],"slot")==2 && !Has(jump,"PROFILE_TIME_COLLISION") &&
            Str(jump["next"],"switch_clock")=="missing" && Str(jump["next"],"wake_clock")=="missing" &&
            Str(jump["next"],"projection")=="check_profile" && Str(jump["next"],"projected_profile")=="Default" &&
            HumanSchedule(jump).Contains("does not exist") && ForecastText(jump,true).Contains("时钟会跳过"),"spring gap");
        clock["slots"]=new Arr(Timer(1,1,30));
        var repeated=DescribeSchedule(clock,new DateTime(2026,11,1,0,57,0),"verified",zone);
        Require(Has(repeated,"CLOCK_AMBIGUOUS") && Str(repeated["next"],"start_clock")=="ambiguous" &&
            HumanSchedule(repeated).Contains("local time repeats") && repeated["order"]!.AsArray().Count==1,"fall repeat");
        var east=TimeZoneInfo.CreateCustomTimeZone("East",TimeSpan.FromHours(8),"East","East");
        var server=new Obj {["ok"]=true,["profile"]="Default",["custom_profile"]=true,["auto_load"]=true,
            ["timer_clients"]=new Obj { ["Default"]="Official",["Morning"]="YoStarKR",["West"]="YoStarEN",["Extra"]="private" },
            ["slots"]=new Arr(Timer(1,3,59),Timer(2,4,0),Timer(3,4,10),Timer(4,4,11),Timer(5,4,0)) };
        before=Json(server);
        var reset=DescribeSchedule(server,start,"off",east);
        var slots=reset["slots"]!.AsArray();
        Require(Str(slots[0]!["game_day"],"game_date")=="2026-12-31" && slots[0]!["reset_window"]==null &&
            Str(slots[1]!["game_day"],"game_date")=="2027-01-01" && Str(slots[1]!["reset_window"],"after_local")=="2027-01-01T04:10:00.000+08:00" &&
            slots[2]!["reset_window"]!=null && slots[3]!["reset_window"]==null && slots[4]!["reset_window"]==null &&
            slots[4]!["game_day"]==null && reset["warnings"]!.AsArray().Count(w=>Str(w,"code")=="GAME_RESET_WINDOW")==2,
            "reset interval includes 04:00 and 04:10, not adjacent minutes or shadowed starts");
        Require(Json(server)==before && !Json(reset).Contains("timer_clients") && !Json(reset).Contains("private") &&
            ForecastText(reset,true).Contains("游戏闪断") && HumanSchedule(reset).Contains("after 01-01 04:10"),
            "read-only, redacted and bilingual reset advice");
        server["slots"]=new Arr(Timer(1,3,5,"Morning"),Timer(2,19,0,"West"));
        var remote=DescribeSchedule(server,start,"off",east);
        Require(Str(remote["first_action"],"action")=="switch_profile" && remote["first_action"]!["reset_window"]!=null &&
            Str(remote["next"]!["game_day"],"server_start")=="2027-01-01T04:05" &&
            Str(remote["next"]!["reset_window"],"after_local")=="2027-01-01T03:10:00.000+08:00" &&
            Str(remote["slots"]![1]!["reset_window"],"after_local")=="2027-01-01T19:10:00.000+08:00",
            "KR and EN timers use their own clocks at launch");
        server["slots"]=new Arr(Timer(1,3,12,"Morning"));
        var onlySwitch=DescribeSchedule(server,start,"off",east);
        Require(Str(onlySwitch["first_action"],"at")=="2027-01-01T03:10" &&
            onlySwitch["first_action"]!["reset_window"]==null && !Has(onlySwitch,"GAME_RESET_WINDOW"),
            "switch time inside the reset interval does not imply a risky start");
        server["slots"]=new Arr(Timer(1,4,5,"Morning"));
        var tooLate=new DateTime(2027,1,1,4,4,0);
        var mismatch=DescribeSchedule(server,tooLate,"off",east);
        Require(Str(mismatch["next"],"projection")=="check_profile" &&
            Str(mismatch["next"]!["game_day"],"reference_client")=="Official" && Has(mismatch,"GAME_RESET_WINDOW"),
            "missed preparation follows the projected profile clock");
        server["forced"]=true;
        var skipped=DescribeSchedule(server,tooLate,"off",east);
        Require(Str(skipped["next"],"projection")=="skip" && !Has(skipped,"GAME_RESET_WINDOW") &&
            skipped["next"]!["game_day"]==null,"skip is not a launch");
        server["slots"]=new Arr(Timer(1,1,4));
        var repeatedZone=TimeZoneInfo.CreateCustomTimeZone("Repeated",TimeSpan.FromHours(5),"R","RS","RD",[season]);
        var possible=DescribeSchedule(server,new DateTime(2026,11,1,0,1,0),"off",repeatedZone);
        Require(Flag(possible["next"]!["reset_window"],"ambiguous") && possible["next"]!["game_day"]==null &&
            Str(possible["next"]!["reset_window"],"after_local")=="2026-11-01T01:10:00.000+05:00" &&
            HumanSchedule(possible).Contains("+05:00"),"ambiguous start checks both offsets without assigning a definite date");
        server["slots"]=new Arr(Timer(1,2,4));
        var missing=DescribeSchedule(server,new DateTime(2026,3,8,1,15,0),"off",repeatedZone);
        Require(missing["next"]==null && !Has(missing,"GAME_RESET_WINDOW"),"missing clock cannot cause a reset warning");
        server["slots"]=new Arr(Timer(1,4,1));
        server.Remove("timer_clients");
        var legacy=DescribeSchedule(server,start,"off",east);
        Require(legacy["next"]!["game_day"]==null && !Has(legacy,"GAME_RESET_WINDOW"),"missing clock data must not default to Official");
        Console.WriteLine("Per-timer server days, reset boundaries, switches, projected profiles, skipped and repeated starts passed.");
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
        var reviewGui=new Obj{["pid"]=42,["profile"]="Default",["idle"]=true};
        var upcoming=raw.DeepClone().AsObject();
        upcoming["pid"]=42;
        upcoming["forced"]=true;
        var soon=DateTime.Now.AddMinutes(10);
        upcoming["slots"]=new Arr(Timer(1,soon.Hour,soon.Minute,"Morning"));
        reviewGui["plan_timers"]=upcoming;
        var reviewRequest=new Obj {["scope"]="profiles",["profiles"]=new Arr("Morning"),
            ["preserve_inventory"]=true,["remaining_from"]="prior"};
        var summary=BuildReview(reviewGui,reviewRequest,new Arr(new Obj {["profile"]="Morning",["tasks"]=new Arr("Award"),["combat"]=new Arr()}));
        Require(Str(summary["native_timers"]?["first"],"action")=="switch_profile",
            "remaining preview missed the native profile change before the next start");
        var first=summary["native_timers"]!["first"];
        Require(Str(first,"profile_relation")=="in_review" && Str(first,"at")==soon.AddMinutes(-2).ToString(ClockFormat,CultureInfo.InvariantCulture)
            && Str(first,"start_at")==soon.ToString(ClockFormat,CultureInfo.InvariantCulture) &&
            Flag(summary["native_timers"],"forced") && !Json(summary).Contains("private"),"first intervention");
        var display=new Obj {["ok"]=true,["scope"]="profiles",["review"]=summary,["remaining_request"]=reviewRequest};
        Require(ReviewText(display,true).Contains("切换到本轮配置") && ReviewText(display,true).Contains("强制定时可能中断") &&
            ReviewText(display,false).Contains("inventory protection does not apply"),"visible timer advice");
        var selected=new Arr(new Obj {["profile"]="Default"});
        var other=ReviewTimers(reviewGui,selected);
        Require(Str(other["first"],"profile_relation")=="other_profile" && !Json(other).Contains("Morning"),"private profile");
        upcoming["custom_profile"]=false;
        var active=ReviewTimers(reviewGui,selected);
        Require(Str(active["first"],"profile_relation")=="active" && Str(active["first"],"action")=="start" &&
            active["first"]!["profile"]==null,"active profile not yet known");
        upcoming["pid"]=43;
        Require(Str(ReviewTimers(reviewGui,selected),"state")=="unavailable","wrong process");
        upcoming["pid"]=42;
        upcoming["slots"]=new Arr(Timer(1,25,0));
        Require(Str(ReviewTimers(reviewGui,selected),"state")=="unavailable","bad time");
        upcoming["slots"]=new Arr();
        Require(Str(ReviewTimers(reviewGui,selected),"state")=="off","empty schedule");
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
