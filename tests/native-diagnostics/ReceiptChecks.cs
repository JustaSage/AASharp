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
        DayReport ReadDay(Obj source)=>TodayReceipts(source,now,TimeZoneInfo.Utc);
        var day=ReadDay(second);
        Check(day.Rows.Single().Batch==Str(second,"id") && !day.Limited,"count by confirmation date");
        Check(TodayReceipts(second,now,TimeZoneInfo.CreateCustomTimeZone("West",TimeSpan.FromHours(-1),"West","West"))
            .Rows.Count==0,"recalculate dates in the selected time zone");
        Check(!Json(second["prior_receipts"]!).Contains("PRIVATE"),"do not archive requests");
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
        var readOnly=Batch(201,now);
        readOnly["state"]="task";
        readOnly["worker_pid"]=0;
        readOnly["created"]=Now()-3600;
        Atomic(Job,readOnly);
        var before=File.ReadAllBytes(Job);
        Check(Flag(Invoke("status",new Obj { ["view"]="today" }),"ok") && File.ReadAllBytes(Job).SequenceEqual(before),
            "a historical query must not reconcile or mark an unattended worker");
        File.Delete(Job);
        Console.WriteLine("AA# receipts: local dates, 128-item limit, expiry, integrity, missing evidence and read-only query OK");
    }
}
