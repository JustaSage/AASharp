// SPDX-License-Identifier: CC0-1.0
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace AASharp;

internal static partial class Cli
{
    static Obj Schedule()
    {
        int pid=Int(Connected(),"pid");
        var raw=Rpc("schedule",new Obj {["pid"]=pid});
        Require(Int(raw,"pid")==pid,"读取定时计划时 MAA 已重启，请重新核对");
        string wake=Flag(raw,"wake_enabled") && raw["slots"] is Arr {Count:>0} slots
            ? ReadWakeTask(Str(raw,"task_name"),slots) : "off";
        return DescribeSchedule(raw,DateTime.Now,wake);
    }

    const string ClockFormat="yyyy-MM-dd'T'HH:mm";
    static Obj DescribeSchedule(Obj snapshot,DateTime local,string registration)
    {
        var result=snapshot.DeepClone().AsObject();
        result.Remove("task_name");
        var rows=result["slots"]!.AsArray();
        var warnings=new Arr();
        bool custom=Flag(result,"custom_profile"),force=Flag(result,"forced");
        var now=new DateTime(local.Year,local.Month,local.Day,local.Hour,local.Minute,0);
        string Stamp(DateTime value)=>value.ToString(ClockFormat,CultureInfo.InvariantCulture);
        result["local_time"]=Stamp(now);
        result["wake_registration"]=registration;
        result["warnings"]=warnings;
        result["enabled_count"]=rows.Count;
        result["next"]=null;
        DateTime earliest=DateTime.MaxValue;
        var times=new Dictionary<int,int>();
        void Warn(string code,int slot=0,int other=0)
        {
            var item=new Obj { ["code"]=code };
            if (slot>0) item["slot"]=slot;
            if (other>0) item["other_slot"]=other;
            warnings.Add(item);
        }
        if (rows.Count>0)
        {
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
            if (hour is <0 or >23 || minute is <0 or >59) { Warn("INVALID_TIME",slot); continue; }
            int key=hour*60+minute;
            DateTime start=now.Date.AddMinutes(key);
            if (start<now) start=start.AddDays(1);
            row["time"]=start.ToString("HH:mm",CultureInfo.InvariantCulture);
            row["start_at"]=Stamp(start);
            if (start==now) row["current_minute"]=true;
            if (Flag(result,"wake_enabled"))
            {
                row["wake_at"]=Stamp(start.AddMinutes(-5));
                row["wake_time_passed"]=start.AddMinutes(-5)<now;
            }
            if (Flag(row,"temporary")) Warn("TEMPORARY_TIMER",slot);
            if (!Flag(row,"profile_exists")) Warn("PROFILE_MISSING",slot);
            if (custom && Flag(row,"different_config"))
            {
                row["switch_at"]=Stamp(start.AddMinutes(-2));
                if (start.AddMinutes(-2)<now) Warn(force?"SWITCH_MISSED_SKIP":"SWITCH_MISSED_CHECK_PROFILE",slot);
            }
            if (!times.TryAdd(key,slot))
            {
                row["shadowed_by"]=times[key];
                Warn("DUPLICATE_TIME",slot,times[key]);
            }
            if (start<earliest)
            {
                earliest=start;
                result["next"]=row.DeepClone();
            }
        }
        // Upstream CheckTimers stops at the first match, including its
        // two-minute pre-switch check. This collision depends on the live profile.
        foreach (var row in rows.OfType<Obj>())
        {
            int slot=Int(row,"slot");
            if (row["time"]!=null && Flag(row,"different_config") &&
                times.TryGetValue((Int(row,"hour")*60+Int(row,"minute")+1438)%1440,out int other))
                Warn("PROFILE_TIME_COLLISION",slot,other);
            row.Remove("different_config");
            row.Remove("hour");
            row.Remove("minute");
        }
        if (result["next"] is Obj next)
            result["next"]=rows.OfType<Obj>().First(x=>Int(x,"slot")==Int(next,"slot")).DeepClone();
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
