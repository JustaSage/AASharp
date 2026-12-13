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

    static ReceiptReport ReadReceiptWindow(Obj job,DateTimeOffset now,TimeZoneInfo zone,bool recent=false)
    {
        var source=ReceiptSnapshot(job,now,out bool check);
        var window=recent ? ReceiptBook.Recent(source.Entries,now,TimeSpan.FromHours(24),ReceiptLimit) :
            ReceiptBook.Today(source.Entries,now,zone,ReceiptLimit);
        bool gap=source.Gap is {} at && (recent ? now-at<=TimeSpan.FromHours(24) : RunTimeline.At(at,now,zone).DayOffset==0);
        return new(window.Entries,window.Limited || gap,check);
    }

    // Resolve archived names against a verified instance, without reading any
    // task settings. A matching label does not prove the same player logged in.
    static Dictionary<string,string> ReceiptNames(Obj job,ReceiptReport window,TimerRun[] timers)
    {
        var names=new Dictionary<string,string>(StringComparer.Ordinal);
        void Add(string name)
        {
            if (name.Length is >0 and <=128 && IsPrintable(name)) names.TryAdd(DiagnosticHash(name),name);
        }
        if (Str(job,"scope")=="profiles" && job["request"] is Obj request && request["profiles"] is Arr list &&
            window.Rows.Any(row=>row.Batch==Str(job,"id")))
            foreach (var node in list.OfType<JsonValue>()) if (node.TryGetValue<string>(out var name)) Add(name);
        if (window.Rows.Any(row=>row.Detail.Scope=="profiles" && !names.ContainsKey(row.Detail.ProfileKey)) ||
            timers.Any(row=>!names.ContainsKey(row.ProfileKey)))
        {
            try
            {
                var gui=Connected(profileNamesOnly:true);
                if (gui["names"] is Arr keys)
                    foreach (var node in keys.OfType<JsonValue>()) if (node.TryGetValue<string>(out var name)) Add(name);
            }
            catch (Exception ex) when (DiagnosticReadError(ex) || ex is TimeoutException) { }
        }
        return names;
    }

    static Obj ReceiptStatus(bool recent)=>ReceiptView(Current(),DateTimeOffset.UtcNow,TimeZoneInfo.Local,recent);

    static Obj ReceiptView(Obj job,DateTimeOffset now,TimeZoneInfo zone,bool recent)
    {
        // Both stored sources and the wire timestamps have millisecond precision.
        // Use exactly the same inclusive cutoff for them at the 24-hour boundary.
        if (recent) now=DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        var local=TimeZoneInfo.ConvertTime(now,zone);
        var window=ReadReceiptWindow(job,now,zone,recent);
        bool timerLimited=false;
        TimerRun[] observed=recent ? ReviewTimerWindow(now,out timerLimited) : [];
        var timers=observed.Where(t=>t.Result=="completed" && t.End!=null).ToArray();
        var names=ReceiptNames(job,window,timers);
        var rows=new List<(DateTimeOffset At,Obj Row)>();
        var batches=new Dictionary<string,int>();
        foreach (var entry in window.Rows)
        {
            batches.TryAdd(entry.Batch,batches.Count+1);
            var row=new Obj { ["run"]=batches[entry.Batch],["index"]=entry.Position,["scope"]=entry.Detail.Scope };
            SetMoment(row,"confirmed",RunTimeline.At(entry.When,now,zone));
            if (names.TryGetValue(entry.Detail.ProfileKey,out string? name)) row["profile"]=name;
            if (entry.Detail.Kinds!="") row["completed_tasks"]=AccountStrings(entry.Detail.Kinds.Split(','));
            if (recent) row["source"]="aa_workflow";
            rows.Add((entry.When,row));
        }
        // Keep independent receipts even when the same profile, tasks and
        // local clock time appear in both sources. Sort by absolute instant.
        foreach (var timer in timers)
        {
            var end=DateTimeOffset.FromUnixTimeMilliseconds(timer.End!.Value);
            var row=new Obj { ["source"]="maa_native_timer" };
            SetMoment(row,"confirmed",RunTimeline.At(end,now,zone));
            if (names.TryGetValue(timer.ProfileKey,out string? name)) row["profile"]=name;
            if (timer.Tasks.Length!=0) row["completed_tasks"]=AccountStrings(timer.Tasks.Distinct(StringComparer.Ordinal));
            rows.Add((end,row));
        }
        var items=new Arr(rows.OrderByDescending(r=>r.At).Select(r=>(JsonNode?)r.Row).ToArray());
        var result=new Obj { ["ok"]=true,["view"]=recent?"recent":"today",
            ["as_of"]=local.ToString(LocalInstant,CultureInfo.InvariantCulture),
            ["runs"]=batches.Count,["confirmed"]=items.Count,["limited"]=window.Limited || timerLimited,
            ["check_latest"]=window.Check,["items"]=items };
        if (recent)
        {
            result["since"]=TimeZoneInfo.ConvertTime(now.AddHours(-24),zone).ToString(LocalInstant,CultureInfo.InvariantCulture);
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
        bool recent=Str(report,"view")=="recent";
        int runs=Int(report,"runs"),count=Int(report,"confirmed");
        string Clock(JsonNode record,string key)
        {
            var at=DateTimeOffset.ParseExact(Str(record,key),LocalInstant,CultureInfo.InvariantCulture);
            string format=(recent?"MM-dd ":"")+(TimeZoneInfo.Local.IsAmbiguousTime(at) ? "HH:mm zzz" : "HH:mm");
            return at.ToString(format,CultureInfo.InvariantCulture);
        }
        string date=Str(report,"date"),asOf=Clock(report,"as_of");
        if (recent)
        {
            int aa=Int(report,"aa_confirmed"), timers=Int(report,"timer_confirmed"), other=Int(report,"other_timer_runs");
            lines.Add(zh ? $"近 24 小时 · 截至 {asOf} · 已确认 {count} 份队列（AA# {aa}，MAA 定时 {timers}）" :
                $"Past 24 hours as of {asOf} · Confirmed queues: {count} (AA# {aa}, MAA timers {timers})");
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
            string group=runs>1 && Str(row,"scope")=="all" ? zh?$"第 {run} 组 · ":$"Group {run} · " : "";
            string source=!recent?"":timer?(zh?"MAA 定时 · ":"MAA timer · "):"AA# · ";
            lines.Add($"{time} · {source}{group}{who} · {tasks}");
        }
        if (recent) lines.Add(zh?"仅列已确认完成的回执。未列出也可能已运行。":
            "Only confirmed completions are listed. Missing receipts do not rule out a run.");
        else lines.Add(zh?"不含 MAA 原生定时。未列出也可能已运行。":
            "Native MAA timers are separate. Missing receipts do not rule out a run.");
        if (count!=0) lines.Add(zh?"配置名和序号不能确认账号身份，回执不含实际消耗。":
            "Receipts do not establish player identity or actual costs.");
        return string.Join("\n",lines);
    }
}
