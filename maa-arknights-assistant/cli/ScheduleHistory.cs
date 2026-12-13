// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // The managed WPF host owns windows.lock. Queue callbacks update a small
    // snapshot immediately and serialize disk writes away from the dispatcher.
    internal static bool ObserveNativeTimers=>InMaaHost;
    static string TimerFile=>Path.Combine(Dir,"timer-history-v1.json");
    sealed record TimerRun(string Id,long Start,long? End,string Result,string ProfileKey,string[] Tasks);
    static readonly object TimerLock=new();
    static readonly List<TimerRun> SessionTimers=[];
    static long timerRevision;
    static Task timerWrite=Task.CompletedTask;
    static volatile bool timerSaveFailed;
    internal static bool TimerSaveFailed=>timerSaveFailed;

    static bool TimerTask(string name)=>Tasks.Contains(name) ||
        name is "DepotMaintain" or "OperProgress" or "SwitchTheme" or "UserDataUpdate";

    internal static void RecordNativeTimer(string id,long start,string profile,string state,string[] tasks)
    {
        if (!InMaaHost) return;
        var entry=new TimerRun(id,start,state=="running"?null:DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            state, DiagnosticHash(profile),tasks.All(TimerTask)?tasks:[]);
        lock (TimerLock)
        {
            SessionTimers.RemoveAll(r=>r.Id==id);
            SessionTimers.Insert(0,entry);
            Interlocked.Increment(ref timerRevision);
            if (SessionTimers.Count>32) SessionTimers.RemoveAt(32);
            var snapshot=SessionTimers.ToArray();
            timerWrite=timerWrite.ContinueWith(_=>SaveTimerRuns(snapshot),CancellationToken.None,
                TaskContinuationOptions.None,TaskScheduler.Default);
        }
    }

    internal static Arr TimerObservations()
    {
        lock (TimerLock) return JsonSerializer.SerializeToNode(SessionTimers)!.AsArray();
    }

    static IEnumerable<TimerRun> CheckedTimers(Arr? records)
    {
        if (records==null) yield break;
        foreach (var item in records.Take(32).OfType<Obj>())
        {
            TimerRun? r;
            try { r=item.Deserialize<TimerRun>(); }
            catch (JsonException) { continue; }
            if (r==null || !RunId(r.Id??"") || !Regex.IsMatch(r.ProfileKey??"",@"\A[0-9a-f]{64}\z") ||
                r.Result is not ("running" or "completed" or "unverified" or "stopped" or "failed") ||
                r.Tasks is not {Length:<=64} || !r.Tasks.All(TimerTask) ||
                r.Result!="completed" && r.Tasks.Length>0 || r.Result=="running" && r.End!=null ||
                r.Result is not ("running" or "unverified") && r.End==null) continue;
            yield return r;
        }
    }

    static IEnumerable<TimerRun> PreviousTimers()=>PreviousTimers(out _);
    static IEnumerable<TimerRun> PreviousTimers(out bool limited)
    {
        limited=false;
        Require(IsRegularLocal(TimerFile),"定时记录路径异常");
        var data=ReadObject(TimerFile,128*1024);
        if (data==null) return [];
        Require(Int(data,"schema")==1 && data["runs"] is Arr {Count:<=32},"定时记录格式不兼容");
        var raw=data["runs"]!.AsArray();
        var valid=CheckedTimers(raw).ToArray();
        // Compare only versions inside a single saved snapshot. A live callback
        // can still supersede an older snapshot during an asynchronous save.
        var saved=ReceiptBook.ConsistentBy(valid,r=>r.Id,(a,b)=>
            a.Start==b.Start && a.End==b.End && a.Result==b.Result && a.ProfileKey==b.ProfileKey &&
            a.Tasks.SequenceEqual(b.Tasks,StringComparer.Ordinal),out bool conflict);
        limited=conflict || valid.Length!=raw.Count;
        return saved.Select(r=>r.End==null ? r with {Result="unverified"} : r);
    }

    static IEnumerable<TimerRun> RecentTimers(IEnumerable<TimerRun> entries,DateTimeOffset now)
    {
        long until=now.ToUnixTimeMilliseconds(),from=until-86_400_000;
        return entries.DistinctBy(r=>r.Id).Where(r=>r.Start>0 && r.Start<=until &&
            (r.End==null || r.End>=r.Start && r.End<=until) && (r.End??r.Start)>=from)
            .OrderByDescending(r=>r.Start).Take(32);
    }

    static TimerRun[] ReviewTimerWindow(DateTimeOffset now,out bool limited)
    {
        var records=CheckedTimers(TimerObservations()).ToList();
        limited=TimerSaveFailed;
        try
        {
            records.AddRange(PreviousTimers(out bool gaps));
            limited|=gaps;
        }
        catch (Exception ex) when (DiagnosticReadError(ex)) { limited=true; }
        var until=now.ToUnixTimeMilliseconds();
        limited|=records.Any(r=>r.Start<=0 || r.Start>until || r.End<r.Start || r.End>until);
        var observed=RecentTimers(records,now).ToArray();
        limited|=observed.Length>=32;
        return observed;
    }

    static void SaveTimerRuns(TimerRun[] snapshot)
    {
        try
        {
            var runs=RecentTimers(snapshot.Concat(PreviousTimers()),DateTimeOffset.UtcNow)
                .Select(r=>r.End==null ? r with {Result="unverified"} : r).ToArray();
            Atomic(TimerFile,new Obj {["schema"]=1,["runs"]=JsonSerializer.SerializeToNode(runs)});
            timerSaveFailed=false;
        }
        catch (Exception) { timerSaveFailed=true; } // diagnostics must never stop a native timer
    }

    // Trigger logs are not proof of a started queue. Only parse complete,
    // source-tagged messages. Discard any configuration names in warnings.
    static readonly Lazy<Regex> TimerMessage=new(()=>new Regex(
        @"\A\[(?<at>[0-9-]{10} [0-9:.]{12})\]\[(?<level>INF|WRN)\]\[TaskQueueViewModel\] +<(?<thread>[0-9]{1,10})> "+
        @"Scheduled start(?:(?<skip> skipped): Custom configuration [^()\r\n]*does not match [^()\r\n]* \(Timer Index: (?<slot>[0-7])\)\. Current Configuration: |: Timer Index: (?<slot>[0-7])\z)",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking));

    static Obj TimerAttempts(Obj gui,DateTimeOffset now,TimeZoneInfo zone)
    {
        const int limit=512*1024;
        var found=new List<(int Slot,string Thread,DateTimeOffset Time,bool Skipped)>();
        var result=new Obj {["window_hours"]=24,["log_state"]="unavailable",["triggers"]=new Arr()};
        string? debug=DiagnosticFolder(gui);
        if (debug==null) return result;
        bool partial=false,read=false;
        foreach (string name in new[]{"gui.bak.log","gui.log"})
        {
            try
            {
                string file=Path.Combine(debug,name);
                if (!File.Exists(file)) continue;
                if (!IsRegularLocal(file)) { partial=true; continue; }
                partial|=new FileInfo(file).Length>limit;
                var lines=TailLines(file,limit);
                read=true;
                foreach (var raw in lines.SkipLast(1))
                {
                    if (raw.Length>4096 || !raw.Contains("Scheduled start",StringComparison.Ordinal)) continue;
                    var m=TimerMessage.Value.Match(raw.TrimStart('\ufeff').TrimEnd('\r'));
                    if (!m.Success || !DateTime.TryParseExact(m.Groups["at"].Value,"yyyy-MM-dd HH:mm:ss.fff",
                        CultureInfo.InvariantCulture,DateTimeStyles.None,out var local)) continue;
                    if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) { partial=true; continue; }
                    var at=new DateTimeOffset(local,zone.GetUtcOffset(local));
                    if (at>now || at<now.AddHours(-24)) continue;
                    int slot=m.Groups["slot"].Value[0]-'0'+1;
                    string thread=m.Groups["thread"].Value;
                    bool skip=m.Groups["skip"].Success;
                    if (m.Groups["level"].Value!=(skip?"WRN":"INF")) continue;
                    if (skip && found.Count>0 && found[^1] is var last && !last.Skipped &&
                        last.Thread==thread && last.Slot==slot && at>=last.Time && at-last.Time<=TimeSpan.FromSeconds(2))
                        found[^1]=last with {Skipped=true};
                    else found.Add((slot,thread,at,skip));
                }
            }
            catch (Exception ex) when (DiagnosticReadError(ex)) { partial=true; }
        }
        result["log_state"]=!read?"unavailable":partial?"limited":"read";
        if (found.Count>16 || partial) result["truncated"]=true;
        foreach (var item in found.AsEnumerable().Reverse().OrderByDescending(x=>x.Time).Take(16))
        {
            var row=new Obj { ["slot"]=item.Slot,["state"]=item.Skipped?"skipped":"triggered" };
            SetMoment(row,"triggered",RunTimeline.At(item.Time,now,zone));
            result["triggers"]!.AsArray().Add(row);
        }
        return result;
    }

    static string NativeTimerState(string result,bool zh) => result switch {
        "completed"=>zh?"任务已完成":"tasks completed",
        "failed"=>zh?"有任务失败":"task error",
        "running"=>zh?"执行中":"running",
        "stopped"=>zh?"已停止":"stopped",
        _=>zh?"队列已启动，结果待核对":"queue started, outcome unverified"
    };

    static string RecentTimersText(Obj recent,bool zh)
    {
        var lines=new List<string>{zh?"过去 24 小时 · MAA 原生定时":"Past 24 hours · native MAA timers"};
        if (recent["runs"] is Arr {Count:>0} runs)
        {
            foreach (var run in runs)
            {
                bool offsets=Flag(run,"offset_changed");
                string span=MomentText(run,"started",zh,offsets);
                string end=MomentText(run,"ended",zh,offsets);
                if (end!="" && end!=span) span+=" → "+end;
                string profile=VisibleLabel(Str(run,"profile"));
                string state=NativeTimerState(Str(run,"state"),zh);
                if (run?["tasks"] is Arr tasks)
                    state+=" · "+string.Join(zh?"、":", ",ReviewValues(tasks).Select(t=>ReviewLabel(t,zh)));
                lines.Add(span+" · "+(profile==""?"":profile+" · ")+state);
            }
        }
        else lines.Add(zh?"没有可核对的定时队列记录。":"No verified timer queue records.");
        if (recent["triggers"] is Arr { Count:>0 } triggers)
        {
            lines.Add(zh?"触发日志 · 触发不代表已执行":"Trigger log · a trigger alone does not prove execution");
            foreach (var item in triggers)
            {
                var state=Str(item,"state")=="skipped"?(zh?"配置不符，已跳过":"skipped, profile mismatch"):(zh?"已触发":"triggered");
                lines.Add($"{MomentText(item,"triggered",zh)} · #{Int(item,"slot")} · {state}");
            }
        }
        if (Str(recent,"tracking")!="available" || Str(recent,"storage")=="limited" || Str(recent,"log_state")!="read" || Flag(recent,"truncated"))
            lines.Add(zh?"部分记录可能缺失。请核对 MAA，不要自动补跑。":"Records may be incomplete. Check MAA before retrying.");
        return string.Join("\n",lines);
    }

    static Obj RecentSchedule(Obj gui,Obj raw,Obj plan)
    {
        var now=DateTimeOffset.UtcNow;
        var zone=TimeZoneInfo.Local;
        var recent=TimerAttempts(gui,now,zone);
        recent["tracking"]=Flag(raw,"timer_tracking")?"available":"unavailable";
        recent["storage"]=Flag(raw,"timer_save_failed")?"limited":"available";
        var rows=new Arr();
        recent["runs"]=rows;
        var records=CheckedTimers(raw["timer_observations"] as Arr).ToList();
        try
        {
            records.AddRange(PreviousTimers(out bool gaps));
            if (gaps) recent["storage"]="limited";
        }
        catch (Exception ex) when (DiagnosticReadError(ex)) { recent["storage"]="limited"; }
        var profiles=plan["slots"]!.AsArray().Select(row=>Str(row,"profile")).Append(Str(plan,"profile"))
            .Where(name=>name.Length>0 && IsPrintable(name)).Distinct().ToDictionary(DiagnosticHash);
        foreach (var run in RecentTimers(records,now))
        {
            var row=new Obj { ["state"]=run.Result };
            var start=RunTimeline.At(DateTimeOffset.FromUnixTimeMilliseconds(run.Start),now,zone);
            SetMoment(row,"started",start);
            if (run.End is {} end)
            {
                var finish=RunTimeline.At(DateTimeOffset.FromUnixTimeMilliseconds(end),now,zone);
                SetMoment(row,"ended",finish);
                if (start.Local.Offset!=finish.Local.Offset) row["offset_changed"]=true;
            }
            if (profiles.TryGetValue(run.ProfileKey,out var profile)) row["profile"]=profile;
            if (run.Tasks.Length>0) row["tasks"]=JsonSerializer.SerializeToNode(run.Tasks);
            rows.Add(row);
        }
        if (rows.Count==32) recent["truncated"]=true;
        return recent;
    }
}
