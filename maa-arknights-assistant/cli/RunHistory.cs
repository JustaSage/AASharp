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
    sealed record DayReport(IReadOnlyList<HistoryRow> Rows,bool Limited,bool Check);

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

    static DayReport TodayReceipts(Obj job,DateTimeOffset now,TimeZoneInfo zone)
    {
        var source=ReceiptSnapshot(job,now,out bool check);
        var day=ReceiptBook.Today(source.Entries,now,zone,ReceiptLimit);
        bool gap=source.Gap is {} at && RunTimeline.At(at,now,zone).DayOffset==0;
        return new(day.Entries,day.Limited || gap,check);
    }

    // Resolve archived names against a verified instance, without reading any
    // task settings. A matching label does not prove the same player logged in.
    static Dictionary<string,string> ReceiptNames(Obj job,DayReport day)
    {
        var names=new Dictionary<string,string>(StringComparer.Ordinal);
        void Add(string name)
        {
            if (name.Length is >0 and <=128 && IsPrintable(name)) names.TryAdd(DiagnosticHash(name),name);
        }
        if (Str(job,"scope")=="profiles" && job["request"] is Obj request && request["profiles"] is Arr list &&
            day.Rows.Any(row=>row.Batch==Str(job,"id")))
            foreach (var node in list.OfType<JsonValue>()) if (node.TryGetValue<string>(out var name)) Add(name);
        if (day.Rows.Any(row=>row.Detail.Scope=="profiles" && !names.ContainsKey(row.Detail.ProfileKey)))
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

    static Obj TodayStatus()=>TodaySnapshot(Current(),DateTimeOffset.UtcNow,TimeZoneInfo.Local);

    static Obj TodaySnapshot(Obj job,DateTimeOffset now,TimeZoneInfo zone)
    {
        var local=TimeZoneInfo.ConvertTime(now,zone);
        var day=TodayReceipts(job,now,zone);
        var names=ReceiptNames(job,day);
        var items=new Arr();
        var batches=new Dictionary<string,int>();
        foreach (var entry in day.Rows)
        {
            batches.TryAdd(entry.Batch,batches.Count+1);
            var row=new Obj { ["run"]=batches[entry.Batch],["index"]=entry.Position,["scope"]=entry.Detail.Scope };
            SetMoment(row,"confirmed",RunTimeline.At(entry.When,now,zone));
            if (names.TryGetValue(entry.Detail.ProfileKey,out string? name)) row["profile"]=name;
            if (entry.Detail.Kinds!="") row["completed_tasks"]=AccountStrings(entry.Detail.Kinds.Split(','));
            items.Add(row);
        }
        return new Obj { ["ok"]=true,["view"]="today",["source"]="aa_workflow",
            ["date"]=local.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            ["as_of"]=local.ToString(LocalInstant,CultureInfo.InvariantCulture),
            ["runs"]=batches.Count,["confirmed"]=items.Count,["limited"]=day.Limited,
            ["check_latest"]=day.Check,["items"]=items };
    }

    static string TodayText(Obj today,bool zh)
    {
        var lines=new List<string>();
        int runs=Int(today,"runs"),count=Int(today,"confirmed");
        static string Clock(JsonNode record,string key)
        {
            var at=DateTimeOffset.ParseExact(Str(record,key),LocalInstant,CultureInfo.InvariantCulture);
            return at.ToString(TimeZoneInfo.Local.IsAmbiguousTime(at) ? "HH:mm zzz" : "HH:mm",CultureInfo.InvariantCulture);
        }
        string date=Str(today,"date"),asOf=Clock(today,"as_of");
        lines.Add(zh ? $"{date} 截至 {asOf} · AA# 已确认 {count} 份队列"+(runs>0?$"，来自 {runs} 轮任务":"") :
            $"{date} as of {asOf} · AA# confirmed queues: {count} · Runs: {runs}");
        if (Flag(today,"check_latest")) lines.Add(zh ? "最近一轮有结果待核对，请先查看当前任务。" :
            "Check the latest run with aa# status before retrying.");
        if (Flag(today,"limited")) lines.Add(zh ? "部分回执缺失或超出保留上限。" :
            "Some receipts are unavailable or exceed the history limit.");
        foreach (var row in today["items"]!.AsArray().OfType<Obj>())
        {
            int index=Int(row,"index"),run=Int(row,"run");
            string who=Str(row,"scope") switch {
                "profiles"=>VisibleLabel(Str(row,"profile",zh?$"第 {index} 份配置（名称待核对）":$"Profile {index} (name unavailable)")),
                "all"=>zh?$"第 {index} 个账号":$"Account {index}",
                _=>zh?"当时的当前账号":"Current account at run time"
            };
            string tasks=row["completed_tasks"] is Arr kinds
                ? string.Join(zh?"、":", ",ReviewValues(kinds).Select(k=>ReviewLabel(k,zh)))
                : zh?"任务明细缺失":"Task details unavailable";
            string time=Clock(row,"confirmed_at");
            string group=runs>1 && Str(row,"scope")=="all" ? zh?$"第 {run} 组 · ":$"Group {run} · " : "";
            lines.Add($"{time} · {group}{who} · {tasks}");
        }
        lines.Add(zh?"不含 MAA 原生定时。未列出也可能已运行。":
            "Native MAA timers are separate. Missing receipts do not rule out a run.");
        if (count!=0) lines.Add(zh?"配置名和序号不能确认账号身份，回执不含实际消耗。":
            "Receipts do not establish player identity or actual costs.");
        return string.Join("\n",lines);
    }
}
