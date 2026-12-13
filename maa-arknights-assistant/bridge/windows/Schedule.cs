// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

internal static partial class Gui
{
    internal static bool HasNativeTask => !Idle || Get(State,"Idle") is not true || busy;

    // UI thread only. Read the live model, including half-checked timers.
    // Never instantiate a settings screen, register a trigger, or edit a Profile.
    internal static Obj ReadTimers(bool includeHistory=false)
    {
        var timers=Get(Get(Factory,"Root"),"Timers");
        var items=((IEnumerable)Get(timers,"List")).Cast<object>().Take(8).ToArray();
        bool custom=(bool)Get(timers,"CustomConfig");
        string active=ActiveProfile;
        var slots=new Arr();
        for (int i=0;i<items.Length;i++)
        {
            var timer=items[i];
            if (Optional(timer,"IsEnabled") is false) continue;
            string target=Optional(timer,"Config") as string ?? "";
            slots.Add(new Obj {
                ["slot"]=i+1,["temporary"]=Optional(timer,"IsEnabled")==null,
                ["hour"]=(int)Get(timer,"Hour"),["minute"]=(int)Get(timer,"Minute"),
                ["profile"]=custom ? target : active,
                ["profile_exists"]=!custom || (target.Length>0 && HasProfile(target)),
                ["different_config"]=target!=active
            });
        }
        string? taskName=Assembly.GetEntryAssembly()?.GetType("MaaWpfGui.Utilities.ScheduledWakeUp")?
            .GetField("_taskName",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null) as string;
        var result=new Obj {
            ["ok"]=true,["pid"]=Environment.ProcessId,["profile"]=active,["busy"]=HasNativeTask,
            ["custom_profile"]=custom,["forced"]=(bool)Get(timers,"ForceScheduledStart"),
            ["wake_enabled"]=(bool)Get(timers,"ScheduledWakeUp"),["task_name"]=taskName,
            ["run_on_startup"]=(bool)Get(Startup,"RunDirectly"),
            ["skip_startup_run"]=Environment.GetCommandLineArgs().Contains("--skip-startup-auto-run",StringComparer.OrdinalIgnoreCase),
            ["auto_load"]=StartupHook.Managed,["slots"]=slots
        };
        if (slots.Count!=0)
        {
            // Resolve clocks in this dispatcher turn. No queue, login name
            // or unrelated profile needs to be read to show a reset warning.
            var clients=new Obj();
            foreach (var name in slots.OfType<Obj>().Where(s=>s["profile_exists"]!.GetValue<bool>())
                .Select(s=>s["profile"]!.GetValue<string>()).Prepend(active).Distinct(StringComparer.Ordinal))
            {
                try
                {
                    if (name==active) clients[name]=Client;
                    else
                    {
                        var configs=Get(Get(Factory,"Root"),"Configurations");
                        var config=Property(configs,"Item").GetValue(configs,[name])!;
                        clients[name]=ClientCode(Get(Get(config,"Gui"),"RuntimeSettings"));
                    }
                }
                catch { /* Leave an unknown clock out of the forecast. */ }
            }
            result["timer_clients"]=clients;
        }
        // The timer callback records this local minute before attempting any
        // action. It only limits the forecast for this process, never history.
        try
        {
            var queue=Queue;
            var last=queue.GetType().GetField("_lastTimerElapsed",BindingFlags.NonPublic|BindingFlags.Instance);
            if (last?.FieldType==typeof(DateTime) && last.GetValue(queue) is DateTime seen && seen!=DateTime.MinValue)
                result["last_timer_minute"]=seen.ToString("yyyy-MM-dd'T'HH:mm",System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { /* Optional field. Preserve the configured times on older hosts. */ }
        if (includeHistory)
        {
            result["timer_tracking"]=ObserveTimersWhenReady();
            result["timer_save_failed"]=AASharp.Cli.TimerSaveFailed;
            result["timer_observations"]=AASharp.Cli.TimerObservations();
        }
        return result;
    }

    // MAA 6.23.3 uses the same RunOwner for a timer, a manual start, startup
    // and AA# jobs. Bind the actual async methods, not a clock time or a log line.
    // Only the method identities are compared. Never retain frames or arguments.
    sealed record TimerMethods(Type Timer,Type Queue);
    static volatile TimerMethods? timerMethods;
    internal static bool ObserveTimersWhenReady()
    {
        if (!AASharp.Cli.ObserveNativeTimers) return false;
        try
        {
            if (!WatchNativeRuns()) return false;
            if (timerMethods!=null) return true;
            var type=Queue.GetType();
            var timer=type.GetMethod("HandleScheduledStart",BindingFlags.NonPublic|BindingFlags.Instance,[typeof(int)]);
            var start=type.GetMethods().SingleOrDefault(m=>m.Name=="LinkStartWithTasks" && m.GetParameters().Length==1);
            var timerType=timer?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
            var queueType=start?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
            if (timerType==null || queueType==null) return false;
            timerMethods=new(timerType,queueType);
            return true;
        }
        catch { return false; } // optional observer, some hosts initialize the queue late
    }

    static bool CalledByTimer()
    {
        if (timerMethods is not {} methods) return false;
        bool queue=false;
        foreach (var frame in new StackTrace(false).GetFrames())
        {
            var method=frame.GetMethod();
            if (method?.Name!="MoveNext") continue;
            if (method.DeclaringType==methods.Queue)
            {
                if (queue) return false;
                queue=true;
            }
            if (method.DeclaringType==methods.Timer) return queue;
        }
        return false;
    }

    sealed class TimerObservation
    {
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal readonly long Start=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        internal readonly string Profile=ActiveProfile;
        internal bool Stopped;
        internal object[]? Rows;
        internal object[]? ItemsAtStart;
        internal bool[]? EnabledAtStart;
        internal void Capture()
        {
            var items=Items(Current);
            var rows=ViewRows();
            if (items.Length is 0 or >64 || items.Length!=rows.Length ||
                rows.Any(r=>Get(r,"StatusDisplay").ToString()!="Idle")) return;
            var selected=items.Select(Enabled).ToArray();
            if (!selected.Any(b=>b)) return;
            ItemsAtStart=items;
            Rows=rows;
            EnabledAtStart=selected;
        }
        static object[] ViewRows()=>((IEnumerable)Get(Queue,"TaskItemViewModels")).Cast<object>().ToArray();

        internal string Result(out string[] completed)
        {
            completed=[];
            if (Stopped) return "stopped";
            if (Rows==null || ItemsAtStart==null || EnabledAtStart==null || ActiveProfile!=Profile ||
                !Rows.SequenceEqual(ViewRows(),ReferenceEqualityComparer.Instance) ||
                !ItemsAtStart.SequenceEqual(Items(Current),ReferenceEqualityComparer.Instance)) return "unverified";
            var statuses=Rows.Select(r=>Get(r,"StatusDisplay").ToString()).ToArray();
            if (statuses.Contains("Error")) return "failed";
            for (int i=0;i<statuses.Length;i++)
                if (statuses[i]!=(EnabledAtStart[i]?"Completed":"Skipped")) return "unverified";
            completed=ItemsAtStart.Where((_,i)=>EnabledAtStart[i]).Select(Kind).Distinct().ToArray();
            return "completed";
        }
    }

    static readonly object timerGate=new();
    static TimerObservation? currentTimer;
    static void ObserveScheduledQueue(object previous,object current)
    {
        if (!AASharp.Cli.ObserveNativeTimers) return;
        // A failed optional observation must never disable the revision guard
        // or throw into MAA's state change event.
        lock (timerGate)
        {
            try
            {
                static bool IsQueue(object state)=>Get(state,"Idle") is false && Get(state,"Owner").ToString()=="TaskQueue";
                bool running=IsQueue(current);
                if (currentTimer is {} live)
                {
                    var stopping=current.GetType().GetProperty("Stopping");
                    if (stopping?.GetValue(current) is true || stopping?.GetValue(previous) is true) live.Stopped=true;
                    if (running) return;
                    currentTimer=null;
                    string state="unverified";
                    string[] tasks=[];
                    try
                    {
                        if (stopping?.PropertyType==typeof(bool) && Get(current,"Idle") is true && IsQueue(previous))
                            state=live.Result(out tasks);
                    }
                    catch { /* A configuration was reloaded during execution. */ }
                    AASharp.Cli.RecordNativeTimer(live.Id,live.Start,live.Profile,state,tasks);
                }
                if (!running || IsQueue(previous)) return;
                if (timerMethods==null && !ObserveTimersWhenReady()) return;
                if (!CalledByTimer()) return;
                var run=new TimerObservation();
                currentTimer=run;
                AASharp.Cli.RecordNativeTimer(run.Id,run.Start,run.Profile,"running",[]);
                run.Capture();
            }
            catch { /* Missing members leave the result unverified. */ }
        }
    }
}
