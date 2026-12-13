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
        using (var self=Process.GetCurrentProcess())
        using (var unavailable=new Process())
        {
            string image=Environment.ProcessPath!;
            Check(MatchMaaImage(self,image)==true && IsPrivateProcess(self,image) &&
                MatchMaaImage(self,Path.Combine(Dir,Path.GetFileName(image)))==false &&
                MatchMaaImage(unavailable,image)==null && !IsPrivateProcess(unavailable,image),
                "unavailable identity is neither proof of absence nor a verified host");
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
        Obj Snapshot(DateTimeOffset at)=>ReceiptView(second,at,TimeZoneInfo.Utc,ReceiptPeriod.Recent);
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
            Int(ReceiptView(second,now,TimeZoneInfo.Utc,ReceiptPeriod.Today),"confirmed")==1,"exact rolling expiry, stable calendar view");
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

        // Same instant, three distinct reference clocks. No machine-local
        // midnight or daylight-saving adjustment may shift a service reset.
        var east=TimeSpan.FromHours(8);
        var opening=new DateTimeOffset(2027,1,1,4,0,0,east);
        foreach (var (client,hours) in new[] {("Official",8),("Bilibili",8),("txwy",8),
            ("YoStarEN",-7),("YoStarJP",9),("YoStarKR",9)})
        {
            var reset=opening.AddHours(8-hours);
            var clock=GameClock.For(client,reset)!;
            var old=GameClock.For(client,reset.AddMilliseconds(-1))!;
            Check(clock.Day.Start==reset && clock.Day.Start.Hour==4 && clock.Day.Start.Offset==TimeSpan.FromHours(hours) &&
                old.Day.Next==reset && old.Day.Date==new DateOnly(2026,12,31),client+" reset");
        }
        Check(GameClock.For("unsupported",opening)==null && GameClock.For("",opening)==null,"no guessed server");
        var localZone=TimeZoneInfo.CreateCustomTimeZone("Local",east,"Local","Local");
        Obj Game(Obj data,DateTimeOffset at,string client="Official",TimeZoneInfo? zone=null)=>
            ReceiptView(data,at,zone??localZone,ReceiptPeriod.GameDay,GameClock.For(client,at));
        var evening=Batch(190,opening.AddHours(-4).AddMinutes(-2));
        var last=Batch(191,opening.AddMilliseconds(-1));
        CarryReceipts(evening,last,opening);
        var early=Game(last,opening.AddMilliseconds(-1));
        Check(Int(early,"aa_confirmed")==2 && Str(early,"game_date")=="2026-12-31" &&
            Int(early["items"]![1],"confirmed_day_offset")==-1,"keep pre-midnight queue on same service day");
        var fresh=Batch(192,opening);
        CarryReceipts(last,fresh,opening);
        var newTimer=Timer(15,opening);
        Saved(Timer(14,opening.AddMilliseconds(-1)),newTimer,
            Timer(16,opening.AddMilliseconds(-1)) with {Result="failed",Tasks=[]},
            Timer(17,opening) with {Result="stopped",Tasks=[]});
        bytes=File.ReadAllBytes(TimerFile);
        var atReset=Game(fresh,opening);
        Check(Int(atReset,"confirmed")==2 && Int(atReset,"aa_confirmed")==1 && Int(atReset,"timer_confirmed")==1 &&
            Int(atReset,"other_timer_runs")==1 && !Flag(atReset,"limited") &&
            Str(atReset,"since")==Str(atReset,"as_of") && Str(atReset,"game_date")=="2027-01-01" &&
            Str(atReset,"next_reset_at")=="2027-01-02T04:00:00.000+08:00","include exact reset with zero elapsed time");
        Check(Int(Game(fresh,opening,"YoStarJP"),"confirmed")==4 &&
            Int(Game(fresh,opening,"YoStarEN"),"confirmed")==5,"different clocks filter same receipts");
        var crossing=atReset["items"]!.AsArray().Single(row=>Str(row,"source")=="maa_native_timer");
        Check(Int(atReset,"timer_reset_crossings")==1 && Flag(crossing,"crossed_reset") &&
            Str(crossing,"started_at")=="2027-01-01T03:59:59.900+08:00" &&
            Int(Game(fresh,opening,"YoStarJP"),"timer_reset_crossings")==0 &&
            !Json(rolling).Contains("crossed_reset") && ReceiptText(atReset,true).Contains("跨刷新") &&
            ReceiptText(atReset,false).Contains("across reset"),"count a crossing once by the chosen clock, not by task");
        var remote=Game(fresh,opening,"Official",TimeZoneInfo.Utc);
        Check(Str(remote,"since")=="2026-12-31T20:00:00.000+00:00" && Str(remote,"server_offset")=="+08:00" &&
            Str(remote,"game_date")=="2027-01-01" && Int(remote,"confirmed")==2 &&
            !Json(remote).Contains("PRIVATE") && !Json(remote).Contains(newTimer.ProfileKey) &&
            ReceiptText(remote,true).Contains("下次刷新") && ReceiptText(remote,false).Contains("Game day") &&
            bytes.SequenceEqual(File.ReadAllBytes(TimerFile)),"display local dates and protect private data");
        File.Delete(TimerFile);
        Console.WriteLine("Game day: all six reference clocks, cross-year midnight, exact 04:00 and independent receipts OK");

        // 03:10 in China and 04:10 in Korea. Both profiles have a local
        // timer receipt at 02:59, but only one is still in that game day.
        var compareAt=opening.AddMinutes(-50);
        string keyA=DiagnosticHash("A"),keyB=DiagnosticHash("B");
        var savedRows=new Archive([
            new(198.ToString("x32"),1,opening.AddHours(-4).AddMinutes(-2),new("profiles",keyA,"StartUp,Award")),
            new(198.ToString("x32"),2,opening.AddHours(-4).AddMinutes(-1),new("profiles",keyB,"Fight")),
            new(199.ToString("x32"),1,opening.AddHours(-1),new("profiles",keyB,"")),
            new(200.ToString("x32"),1,compareAt,new("profiles",keyB,"StartUp"))
        ],null);
        var history=new Obj { ["state"]="idle",["prior_receipts"]=new Obj { ["version"]=1,
            ["data"]=JsonSerializer.SerializeToNode(savedRows), ["checksum"]=DiagnosticHash(JsonSerializer.Serialize(savedRows)) } };
        Obj PlanRow(string name,string client)=>new() { ["profile"]=name,["client"]=client,
            ["tasks"]=new Arr("StartUp","Award","Fight"),["combat"]=new Arr() };
        Obj CompareProfiles(bool timers)
        {
            var review=new Obj { ["items"]=new Arr(PlanRow("A","Official"),PlanRow("B","YoStarKR"),PlanRow("C","unknown")) };
            AttachReceiptReview(history,review,timers,compareAt,localZone);
            return review;
        }
        var earlyTimer=Timer(21,opening.AddMinutes(-61));
        Saved(earlyTimer with { ProfileKey=keyA },
            Timer(22,opening.AddMinutes(-61)) with { ProfileKey=keyB },
            Timer(23,compareAt) with { ProfileKey=keyB,Tasks=[],Result="failed" });
        var unchanged=Json(history);
        bytes=File.ReadAllBytes(TimerFile);
        var mixed=CompareProfiles(true);
        var firstClock=mixed["items"]![0]!["game_day"]!;
        var secondClock=mixed["items"]![1]!["game_day"]!;
        Check(Int(mixed["today"],"matching_profiles")==2 && Int(mixed["game_day"],"matching_profiles")==1 &&
            Int(mixed["game_day"],"unknown_profiles")==1 && Int(mixed["game_day"],"unavailable_profiles")==1 &&
            mixed["items"]![2]!["game_day"]==null && Str(firstClock,"game_date")=="2026-12-31" &&
            Str(secondClock,"game_date")=="2027-01-01","profile comparisons follow each server and preserve the local summary");
        Check(firstClock["sources"]!.AsArray().Count==2 &&
            ReviewValues(firstClock["sources"]![0]!["matching_tasks"]).SequenceEqual(new[]{"Award"}) &&
            Int(firstClock["sources"]![0],"last_match_day_offset")==-1 &&
            Str(firstClock["sources"]![1],"source")=="maa_native_timer" &&
            secondClock["sources"]!.AsArray().Count==1 && Int(secondClock["sources"]![0],"unknown")==1 &&
            Int(secondClock["sources"]![0],"count")==0,"unknown detail and wake-only receipt cannot prove a match");
        var rendered=new Obj {["ok"]=true,["scope"]="profiles",["review"]=mixed};
        var bothText=ReviewText(rendered,true);
        Check(bothText.Contains("刷新后有 1 份") && bothText.Contains("本机今天另有刷新前") &&
            bothText.Contains("参考服未知") && bothText.Contains("YoStarKR") && bothText.Contains("昨天") &&
            ReviewText(rendered,false).Contains("before reset"),"mixed clocks clearly distinguish pre-reset receipts");
        var tail=CompareProfiles(false);
        Check(!Flag(tail["game_day"],"includes_native_timers") && !Json(tail).Contains("maa_native_timer") &&
            Int(tail["game_day"],"matching_profiles")==1 && Json(history)==unchanged &&
            !Json(mixed).Contains(keyA) && bytes.SequenceEqual(File.ReadAllBytes(TimerFile)),"continuation uses its own timer interval");
        var exactStart=opening.AddDays(-1).ToUnixTimeMilliseconds();
        var spanTimer=earlyTimer with { Start=exactStart-1, ProfileKey=keyA };
        Saved(spanTimer,spanTimer,Timer(24,compareAt) with {Start=exactStart,ProfileKey=keyA,Tasks=["Award"]},
            Timer(25,compareAt) with {Start=exactStart-1,ProfileKey=keyA,Tasks=["StartUp"]},
            Timer(26,compareAt) with {Start=exactStart-1,ProfileKey=keyA,Tasks=[],Result="failed"});
        var withSpans=CompareProfiles(true);
        var detail=withSpans["items"]![0]!["game_day"]!["sources"]![1]!;
        Check(Int(detail,"count")==2 && Int(detail,"reset_crossings")==1 &&
            ReviewValues(detail["crossing_tasks"]).SequenceEqual(new[]{"Fight"}) &&
            !Json(withSpans["items"]![0]!["today"]!).Contains("reset_crossings") &&
            !Json(CompareProfiles(false)).Contains("reset_crossings"),"crossing types are a subset of matching completed timers");
        var advisory=ReviewText(new Obj {["ok"]=true,["scope"]="profiles",["review"]=withSpans},true);
        Check(advisory.Contains("1 份定时回执跨刷新") && advisory.Contains("核对「作战」的执行时间"),
            "do not date individual tasks in a crossing queue");
        File.Delete(TimerFile);
        Console.WriteLine("Profile review: same snapshot, distinct game days, local compatibility, missing detail and continuation OK");
        var span=GameClock.PreviewWindow(mixed)!;
        Check(span.Start==opening.AddHours(-1) && span.End==opening && span.Contains(compareAt) &&
            !span.Contains(span.Start.AddTicks(-1)) && !span.Contains(opening) &&
            !Flag(mixed["game_day"],"reset_during_review"),"intersection of mixed client dates");
        var near=new Obj { ["items"]=new Arr(PlanRow("A","Official"),PlanRow("B","YoStarKR")) };
        AttachReceiptReview(history,near,true,opening.AddMinutes(-15),localZone);
        Check(Flag(near["game_day"],"reset_during_review") && Str(near["game_day"],"next_reset_at")=="2027-01-01T04:00:00.000+08:00" &&
            ReviewText(new Obj {["ok"]=true,["scope"]="profiles",["review"]=near},true).Contains("临近刷新"),
            "warn when the first reset falls in the preview lifetime");
        var cache=new ReviewWindow<ReviewedPlan>(ReviewLifetime,3);
        var stamp=new ReviewedPlan("","selection","target","",0);
        Check(stamp.SameDay(DateTimeOffset.UnixEpoch) && GameClock.PreviewWindow(new Obj())==null,
            "no game-day expiry for a preview without receipt comparisons");
        var realNow=DateTimeOffset.UtcNow;
        foreach (var stale in new[] {
            new ServiceDay.Interval(realNow.AddHours(-2),realNow.AddHours(-1)),
            new ServiceDay.Interval(realNow.AddHours(1),realNow.AddHours(2)) })
        {
            var oldStamp=stamp with {Dates=stale};
            var ticket=cache.Add(oldStamp);
            var request=new Obj {["plan_id"]=ticket};
            var submitted=new Obj {["plan_submission"]=SubmissionMark(ticket),["id"]="submitted",["state"]="completed"};
            Check(Str(MatchReview(submitted,request,ticket,cache,out _),"code")=="PLAN_SUBMITTED",
                "known prior submission must win over expiry");
            var changed=MatchReview(new Obj(),request,ticket,cache,out _);
            Check(Str(changed,"code")=="PLAN_CHANGED" && Str(changed,"reason")=="game_day_changed" &&
                Str(changed,"next_action")=="preview_again" && cache.Read(ticket)==null &&
                HumanFailure("start",changed!).Contains("game day"),"stale clock consumes ticket before validation");
            var otherTicket=cache.Add(oldStamp);
            Check(Str(ConsumeReview(otherTicket,cache,oldStamp),"reason")=="game_day_changed" &&
                Str(ConsumeReview(otherTicket,cache,oldStamp),"code")=="PLAN_EXPIRED",
                "expiry during validation prevents the final write and is one-shot");
        }
        var inDate=stamp with {Dates=new(realNow.AddHours(-1),realNow.AddHours(1))};
        var freshTicket=cache.Add(inDate);
        Check(ConsumeReview(freshTicket,cache,inDate)==null && cache.Read(freshTicket)==null,"active date accepts exactly once");
        Console.WriteLine("Day change: mixed-client expiry, clock rollback, duplicate precedence, commit-time validation OK");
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
        Check(Flag(Invoke("status",new Obj { ["view"]="game_day",["client"]="Official" }),"ok") &&
            File.ReadAllBytes(Job).SequenceEqual(before),"game day cannot change a detached worker");
        File.Delete(Job);
        Console.WriteLine("AA# receipts: local dates, 128-item limit, expiry, integrity, missing evidence and read-only query OK");
    }
}
