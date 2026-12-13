// SPDX-License-Identifier: CC0-1.0
using HistoryRow = AASharp.ReceiptBook.Entry<AASharp.Cli.ReceiptDetail>;
using Segment = AASharp.BatchSequence.Segment;

namespace AASharp;

internal static partial class Cli
{
    // Only an explicitly accepted remaining_from submission can extend a
    // rotation. Ordinary MAA restarts are within a single batch. These links
    // never select work, validate an approval or confer permission to resume.
    sealed record RotationPrefix(Segment[] Parts,HistoryRow[] Earlier,string Checksum);

    static string[] RotationKeys(Obj job)
    {
        if (job["request"] is not Obj request || request["profiles"] is not Arr { Count:>0 } names ||
            names.Any(item=>item is not JsonValue value || !value.TryGetValue<string>(out var name) ||
                string.IsNullOrWhiteSpace(name))) return [];
        return ReviewValues(names).Select(DiagnosticHash).ToArray();
    }

    static RotationPrefix? LinkRotation(Obj job,DateTimeOffset now,Segment[] parts)
    {
        string current=Str(job,"id"),parent=Str(job,"continued_from");
        if (Str(job,"scope")!="profiles" || !RunId(current) || !RunId(parent) ||
            parts.Length is 0 or >ReceiptLimit || parts.Any(p=>!RunId(p.Batch??"")) ||
            WorkflowTimes(job,now,null) is not {} timeline) return null;
        var tail=RotationKeys(job);
        if (tail.Length!=Int(job,"total")) return null;
        var ids=parts.Select(part=>part.Batch).ToHashSet(StringComparer.Ordinal);
        var archive=PriorReceipts(job,now).Entries.Where(row=>ids.Contains(row.Batch)).ToArray();
        if (archive.Any(row=>row.Detail.Scope!="profiles" || row.When>timeline.First.Local)) return null;
        var chain=BatchSequence.Join(current,parent,tail,parts,archive.Select(row=>
            new BatchSequence.Receipt<string>(row.Batch,row.Position,row.Detail.ProfileKey)),ReceiptLimit,StringComparer.Ordinal);
        if (chain==null) return null;
        var rows=archive.ToDictionary(row=>(row.Batch,row.Position));
        var earlier=chain.Earlier.Select(item=>rows[(item.Batch,item.Position)]).ToArray();
        for (int i=1;i<earlier.Length;i++) if (earlier[i].When<earlier[i-1].When) return null;
        // Bind the sequence and both sides of this launch to the retained
        // evidence. This checksum detects inconsistent local data, not identity.
        var submitted=timeline.First.Local.ToUnixTimeMilliseconds();
        string check=DiagnosticHash(JsonSerializer.Serialize(new {current,parent,submitted,parts,earlier,tail}));
        return new(parts,earlier,check);
    }

    static RotationPrefix? ReadRotation(Obj job,DateTimeOffset now)
    {
        try
        {
            if (job["rotation_trace"] is Obj trace && Int(trace,"version")==1 &&
                trace["parts"] is Arr {Count:>0 and <=ReceiptLimit} parts &&
                parts.Deserialize<Segment[]>() is {} history && LinkRotation(job,now,history) is {} prefix &&
                prefix.Checksum==Str(trace,"checksum")) return prefix;
        }
        catch (Exception ex) when (DiagnosticReadError(ex) || ex is FormatException) { }
        return null;
    }

    static void CarryRotation(Obj last,Obj next,DateTimeOffset now)
    {
        try
        {
            string parent=Str(next,"continued_from");
            if (parent!=Str(last,"id") || Str(last,"scope")!="profiles" ||
                ReadProgress(last) is not {AtBoundary:true} progress) return;
            var prior=ReadRotation(last,now);
            if (last.ContainsKey("continued_from") && prior==null) return;
            Segment[] history=[..prior?.Parts??[],new(parent,progress.Total,progress.Completed)];
            if (LinkRotation(next,now,history) is not {} prefix) return;
            int offset=prior?.Earlier.Length??0;
            if (prior!=null && !prefix.Earlier.Take(offset).SequenceEqual(prior.Earlier)) return;
            var order=prefix.Earlier.Skip(offset).Select(row=>row.Detail.ProfileKey).Concat(RotationKeys(next));
            if (!order.SequenceEqual(RotationKeys(last),StringComparer.Ordinal)) return;
            next["rotation_trace"]=new Obj {
                ["version"]=1,["parts"]=JsonSerializer.SerializeToNode(history),["checksum"]=prefix.Checksum
            };
        }
        catch (Exception ex) when (DiagnosticReadError(ex) || ex is FormatException)
        { /* Unavailable history must not alter the selected queue. */ }
    }

    static Obj RotationProgress(Obj job,RunProgress.Report report,Arr items,
        Func<IEnumerable<string>>? lookup,bool includeEarlier)
    {
        var now=DateTimeOffset.UtcNow;
        var prefix=ReadRotation(job,now);
        if (prefix==null) return new() { ["state"]="unavailable" };
        int before=prefix.Earlier.Length;
        foreach (var item in items.OfType<Obj>()) item["rotation_index"]=before+Int(item,"index");
        var rotation=new Obj { ["state"]="tracked",["runs"]=prefix.Parts.Length+1,
            ["earlier_confirmed"]=before,["confirmed"]=before+report.Completed,["total"]=before+report.Total };
        if (!includeEarlier) return rotation;
        var names=new Dictionary<string,string>(StringComparer.Ordinal);
        AddReceiptNames(names,lookup);
        var earlier=new Arr();
        int run=0;
        foreach (var entry in prefix.Earlier)
        {
            if (entry.Position==1) run++;
            var item=new Obj { ["run"]=run,["index"]=entry.Position,
                ["rotation_index"]=earlier.Count+1,["state"]="completed" };
            ReceiptFields(item,entry,names,now,TimeZoneInfo.Local);
            earlier.Add(item);
        }
        rotation["earlier"]=earlier;
        return rotation;
    }

    static string RotationText(Obj info,bool zh)
    {
        if (Str(info,"state")!="tracked")
            return zh?"无法核对之前的接续记录，仅显示本轮。":"Earlier receipts unavailable. Showing this run only.";
        int done=Int(info,"confirmed"),total=Int(info,"total"),before=Int(info,"earlier_confirmed");
        return zh?$"整次轮换已确认 {done} / {total} 份配置 · 其中 {before} 份在接续前完成":
            $"Rotation · {done} of {total} profiles confirmed · {before} before this run";
    }
}
