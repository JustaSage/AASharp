// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections;
using System.Reflection;

internal static partial class Gui
{
    internal static bool HasNativeTask => !Idle || Get(State,"Idle") is not true || busy;

    // UI thread only. Read the live model, including half-checked timers.
    // Never instantiate a settings screen, register a trigger, or edit a Profile.
    internal static Obj ReadTimers()
    {
        var timers=Get(Get(Factory,"Root"),"Timers");
        var items=((IEnumerable)Get(timers,"List")).Cast<object>().Take(8).ToArray();
        bool custom=(bool)Get(timers,"CustomConfig");
        var slots=new Arr();
        for (int i=0;i<items.Length;i++)
        {
            var timer=items[i];
            if (Optional(timer,"IsEnabled") is false) continue;
            string target=Optional(timer,"Config") as string ?? "";
            slots.Add(new Obj {
                ["slot"]=i+1,["temporary"]=Optional(timer,"IsEnabled")==null,
                ["hour"]=(int)Get(timer,"Hour"),["minute"]=(int)Get(timer,"Minute"),
                ["profile"]=custom ? target : ActiveProfile,
                ["profile_exists"]=!custom || (target.Length>0 && HasProfile(target)),
                ["different_config"]=target!=ActiveProfile
            });
        }
        string? taskName=Assembly.GetEntryAssembly()?.GetType("MaaWpfGui.Utilities.ScheduledWakeUp")?
            .GetField("_taskName",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null) as string;
        return new Obj {
            ["ok"]=true,["pid"]=Environment.ProcessId,["profile"]=ActiveProfile,["busy"]=HasNativeTask,
            ["custom_profile"]=custom,["forced"]=(bool)Get(timers,"ForceScheduledStart"),
            ["wake_enabled"]=(bool)Get(timers,"ScheduledWakeUp"),["task_name"]=taskName,
            ["run_on_startup"]=(bool)Get(Startup,"RunDirectly"),
            ["skip_startup_run"]=Environment.GetCommandLineArgs().Contains("--skip-startup-auto-run",StringComparer.OrdinalIgnoreCase),
            ["auto_load"]=StartupHook.Managed,["slots"]=slots
        };
    }
}
