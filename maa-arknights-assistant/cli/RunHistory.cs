// SPDX-License-Identifier: CC0-1.0
using HistoryRow = AASharp.ReceiptBook.Entry<AASharp.Cli.ReceiptDetail>;

namespace AASharp;

internal static partial class Cli
{
    // Only the small, verified projection travels with the next workflow. One
    // atomic replacement publishes both, including across a hosted handoff.
    const int ReceiptLimit=128;
    internal readonly record struct ReceiptDetail(string Scope,string ProfileKey,string Kinds);
    sealed record Archive(HistoryRow[] Entries,DateTimeOffset? Gap);
    sealed record ReceiptReport(IReadOnlyList<HistoryRow> Rows,bool Limited,bool Check);

    static bool ValidArchiveRow(HistoryRow row,string current)
    {
        var (scope,key,kinds)=row.Detail;
        if (!RunId(row.Batch??"") || row.Batch==current || row.Position<1 || row.When<=DateTimeOffset.UnixEpoch ||
            scope is not ("profiles" or "current" or "all") || scope=="current" && row.Position!=1 ||
            scope=="all" && row.Position>100 || kinds==null || kinds.Length>256) return false;
        if (scope=="profiles" ? !Regex.IsMatch(key??"",@"\A[0-9a-f]{64}\z") : key!="") return false;
        if (kinds=="") return true; // Valid queue, task detail unavailable.
        var tasks=kinds.Split(',');
        return tasks.All(TimerTask) && tasks.Distinct().Count()==tasks.Length;
    }

    static Archive PriorReceipts(Obj job,DateTimeOffset now)
    {
        if (!job.ContainsKey("prior_receipts")) return new([],null);
        try
        {
            if (job["prior_receipts"] is Obj prior && Int(prior,"version")==1 && prior["data"] is Obj data &&
                data["Entries"] is Arr { Count:<=ReceiptLimit } && data.Deserialize<Archive>() is {} archive &&
                archive.Entries.All(row=>ValidArchiveRow(row,Str(job,"id"))) && !(archive.Gap>now) &&
                Str(prior,"checksum")==DiagnosticHash(JsonSerializer.Serialize(archive))) return archive;
        }
        catch (Exception ex) when (DiagnosticReadError(ex) || ex is FormatException) { }
        return new([],now); // Corrupt history cannot affect the authoritative queue.
    }

    static Archive ReceiptSnapshot(Obj job,DateTimeOffset now,out bool check)
    {
        var prior=PriorReceipts(job,now);
        check=false;
        if (Str(job,"state")=="idle") return prior;
        try
        {
            var report=ReadProgress(job);
            if (report==null)
            {
                if (ActiveStates.Contains(Str(job,"state")) && Str(job,"scope")=="all" && job["total"]==null)
                    return prior; // Scanning, no known roster yet.
                check=true;
                return prior with {Gap=now};
            }
            check=report.Value.Check!=0;
            int count=report.Value.Completed;
            if (count==0) return prior;
            var last=new Dictionary<int,int>();
            if (WorkflowTimes(job,now,last) is not {} clock) return prior with {Gap=now};
            string id=Str(job,"id"),scope=Str(job,"scope");
            var rows=new List<HistoryRow>();
            var gap=prior.Gap;
            for (int i=count;i>=1;i--)
            {
                if (!last.TryGetValue(i,out int pos) || clock.Checkpoints[pos] is not {} time)
                {
                    gap=now;
                    continue;
                }
                string key=scope=="profiles" ? DiagnosticHash(job["request"]!["profiles"]![i-1]!.GetValue<string>()) : "";
                string tasks=string.Join(',',ReviewValues(CompletedTasks(job,i)));
                rows.Add(new(id,i,time.Local.ToUniversalTime(),new(scope,key,tasks)));
            }
            return new([..rows,..prior.Entries],gap);
        }
        catch (Exception ex) when (DiagnosticReadError(ex) || ex is FormatException)
        {
            check=true;
            return prior with {Gap=now};
        }
    }

    static void CarryReceipts(Obj last,Obj next,DateTimeOffset now)
    {
        var source=ReceiptSnapshot(last,now,out bool check);
        var age=TimeSpan.FromHours(48);
        var window=ReceiptBook.Recent(source.Entries,now,age,ReceiptLimit);
        DateTimeOffset? gap=window.Rejected || check ? now : source.Gap;
        if (window.TruncatedAt is {} omitted && (gap==null || gap<omitted)) gap=omitted;
        if (now-gap>age) gap=null;
        if (window.Entries.Count==0 && gap==null) return;
        var data=new Archive(window.Entries.ToArray(),gap);
        next["prior_receipts"]=new Obj { ["version"]=1,["data"]=JsonSerializer.SerializeToNode(data),
            ["checksum"]=DiagnosticHash(JsonSerializer.Serialize(data)) };
    }

    static ReceiptReport ReadReceiptWindow(Obj job,DateTimeOffset now,TimeZoneInfo zone,TimeSpan? age=null)
    {
        var source=ReceiptSnapshot(job,now,out bool check);
        return SelectReceiptWindow(source,check,now,zone,age);
    }

    static ReceiptReport SelectReceiptWindow(Archive source,bool check,DateTimeOffset now,TimeZoneInfo zone,TimeSpan? age)
    {
        var window=age is {} period ? ReceiptBook.Recent(source.Entries,now,period,ReceiptLimit) :
            ReceiptBook.Today(source.Entries,now,zone,ReceiptLimit);
        bool gap=source.Gap is {} at && (age.HasValue ? now-at<=age.Value : RunTimeline.At(at,now,zone).DayOffset==0);
        return new(window.Entries,window.Limited || gap,check);
    }

    // A leftover windows.lock is not evidence that MAA is running. Skip
    // optional historical lookups only on a definite negative. An existing
    // process is never a substitute for a verified bridge response.
    static bool ReceiptHostOffline()
    {
        if (InMaaHost || DesktopOwner) return false;
        try
        {
            if (ReceiptImage is not {Length:>0} exe) return false;
            var processes=Process.GetProcessesByName("MAA");
            try { return processes.All(p=>MatchMaaImage(p,exe)==false); }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        catch (Exception ex) when (DiagnosticReadError(ex) || ex is System.ComponentModel.Win32Exception)
        { return false; }
    }

    // Resolve archived names against a verified instance, without reading any
    // task settings. A matching label does not prove the same player logged in.
    static void AddReceiptName(Dictionary<string,string> names,string? name)
    {
        if (name is {Length:>0 and <=128} && IsPrintable(name) && !string.IsNullOrWhiteSpace(name))
            names.TryAdd(DiagnosticHash(name),name);
    }

    static string[] LiveReceiptNames(int? expectedPid=null)
    {
        var gui=Connected(profileNamesOnly:true);
        if (expectedPid is int pid && (pid<=0 || Int(gui,"pid")!=pid)) return [];
        if (gui["names"] is not Arr keys) return [];
        return keys.OfType<JsonValue>().Select(v=>v.TryGetValue<string>(out var name)?name:"").ToArray();
    }

    static void AddReceiptNames(Dictionary<string,string> names,Func<IEnumerable<string>>? lookup)
    {
        if (lookup==null) return;
        try
        {
            foreach (var name in lookup()) AddReceiptName(names,name);
        }
        catch (Exception ex) when (DiagnosticReadError(ex) || ex is TimeoutException)
        { /* A missing label must not suppress a verified receipt. */ }
    }

    static Dictionary<string,string> ReceiptNames(Obj job,ReceiptReport window,TimerRun[] timers)
    {
        var names=new Dictionary<string,string>(StringComparer.Ordinal);
        if (Str(job,"scope")=="profiles" && job["request"] is Obj request && request["profiles"] is Arr list &&
            window.Rows.Any(row=>row.Batch==Str(job,"id")))
            foreach (var node in list.OfType<JsonValue>()) if (node.TryGetValue<string>(out var name)) AddReceiptName(names,name);
        if ((window.Rows.Any(row=>row.Detail.Scope=="profiles" && !names.ContainsKey(row.Detail.ProfileKey)) ||
            timers.Any(row=>!names.ContainsKey(row.ProfileKey))) && !ReceiptHostOffline())
            AddReceiptNames(names,()=>LiveReceiptNames());
        return names;
    }

    static void ReceiptFields(Obj row,HistoryRow entry,Dictionary<string,string> names,DateTimeOffset now,TimeZoneInfo zone)
    {
        SetMoment(row,"confirmed",RunTimeline.At(entry.When,now,zone));
        if (names.TryGetValue(entry.Detail.ProfileKey,out string? name)) row["profile"]=name;
        if (entry.Detail.Kinds!="") row["completed_tasks"]=AccountStrings(entry.Detail.Kinds.Split(','));
    }

    enum ReceiptPeriod { Today, Recent, GameDay }

    static Obj ReceiptView(Obj job,DateTimeOffset now,TimeZoneInfo zone,ReceiptPeriod period,GameClock? clock=null)
    {
        // Both stored sources and the wire timestamps have millisecond precision.
        // Compare the inclusive cutoff in absolute time, even on a DST change.
        bool combined=period!=ReceiptPeriod.Today;
        if (combined) now=DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        DateTimeOffset? since=period switch {
            ReceiptPeriod.Today=>null, ReceiptPeriod.Recent=>now.AddHours(-24),
            ReceiptPeriod.GameDay when clock!=null && clock.Day.Contains(now)=>clock.Day.Start,
            _=>throw new ArgumentException("回执时间范围已改变，请重新查询")
        };
        var local=TimeZoneInfo.ConvertTime(now,zone);
        var window=ReadReceiptWindow(job,now,zone,now-since);
        bool timerLimited=false;
        TimerRun[] observed=since is {} start ? ReviewTimerWindow(now,out timerLimited)
            .Where(t=>(t.End??t.Start)>=start.ToUnixTimeMilliseconds()).ToArray() : [];
        var timers=observed.Where(t=>t.Result=="completed" && t.End!=null).ToArray();
        var names=ReceiptNames(job,window,timers);
        var rows=new List<(DateTimeOffset At,Obj Row)>();
        var batches=new Dictionary<string,int>();
        foreach (var entry in window.Rows)
        {
            batches.TryAdd(entry.Batch,batches.Count+1);
            var row=new Obj { ["run"]=batches[entry.Batch],["index"]=entry.Position,["scope"]=entry.Detail.Scope };
            ReceiptFields(row,entry,names,now,zone);
            if (combined) row["source"]="aa_workflow";
            rows.Add((entry.When,row));
        }
        // Keep independent receipts even when the same profile, tasks and
        // local clock time appear in both sources. Sort by absolute instant.
        int crossing=0;
        foreach (var timer in timers)
        {
            var end=DateTimeOffset.FromUnixTimeMilliseconds(timer.End!.Value);
            var row=new Obj { ["source"]="maa_native_timer" };
            SetMoment(row,"confirmed",RunTimeline.At(end,now,zone));
            if (period==ReceiptPeriod.GameDay && clock!.SpansReset(timer))
            {
                SetMoment(row,"started",RunTimeline.At(DateTimeOffset.FromUnixTimeMilliseconds(timer.Start),now,zone));
                row["crossed_reset"]=true;
                crossing++;
            }
            if (names.TryGetValue(timer.ProfileKey,out string? name)) row["profile"]=name;
            if (timer.Tasks.Length!=0) row["completed_tasks"]=AccountStrings(timer.Tasks.Distinct(StringComparer.Ordinal));
            rows.Add((end,row));
        }
        var items=new Arr(rows.OrderByDescending(r=>r.At).Select(r=>(JsonNode?)r.Row).ToArray());
        var result=new Obj { ["ok"]=true,["view"]=period==ReceiptPeriod.GameDay?"game_day":combined?"recent":"today",
            ["as_of"]=local.ToString(LocalInstant,CultureInfo.InvariantCulture),
            ["runs"]=batches.Count,["confirmed"]=items.Count,["limited"]=window.Limited || timerLimited,
            ["check_latest"]=window.Check,["items"]=items };
        if (since is {} from)
        {
            if (period==ReceiptPeriod.GameDay)
            {
                foreach (var field in clock!.Describe(zone)) result[field.Key]=field.Value!.DeepClone();
                result["timer_reset_crossings"]=crossing;
            }
            else result["since"]=TimeZoneInfo.ConvertTime(from,zone).ToString(LocalInstant,CultureInfo.InvariantCulture);
            result["aa_confirmed"]=window.Rows.Count;
            result["timer_confirmed"]=timers.Length;
            result["other_timer_runs"]=observed.Length-timers.Length;
        }
        else
        {
            result["source"]="aa_workflow";
            result["date"]=local.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        }
        return result;
    }

    static string ReceiptText(Obj report,bool zh)
    {
        var lines=new List<string>();
        bool game=Str(report,"view")=="game_day",combined=game || Str(report,"view")=="recent";
        int runs=Int(report,"runs"),count=Int(report,"confirmed");
        string Clock(JsonNode record,string key)
        {
            var at=DateTimeOffset.ParseExact(Str(record,key),LocalInstant,CultureInfo.InvariantCulture);
            string format=(combined?"MM-dd ":"")+(TimeZoneInfo.Local.IsAmbiguousTime(at) ? "HH:mm zzz" : "HH:mm");
            return at.ToString(format,CultureInfo.InvariantCulture);
        }
        string date=Str(report,"date"),asOf=Clock(report,"as_of");
        if (combined)
        {
            int aa=Int(report,"aa_confirmed"), timers=Int(report,"timer_confirmed"), other=Int(report,"other_timer_runs");
            string range=zh?"近 24 小时":"Past 24 hours";
            if (game)
            {
                string client=Str(report,"reference_client"),next=Clock(report,"next_reset_at");
                string day=Str(report,"game_date"),offset=Str(report,"server_offset");
                lines.Add(zh ? $"游戏日 {day} · 按 {client} 04:00（UTC{offset}）划分 · 下次刷新在本机 {next}" :
                    $"Game day {day} · {client} 04:00 (UTC{offset}) · Next reset at {next} local time");
                range=zh?$"本机 {Clock(report,"since")} 起":$"Since {Clock(report,"since")} local time";
            }
            lines.Add(zh ? $"{range} · 截至 {asOf} · 已确认 {count} 份队列（AA# {aa}，MAA 定时 {timers}）" :
                $"{range} as of {asOf} · Confirmed queues: {count} (AA# {aa}, MAA timers {timers})");
            if (other!=0) lines.Add(zh ? $"另有 {other} 次 MAA 定时未确认完成，详见定时记录。" :
                $"Other MAA timer runs without confirmed completion: {other}. See aa# schedule --recent.");
        }
        else lines.Add(zh ? $"{date} 截至 {asOf} · AA# 已确认 {count} 份队列"+(runs>0?$"，来自 {runs} 轮任务":"") :
            $"{date} as of {asOf} · AA# confirmed queues: {count} · Runs: {runs}");
        if (Flag(report,"check_latest")) lines.Add(zh ? "最近一轮有结果待核对，请先查看当前任务。" :
            "Check the latest run with aa# status before retrying.");
        if (Flag(report,"limited")) lines.Add(zh ? "部分回执缺失或超出保留上限。" :
            "Some receipts are unavailable or exceed the history limit.");
        foreach (var row in report["items"]!.AsArray().OfType<Obj>())
        {
            int index=Int(row,"index"),run=Int(row,"run");
            bool timer=Str(row,"source")=="maa_native_timer";
            string who=timer ? VisibleLabel(Str(row,"profile",zh?"配置名待核对":"Profile name unavailable")) :
                Str(row,"scope") switch {
                "profiles"=>VisibleLabel(Str(row,"profile",zh?$"第 {index} 份配置（名称待核对）":$"Profile {index} (name unavailable)")),
                "all"=>zh?$"第 {index} 个账号":$"Account {index}",
                _=>zh?"当时的当前账号":"Current account at run time"
            };
            string tasks=row["completed_tasks"] is Arr kinds
                ? string.Join(zh?"、":", ",ReviewValues(kinds).Select(k=>ReviewLabel(k,zh)))
                : zh?"任务明细缺失":"Task details unavailable";
            string time=Clock(row,"confirmed_at");
            if (Flag(row,"crossed_reset"))
                time=Clock(row,"started_at")+" → "+time+(zh?"（跨刷新）":" (across reset)");
            string group=runs>1 && Str(row,"scope")=="all" ? zh?$"第 {run} 组 · ":$"Group {run} · " : "";
            string source=!combined?"":timer?(zh?"MAA 定时 · ":"MAA timer · "):"AA# · ";
            lines.Add($"{time} · {source}{group}{who} · {tasks}");
        }
        if (Int(report,"timer_reset_crossings")>0)
            lines.Add(zh?"跨刷新队列按完成时间计入。每项任务在哪一天执行，需另查日志。":
                "Timers across reset count by completion. Check the logs for individual task times.");
        if (game) lines.Add(zh?"仅按完成时间筛选，可能包含其他服的回执。":
            "Filtered by completion time only. Receipts from other servers may appear.");
        if (combined) lines.Add(zh?"仅列已确认完成的回执。未列出也可能已运行。":
            "Only confirmed completions are listed. Missing receipts do not rule out a run.");
        else lines.Add(zh?"不含 MAA 原生定时。未列出也可能已运行。":
            "Native MAA timers are separate. Missing receipts do not rule out a run.");
        if (count!=0) lines.Add(zh?"配置名和序号不能确认账号身份，回执不含实际消耗。":
            "Receipts do not establish player identity or actual costs.");
        return string.Join("\n",lines);
    }
}
