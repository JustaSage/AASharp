// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // A native timer uses the stored MAA queue, including its actual wake-up
    // selection and post actions. Do not apply AA# overrides or simulate consent.
    static Obj ScheduledQueue(Obj snapshot)
    {
        var tasks=new Arr();
        var combat=new Arr();
        var effects=new HashSet<string>();
        var uses=new HashSet<string>();
        var notes=new HashSet<string>();
        string login="current";
        int wakes=0;
        foreach (var task in TaskRows(snapshot))
        {
            if (OneTimeTask(task)) notes.Add("TEMPORARY_TASK");
            if (!Flag(task,"enabled")) continue;
            var fields=task["settings"]!.AsObject();
            string kind=Str(task,"type");
            tasks.Add(kind);
            switch (kind)
            {
                case "Fight": combat.Add(QueueReview.Combat(fields)); break;
                case "StartUp":
                    if (++wakes>1) login="check";
                    else if (Flag(fields,"AccountSwitchEnabled"))
                        login=ValidLogin(Str(fields,"AccountName")) ? "configured" : "check";
                    break;
                case "Custom": notes.Add("CUSTOM_TASK"); break;
            }
            try { uses.UnionWith(QueueReview.Permissions(kind,fields)); }
            catch (QueueReview.DepotUnavailableException) { notes.Add("DEPOT_UNVERIFIED"); }
            effects.UnionWith(QueueReview.Effects(kind,fields));
        }
        if (tasks.Count==0) notes.Add("EMPTY_QUEUE");
        return new Obj {
            ["tasks"]=tasks, ["combat"]=combat, ["account_mode"]=login,
            ["uses"]=SortedSetArray(uses), ["effects"]=SortedSetArray(effects),
            ["hazards"]=snapshot["hazards"]?.DeepClone() ?? new Arr(), ["notes"]=SortedSetArray(notes)
        };
    }

    static void AttachScheduledQueues(Obj schedule,IReadOnlyDictionary<string,Obj>? profiles)
    {
        var cache=new Dictionary<string,Obj>(StringComparer.Ordinal);
        Obj? Lookup(string name)
        {
            if (profiles==null || !profiles.TryGetValue(name,out var snapshot)) return null;
            if (snapshot["tasks"] is not Arr tasks || tasks.Any(t=>t is not Obj || t["settings"] is not Obj))
                return null;
            if (!cache.TryGetValue(name,out var value)) cache[name]=value=ScheduledQueue(snapshot);
            return value.DeepClone().AsObject();
        }
        foreach (var row in schedule["slots"]!.AsArray().OfType<Obj>())
        {
            if (row["start_at"]==null) continue;
            int position=Int(row,"slot");
            if (Flag(row,"profile_exists"))
            {
                row["queue"]=Lookup(Str(row,"profile"));
                if (row["queue"]==null)
                    schedule["warnings"]!.AsArray().Add(new Obj { ["code"]="QUEUE_UNAVAILABLE", ["slot"]=position });
            }
            // A non-forced native start can use a different active profile
            // when its pre-switch was missed or displaced. Show both queues.
            if (Str(row,"projection")=="check_profile")
                row["projected_queue"]=Lookup(Str(row,"projected_profile"));
            if (Int(schedule["next"],"slot")==position) schedule["next"]=row.DeepClone();
        }
    }

    static string ScheduleText(Obj plan,bool zh)
    {
        if (Str(plan,"view")=="recent" && plan["recent"] is Obj recent)
            return (Flag(plan,"online",true)?"":zh?"MAA 未连接，仅读取已保存的记录。\n":"MAA is offline. Showing saved records only.\n")+
                RecentTimersText(recent,zh);
        string forecast=ForecastText(plan,zh);
        return !zh && plan["recent"]!=null ? forecast+"\nCheck the past 24 hours with aa# schedule --recent." : forecast;
    }

    static string ForecastText(Obj plan,bool zh)
    {
        if (plan["next"]==null && plan["order"] is not Arr {Count:>0})
            return Int(plan,"enabled_count")>0
                ? (zh?"没有有效的定时时间，请在 MAA 中核对。":"No valid timer times. Check MAA settings.")
                : (zh?"没有启用定时任务。":"No enabled MAA timers. Set one in MAA Settings.");
        var lines=new List<string> {
            zh?"未来 24 小时 · MAA 原生定时，按本机时间显示":"Next 24 hours · native MAA timers · local time",
            zh?"假设任务按时完成。AA# 的临时保护和授权不会改变这些定时。":
                "Assumes tasks finish on time. AA# overrides and approvals do not apply to these timers."
        };
        if (Flag(plan,"clock_behind"))
        {
            string stamp=Str(plan,"last_timer_minute").Replace('T',' ');
            lines.Add(zh?$"本机时间已回拨。当前 MAA 进程要等到 {stamp} 之后才会检查新的定时。":
                $"The clock moved back. This MAA process will check timers again after {stamp}.");
        }
        string ClockLabel(JsonNode? state)=>state?.GetValue<string>() switch {
            "visited"=>zh?"（本分钟已到，请查看过去 24 小时）":" (minute already seen, check recent activity)",
            "behind"=>zh?"（时钟回拨，当前进程不会再次匹配）":" (clock moved back, no second check in this process)",
            "missing"=>zh?"（本地时钟会跳过这个时间）":" (this local time does not exist)",
            "ambiguous"=>zh?"（本地时间会重复，请核对执行记录）":" (local time repeats, check activity)",
            _=>""
        };
        string When(JsonNode? time)
        {
            string stamp=time!.GetValue<string>();
            string day=stamp[..10]==Str(plan,"local_time")[..10] ? (zh?"今天":"Today") :
                string.CompareOrdinal(stamp,Str(plan,"local_time"))<0 ? (zh?"昨天":"Yesterday") : (zh?"明天":"Tomorrow");
            return day+" "+stamp[11..];
        }
        string Join(JsonNode? list)=>string.Join(zh?"、":", ",ReviewValues(list).Select(v=>ReviewLabel(v,zh)));
        void PrintQueue(Obj queue)
        {
            var chain=string.Join(zh?" → ":" > ",ReviewValues(queue["tasks"]).Select(v=>ReviewLabel(v,zh)));
            if (chain.Length>0)
            {
                chain+=Str(queue,"account_mode") switch {
                    "configured"=>zh?" · 按配置切号":" · configured login",
                    "check"=>zh?" · 请核对唤醒登录名":" · check the Wake up login",
                    _=>zh?" · 沿用当前号":" · current login"
                };
                lines.Add("   "+chain);
            }
            foreach (var f in queue["combat"]!.AsArray().OfType<Obj>()) lines.Add("   "+CombatText(f,zh));
            if (queue["uses"] is Arr {Count:>0})
                lines.Add("   "+(zh?"可能使用 · ":"May use · ")+Join(queue["uses"]));
            if (queue["effects"] is Arr {Count:>0})
                lines.Add("   "+(zh?"留意 · ":"Check · ")+Join(queue["effects"]));
            if (queue["hazards"] is Arr {Count:>0})
                lines.Add("   "+(zh?"脚本或结束动作 · ":"Scripts or post actions · ")+Join(queue["hazards"]));
            foreach (var note in ReviewValues(queue["notes"]))
                lines.Add("   "+(note switch {
                    "EMPTY_QUEUE"=>zh?"没有勾选任务":"No tasks selected",
                    "CUSTOM_TASK"=>zh?"包含自定义任务，请自行检查消耗":"Check custom task costs manually",
                    "TEMPORARY_TASK"=>zh?"含临时勾选，重启后可能变化":"Temporary selections may change after restart",
                    _=>ReviewIssue(note,zh)
                }));
        }
        foreach (var row in plan["slots"]!.AsArray().OfType<Obj>().Where(r=>r["start_at"]!=null)
            .OrderBy(r=>Str(r,"start_at"),StringComparer.Ordinal).ThenBy(r=>Int(r,"slot")))
        {
            string name=VisibleLabel(Str(row,"profile"));
            string heading=$"{When(row["start_at"])}  ·  #{Int(row,"slot")}  {name}";
            heading+=ClockLabel(row["start_clock"]);
            if (row["game_day"] is Obj day)
            {
                string date=Str(day,"game_date"),client=Str(day,"reference_client"),server=Str(day,"server_start")[11..];
                heading+=zh ? $"  ·  {client} {server}，游戏日 {date}" : $"  ·  {client} {server}, game day {date}";
            }
            if (Flag(row,"current_minute") && row["start_clock"]==null)
                heading+=zh?"  本分钟，请核对执行状态":"  Due now, check status";
            if (Flag(row,"temporary")) heading+=zh?"  临时定时":"  Temporary";
            lines.Add(heading);
            var events=new List<string>();
            if (row["wake_at"]!=null)
                events.Add((zh?"唤醒 ":"Wake ")+When(row["wake_at"])+ClockLabel(row["wake_clock"])+
                    (Flag(row,"wake_time_passed")?(zh?"（时间已过）":" (past)"):""));
            if (row["switch_at"]!=null)
                events.Add((zh?"切换配置 ":"Switch ")+When(row["switch_at"])+ClockLabel(row["switch_clock"]));
            if (events.Count!=0) lines.Add("   "+string.Join(" · ",events));
            if (row["reset_window"] is Obj risk) lines.Add("   "+ResetAdvice(risk,zh));
            if (Str(row,"projection")=="clock_blocked") continue;
            if (!Flag(row,"profile_exists")) lines.Add(zh?"   配置不存在":"   Profile missing");
            if (row["switch_preempted_by"]!=null)
                lines.Add(zh?$"   #{Int(row,"switch_preempted_by")} 先匹配，可能来不及切配置":
                    $"   #{Int(row,"switch_preempted_by")} takes priority over the profile change");
            if (row["start_preempted_by"]!=null)
            {
                lines.Add(zh?$"   同分钟 #{Int(row,"start_preempted_by")} 先匹配，本项可能跳过":
                    $"   #{Int(row,"start_preempted_by")} takes priority this minute. This start may be skipped.");
                continue;
            }
            if (Flag(row,"profile_mismatch"))
            {
                string actual=VisibleLabel(Str(row,"projected_profile"));
                if (Flag(plan,"forced"))
                {
                    lines.Add(zh?$"   预计活动配置为「{actual}」，强制定时可能跳过":
                        $"   Expected active profile {actual} differs. Forced start may skip this timer.");
                    continue;
                }
                lines.Add(zh?$"   配置可能不符，届时可能改跑「{actual}」的队列":
                    $"   Profile mismatch. The active queue for {actual} may run instead.");
                if (row["projected_queue"] is Obj fallback) PrintQueue(fallback);
                else lines.Add(zh?"   无法核对届时的队列":"   Could not verify the active queue");
            }
            else if (row["queue"] is Obj queue) PrintQueue(queue);
            else lines.Add(zh?"   无法核对任务，仍保留定时信息":"   Queue unavailable. Timer information only.");
        }
        if (!Flag(plan,"wake_enabled"))
            lines.Add(zh?"未开启定时唤醒，请保持 MAA 运行。":"Keep MAA running. Scheduled wake is off.");
        else
            lines.Add(Str(plan,"wake_registration")=="verified"
                ? (zh?"已核对 Windows 唤醒登记，实际唤醒还取决于系统设置。":"Windows wake task verified. Power settings still apply.")
                : (zh?"未核实 Windows 唤醒登记，请保持 MAA 运行并检查设置。":"Windows wake is not verified. Keep MAA open and check settings."));
        if (Flag(plan,"forced"))
            lines.Add(zh?"强制定时可能停止正在执行的任务。":"Forced start can stop a running task.");
        else if (Flag(plan,"busy"))
            lines.Add(zh?"MAA 正忙，普通定时可能跳过。":"MAA is busy. A timer may be skipped.");
        if (Flag(plan,"run_on_startup"))
            lines.Add(zh?"直接打开 MAA 还可能触发启动任务。":"Opening MAA directly can also start tasks.");
        if (!Flag(plan,"auto_load"))
            lines.Add(zh?"尚未核实 AA# 自动加载。":"AA# auto-load has not been verified.");
        foreach (var warning in plan["warnings"]!.AsArray())
        {
            int slot=Int(warning,"slot");
            switch (Str(warning,"code"))
            {
                case "INVALID_TIME": lines.Add(zh?$"#{slot} 时间无效。":$"Invalid time for #{slot}."); break;
                case "SWITCH_MISSED_CHECK_PROFILE": case "SWITCH_MISSED_SKIP":
                    lines.Add(zh?$"#{slot} 切换时间已过，请核对当前配置。":
                        $"The switch time for #{slot} has passed. Check the current profile."); break;
            }
        }
        return string.Join(Environment.NewLine,lines);
    }
}
