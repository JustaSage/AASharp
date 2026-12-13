// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    static void TestReceiptHistory()
    {
        static void Check(bool success,string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }
        static Obj Batch(int index,DateTimeOffset at)
        {
            var end=at.ToUnixTimeMilliseconds()/1000d;
            var id=index.ToString("x32");
            var receipt=(index+1000).ToString("x32");
            return new Obj {
                ["id"]=id,["scope"]="current",["state"]="completed",["worker_protocol"]=1,
                ["created"]=end-150,["updated"]=end,["completed"]=new Arr(1),["receipt"]=receipt,
                ["submission_pending"]=false,["request"]=new Obj { ["task"]="Award",["note"]="PRIVATE" },
                ["receipts"]=new Arr(new Obj { ["id"]=receipt,["mode"]="task",["task"]="Award",
                    ["evidence"]=new Arr("Award:Completed"),["confirmed_time"]=end })
            };
        }

        var midnight=new DateTimeOffset(2027,1,1,0,0,0,TimeSpan.Zero);
        var now=midnight.AddHours(3);
        var first=Batch(1,midnight.AddMilliseconds(-1));
        var second=Batch(2,midnight);
        CarryReceipts(first,second,now);
        ReceiptReport ReadDay(Obj source)=>ReadReceiptWindow(source,now,TimeZoneInfo.Utc);
        var day=ReadDay(second);
        Check(day.Rows.Single().Batch==Str(second,"id") && !day.Limited,"count by confirmation date");
        Check(ReadReceiptWindow(second,now,TimeZoneInfo.CreateCustomTimeZone("West",TimeSpan.FromHours(-1),"West","West"))
            .Rows.Count==0,"recalculate dates in the selected time zone");
        Check(!Json(second["prior_receipts"]!).Contains("PRIVATE"),"do not archive requests");

        // Calendar view excludes the earlier queue. The rolling view must
        // preserve both, and include an independent timer at the same instant.
        var floor=now.AddHours(-24);
        TimerRun Timer(int id,DateTimeOffset at)=>new(id.ToString("x32"),at.ToUnixTimeMilliseconds()-100,
            at.ToUnixTimeMilliseconds(),"completed",DiagnosticHash("PRIVATE"),["Fight","Fight"]);
        void Saved(params TimerRun[] records)=>Atomic(TimerFile,new Obj {
            ["schema"]=1,["runs"]=JsonSerializer.SerializeToNode(records)
        });
        var edge=Timer(11,floor);
        var same=Timer(2,midnight);
        var active=Timer(12,now) with {End=null,Result="running",Tasks=[]};
        Saved(edge,Timer(10,floor.AddMilliseconds(-1)),same,active,same);
        var bytes=File.ReadAllBytes(TimerFile);
        Obj Snapshot(DateTimeOffset at)=>ReceiptView(second,at,TimeZoneInfo.Utc,true);
        var rolling=Snapshot(now);
        var listed=rolling["items"]!.AsArray();
        Check(Int(rolling,"confirmed")==4 && Int(rolling,"aa_confirmed")==2 &&
            Int(rolling,"timer_confirmed")==2 && Int(rolling,"other_timer_runs")==1 &&
            !Flag(rolling,"limited") && listed.Count==4,"two sources, inclusive lower bound, exact duplicate, open interval");
        Check(listed.Select(row=>Str(row,"source")).SequenceEqual(new[] {
            "aa_workflow","maa_native_timer","aa_workflow","maa_native_timer"
        }) && Str(listed[1],"confirmed_at")==Str(listed[0],"confirmed_at") &&
            listed[1]!["completed_tasks"]!.AsArray().Count==1 && listed[1]!["index"]==null &&
            Int(listed[2],"confirmed_day_offset")==-1,"equal IDs and times must not collapse independent queues");
        Check(Int(Snapshot(now.AddMilliseconds(1)),"confirmed")==3 &&
            Int(ReceiptView(second,now,TimeZoneInfo.Utc,false),"confirmed")==1,"exact rolling expiry, stable calendar view");
        Check(!Json(rolling).Contains("PRIVATE") && !Json(rolling).Contains(same.ProfileKey) &&
            !Json(rolling).Contains(same.Id) && bytes.SequenceEqual(File.ReadAllBytes(TimerFile)) &&
            ReceiptText(rolling,true).Contains("MAA 定时") && ReceiptText(rolling,false).Contains("Past 24 hours"),
            "redacted, read only, bilingual history");
        Saved(same,same with {Result="failed",Tasks=[]},edge);
        rolling=Snapshot(now);
        Check(Int(rolling,"timer_confirmed")==1 && Flag(rolling,"limited"),"conflicting saved IDs cannot prove completion");
        Saved(Timer(13,now.AddMilliseconds(1)),same with {Tasks=["PRIVATE"]},active);
        rolling=Snapshot(now);
        Check(Int(rolling,"timer_confirmed")==0 && Flag(rolling,"limited") &&
            Int(rolling,"aa_confirmed")==2 && !Json(rolling).Contains("PRIVATE"),"future and malformed timers omitted");
        File.WriteAllText(TimerFile,"{");
        Check(Int(Snapshot(now),"confirmed")==2 && Flag(Snapshot(now),"limited"),"corrupt timer storage preserves AA# history");
        File.Delete(TimerFile);
        Console.WriteLine("Rolling history: both sources, exact expiry, equal IDs, duplicate and conflicting snapshots OK");
        var previous=second;
        for (int i=3;i<134;i++)
        {
            var next=Batch(i,midnight.AddMinutes(i));
            CarryReceipts(previous,next,now);
            previous=JsonNode.Parse(Json(next))!.AsObject(); // Persist/reload the actual wire form.
        }
        day=ReadDay(previous);
        Check(day.Rows.Count==128 && day.Limited && day.Rows[0].Batch==Str(previous,"id") &&
            day.Rows[^1].Batch==6.ToString("x32"),"bounded, newest first");
        Check(Json(previous["prior_receipts"]!).Length<64*1024,"bounded metadata");
        var expired=new Obj { ["state"]="idle" };
        CarryReceipts(previous,expired,now.AddHours(49));
        Check(!expired.ContainsKey("prior_receipts"),"age out stored records and gap on next submission");

        previous["prior_receipts"]!["data"]!["Entries"]![0]!["Detail"]!["Kinds"]="Fight";
        day=ReadDay(previous);
        Check(day.Limited && day.Rows.Single().Detail.Kinds=="Award","bad archive cannot rewrite live evidence");
        var clean=Batch(200,now);
        CarryReceipts(previous,clean,now);
        Check(ReadDay(clean).Rows.Count==2 && ReadDay(clean).Limited,"carry only checked data after corruption");
        clean["receipts"]![0]!["evidence"]=new Arr("Fight:Completed");
        Check(ReadDay(clean).Rows.First().Detail.Kinds=="","do not fill missing tasks from a request");
        clean["receipts"]![0]!.AsObject().Remove("confirmed_time");
        Check(ReadDay(clean).Rows.Single().Batch==Str(previous,"id"),"do not infer from updated time");
        clean["completed"]=new Arr(2);
        Check(ReadDay(clean).Check && ReadDay(clean).Rows.Count==1,"invalid latest batch preserves earlier evidence");
        var partial=Batch(300,now);
        partial["scope"]="all";
        partial["total"]=2;
        partial["index"]=1;
        partial["request"]=new Obj { ["scope"]="all",["task"]="Award" };
        partial["state"]="failed";
        partial["completed"]=new Arr();
        var entry=partial["receipts"]![0]!.AsObject();
        entry["index"]=1;
        entry["mode"]="switch";
        entry.Remove("task");
        entry["account_verification"]="current_ocr";
        entry["evidence"]=new Arr("StartUp:Completed");
        void Stage(string action,string evidence,string hint)
        {
            var progress=DescribeProgress(partial)!;
            var focused=progress["items"]![0]!;
            var step=focused["review_step"]!;
            Check(Str(focused,"state")=="check" && !Flag(progress,"can_preview_remaining") &&
                Int(progress,"confirmed")==0 && Int(progress,"not_started")==1 && focused["completed_tasks"]==null,
                "partial is never complete or safe to repeat");
            Check(Str(step,"operation")==action && Str(step,"state")==evidence &&
                Flag(step,"switch_confirmed") && ProgressText(progress,true).Contains(hint) &&
                !Json(progress).Contains(Str(partial,"receipt")),"checked step and redaction");
        }
        Stage("task","between_operations","未见后续任务提交记录");
        partial["submission_pending"]=true;
        Stage("task","submission_unknown","无法确认任务是否送达");
        partial["submission_pending"]=false;
        partial["receipt"]=new string('f',32);
        Stage("task","result_unknown","任务结果未核实");
        partial["receipts"]!.AsArray().Add(new Obj {
            ["id"]=Str(partial,"receipt"),["index"]=1,["mode"]="task",["task"]="Award",
            ["evidence"]=new Arr("Award:Completed")
        });
        Stage("finalize","not_finalized","整项结果未登记");
        entry.Remove("account_verification");
        Check(DescribeProgress(partial) is {} invalid && Str(invalid,"state")=="unverified" &&
            !Json(invalid).Contains("review_step"),"no speculative detail for a malformed switch receipt");
        Console.WriteLine("Interrupted queue: pending, between steps, outcome, finalization and invalid proof OK");
        var readOnly=Batch(201,now);
        readOnly["state"]="task";
        readOnly["worker_pid"]=0;
        readOnly["created"]=Now()-3600;
        Atomic(Job,readOnly);
        var before=File.ReadAllBytes(Job);
        foreach (string view in new[]{"today","recent"})
            Check(Flag(Invoke("status",new Obj { ["view"]=view }),"ok") && File.ReadAllBytes(Job).SequenceEqual(before),
                "a historical query must not reconcile or mark an unattended worker");
        File.Delete(Job);
        Console.WriteLine("AA# receipts: local dates, 128-item limit, expiry, integrity, missing evidence and read-only query OK");
    }
}
