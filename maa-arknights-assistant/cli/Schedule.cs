// SPDX-License-Identifier: CC0-1.0
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace AASharp;

internal static partial class Cli
{
    static Obj Schedule(bool recentOnly=false)
    {
        static Obj Saved(string exe)
        {
            var local=new Obj {["platform"]="windows",["maa_dir"]=Path.GetDirectoryName(exe)};
            var recent=RecentSchedule(local,new Obj(),new Obj {["slots"]=new Arr()});
            return new Obj {["ok"]=true,["view"]="recent",["online"]=false,["recent"]=recent};
        }
        if (recentOnly && ReceiptHostOffline() && AppPath() is {} registered) return Saved(registered);
        Obj gui;
        try { gui=Connected(); }
        catch (TimeoutException) when (recentOnly && !InMaaHost && !DesktopOwner)
        {
            // The human CLI may read the registered local history without starting
            // an app. An unavailable host cannot prove a queue is still running.
            var exe=AppPath();
            if (exe==null) throw;
            return Saved(exe);
        }
        int pid=Int(gui,"pid");
        var raw=Rpc("schedule",new Obj {["pid"]=pid});
        Require(Int(raw,"pid")==pid && Str(raw,"profile")==Str(gui,"profile"),"读取定时计划时 MAA 实例或配置已变更，请重新核对");
        if (recentOnly)
            return new Obj {["ok"]=true,["view"]="recent",["online"]=true,["recent"]=RecentSchedule(gui,raw,raw)};
        string wake=Flag(raw,"wake_enabled") && raw["slots"] is Arr {Count:>0} slots
            ? ReadWakeTask(Str(raw,"task_name"),slots) : "off";
        var result=DescribeSchedule(raw,DateTime.Now,wake);
        try { result["recent"]=RecentSchedule(gui,raw,result); }
        catch (Exception ex) when (DiagnosticReadError(ex)) { result["recent"]=new Obj { ["tracking"]="unavailable" }; }
        if (Int(result,"enabled_count")==0) return result;
        Dictionary<string,Obj>? profiles=null;
        // Loading task data is optional. A missing profile, older bridge or
        // concurrent restart must not erase the timer and wake diagnostics.
        try
        {
            profiles=Flag(result,"custom_profile") ? ProfileInventory(gui) :
                new(StringComparer.Ordinal) { [Str(gui,"profile")]=gui };
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or JsonException)
        {
            result["warnings"]!.AsArray().Add(new Obj { ["code"]="PROFILE_SNAPSHOT_UNVERIFIED" });
        }
        AttachScheduledQueues(result,profiles);
        return result;
    }

    const string ClockFormat="yyyy-MM-dd'T'HH:mm";
    static Obj DescribeSchedule(Obj snapshot,DateTime local,string registration,TimeZoneInfo? zone=null)
    {
        var result=snapshot.DeepClone().AsObject();
        result.Remove("task_name");
        result.Remove("timer_observations");
        result.Remove("timer_tracking");
        result.Remove("timer_save_failed");
        var clients=result["timer_clients"] as Obj;
        result.Remove("timer_clients");
        var rows=result["slots"]!.AsArray();
        var warnings=new Arr();
        bool custom=Flag(result,"custom_profile"),force=Flag(result,"forced");
        var now=new DateTime(local.Year,local.Month,local.Day,local.Hour,local.Minute,0);
        string Stamp(DateTime value)=>value.ToString(ClockFormat,CultureInfo.InvariantCulture);
        zone??=TimeZoneInfo.Local;
        DateTime? last=null;
        if (DateTime.TryParseExact(Str(result,"last_timer_minute"),ClockFormat,CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var seen) && seen!=DateTime.MinValue) last=seen;
        else result.Remove("last_timer_minute");
        result["local_time"]=Stamp(now);
        result["wake_registration"]=registration;
        result["warnings"]=warnings;
        result["enabled_count"]=rows.Count;
        result["next"]=null;
        result.Remove("first_action");
        result["native_schedule"]=true;
        var timeline=new List<DailyTimeline.Slot>();
        var indexed=new Dictionary<int,Obj>();
        var order=new Arr();
        result["order"]=order;
        void Warn(string code,int slot=0,int other=0)
        {
            var item=new Obj { ["code"]=code };
            if (slot>0) item["slot"]=slot;
            if (other>0) item["other_slot"]=other;
            warnings.Add(item);
        }
        void ClockNote(Obj row,string action,DailyTimeline.ClockState state)
        {
            if (state==DailyTimeline.ClockState.Open) return;
            string value=state.ToString().ToLowerInvariant();
            row[action+"_clock"]=value;
            warnings.Add(new Obj { ["code"]="CLOCK_"+value.ToUpperInvariant(),["slot"]=Int(row,"slot"),["event"]=action });
        }
        if (rows.Count>0)
        {
            if (last>now) { result["clock_behind"]=true; Warn("CLOCK_ROLLBACK"); }
            if (!Flag(result,"auto_load")) Warn("AUTO_LOAD_UNVERIFIED");
            if (!Flag(result,"wake_enabled")) Warn("KEEP_MAA_OPEN");
            else if (registration is not ("verified" or "unchecked")) Warn("WAKE_"+registration.ToUpperInvariant());
            if (force) Warn("FORCE_CAN_INTERRUPT");
            if (Flag(result,"busy")) Warn(force?"BUSY_MAY_STOP":"BUSY_MAY_SKIP");
            if (Flag(result,"run_on_startup")) Warn("RUN_ON_STARTUP");
        }
        foreach (var row in rows.OfType<Obj>())
        {
            int slot=Int(row,"slot"), hour=Int(row,"hour",-1), minute=Int(row,"minute",-1);
            bool different=Flag(row,"different_config");
            row.Remove("different_config");
            row.Remove("hour");
            row.Remove("minute");
            if (hour is <0 or >23 || minute is <0 or >59 || slot<=0 || !indexed.TryAdd(slot,row))
            {
                Warn("INVALID_TIME",slot);
                continue;
            }
            timeline.Add(new(slot,new TimeOnly(hour,minute),custom ? Str(row,"profile") : null,
                Flag(row,"profile_exists"),!custom && different,!Flag(row,"temporary")));
        }
        var times=new Dictionary<DateTime,int>();
        // MAA v6.23.3 checks the slots in order and consumes one action per
        // minute. A switch from an earlier timer persists into later checks.
        var projected=DailyTimeline.Project(timeline,now,Str(result,"profile"),2,last,zone,out var firstAction);
        foreach (var item in projected)
        {
            int slot=item.Slot.Number;
            var row=indexed[slot];
            var start=item.StartAt;
            order.Add(slot);
            row["time"]=start.ToString("HH:mm",CultureInfo.InvariantCulture);
            row["start_at"]=Stamp(start);
            row["projected_profile"]=item.ActiveAtStart;
            ClockNote(row,"start",item.StartClock);
            if (start==now) row["current_minute"]=true;
            if (Flag(result,"wake_enabled"))
            {
                row["wake_at"]=Stamp(start.AddMinutes(-5));
                row["wake_time_passed"]=start.AddMinutes(-5)<now;
                // Windows handles wake independently of MAA's last callback.
                ClockNote(row,"wake",DailyTimeline.CheckClock(start.AddMinutes(-5),now,null,zone));
            }
            if (Flag(row,"temporary")) Warn("TEMPORARY_TIMER",slot);
            if (!Flag(row,"profile_exists")) Warn("PROFILE_MISSING",slot);
            if (custom && item.PrepareAt is { } change)
            {
                row["switch_at"]=Stamp(change);
                ClockNote(row,"switch",item.PrepareClock);
                if (item.MissedPreparation && DailyTimeline.CanMatch(item.StartClock))
                    Warn(force?"SWITCH_MISSED_SKIP":"SWITCH_MISSED_CHECK_PROFILE",slot);
            }
            if (!DailyTimeline.CanMatch(item.StartClock))
            {
                // Retain the configured slot, but do not label it as an upcoming
                // start, a collision winner, or an observed run.
                row["projection"]="clock_blocked";
                continue;
            }
            if (!times.TryAdd(start,slot))
            {
                row["shadowed_by"]=times[start];
                Warn("DUPLICATE_TIME",slot,times[start]);
            }
            if (item.CompetingStart is int other) Warn("PROFILE_TIME_COLLISION",slot,other);
            if (item.PreparationPreemptedBy is int first) row["switch_preempted_by"]=first;
            if (item.StartPreemptedBy is int earlier)
            {
                row["start_preempted_by"]=earlier;
                if (row["shadowed_by"]==null) Warn("START_PREEMPTED",slot,earlier);
            }
            else if (item.Mismatch)
            {
                row["profile_mismatch"]=true;
                Warn(force ? "PROFILE_MISMATCH_SKIP" : "PROFILE_MISMATCH_RISK",slot);
            }
            row["projection"]=item.StartPreemptedBy!=null ? "preempted" :
                item.Mismatch ? (force ? "skip" : "check_profile") : "scheduled";
            if (Str(row,"projection") is "scheduled" or "check_profile")
            {
                ProjectTimerClock(row,start,zone,Str(clients,item.ActiveAtStart));
                if (row["reset_window"]!=null) Warn("GAME_RESET_WINDOW",slot);
            }
            result["next"] ??= row.DeepClone();
        }
        if (firstAction is { } pending)
        {
            var first=new Obj { ["slot"]=pending.Slot.Number,["at"]=Stamp(pending.At),
                ["start_at"]=Stamp(pending.StartAt),["action"]=pending.Prepare ? "switch_profile" : "start",
                ["profile_relation"]=custom ? "profile" : "active" };
            if (custom)
            {
                first["profile"]=pending.Slot.Target;
                first["profile_exists"]=pending.Slot.Available;
            }
            if (pending.Clock==DailyTimeline.ClockState.Ambiguous) first["ambiguous"]=true;
            // An upcoming switch can belong to tomorrow's occurrence. Its
            // trigger time alone says nothing about today's projected start.
            var row=indexed[pending.Slot.Number];
            if (Str(row,"start_at")==Stamp(pending.StartAt) && row["reset_window"] is Obj risk)
                first["reset_window"]=risk.DeepClone();
            result["first_action"]=first;
        }
        return result;
    }

    // Inspect only MAA's own scheduled wake task. No enumeration, registration,
    // task execution, elevation, or shell commands. Never return the raw XML.
    static string ReadWakeTask(string name,Arr slots)
    {
        if (!Regex.IsMatch(name,@"\AMaaWakeup_[a-zA-Z0-9_-]{1,128}\z")) return "unverified";
        var objects=new Stack<object>();
        try
        {
            object Own(object o) { objects.Push(o); return o; }
            object? Method(object obj,string member,params object[] args)=>obj.GetType().InvokeMember(member,
                BindingFlags.InvokeMethod|BindingFlags.OptionalParamBinding,null,obj,args);
            var service=Own(Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!);
            Method(service,"Connect");
            var folder=Own(Method(service,"GetFolder",@"\")!);
            var task=Own(Method(folder,"GetTask",name)!);
            object? Get(string member)=>task.GetType().InvokeMember(member,BindingFlags.GetProperty,null,task,null);
            if (Get("Enabled") is false) return "disabled";
            return Get("Xml") is string xml ? MatchWakeTask(xml,PrivateMaaExe,slots) : "unverified";
        }
        catch(Exception error)
        {
            return error.GetBaseException().HResult switch {
                unchecked((int)0x80070002) or unchecked((int)0x80070003)=>"missing",
                unchecked((int)0x80070005)=>"access_denied", _=>"unverified" };
        }
        finally { while (objects.TryPop(out var value)) if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
    }

    static string MatchWakeTask(string xml,string exe,Arr slots)
    {
        using var input=new StringReader(xml);
        using var reader=XmlReader.Create(input,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=256*1024 });
        var root=XElement.Load(reader);
        XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
        var settings=root.Element(ns+"Settings");
        var actions=root.Element(ns+"Actions")?.Elements().ToArray();
        var triggers=root.Element(ns+"Triggers")?.Elements().ToArray();
        bool Same(string? value,string? target)=>string.Equals(value,target,StringComparison.OrdinalIgnoreCase);
        if (settings?.Element(ns+"Enabled")?.Value=="false") return "disabled";
        if (settings?.Element(ns+"WakeToRun")?.Value!="true" || actions?.Length!=1 || actions[0].Name!=ns+"Exec"
            || !Same(actions[0].Element(ns+"Command")?.Value,exe)
            || !Same(actions[0].Element(ns+"WorkingDirectory")?.Value,Path.GetDirectoryName(exe))
            || actions[0].Element(ns+"Arguments")?.Value!="--skip-startup-auto-run --keep-awake 10"
            || triggers?.Length!=slots.Count) return "mismatch";
        var expected=slots.OfType<Obj>().Select(s=>(Int(s,"hour")*60+Int(s,"minute")+1435)%1440).ToList();
        foreach (var trigger in triggers)
        {
            if (trigger.Name!=ns+"CalendarTrigger" || trigger.Element(ns+"Enabled")?.Value=="false"
                || trigger.Element(ns+"ScheduleByDay")?.Element(ns+"DaysInterval")?.Value!="1"
                || !DateTime.TryParseExact(trigger.Element(ns+"StartBoundary")?.Value,"yyyy-MM-dd'T'HH:mm:ss",
                    CultureInfo.InvariantCulture,DateTimeStyles.None,out var start)
                || !expected.Remove(start.Hour*60+start.Minute)) return "mismatch";
        }
        return expected.Count==0 ? "verified" : "mismatch";
    }
}
