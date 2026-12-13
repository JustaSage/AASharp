// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AASharp;

// Built with the base class library alone. No launcher or task table.
static void Check(bool ok)
{
    if (!ok) throw new InvalidOperationException("Standalone source check failed.");
}

static void CheckReservations()
{
    var pending=new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "one" };
    var first=new KeyReservation<string>(pending,["One","two","TWO"]);
    Check(first.Count==1 && pending.SetEquals(["one","two"]));
    using (var other=new KeyReservation<string>(pending,["two","three"]))
    {
        Check(other.Count==1);
        first.Dispose();
        Check(pending.SetEquals(["one","three"]));
        pending.Add("two");
        first.Dispose();
        Check(pending.SetEquals(["one","two","three"]));
    }
    static IEnumerable<string> Incomplete()
    {
        yield return "never";
        throw new IOException();
    }
    try { using var unused=new KeyReservation<string>(pending,Incomplete()); Check(false); }
    catch (IOException) { }
    Check(pending.SetEquals(["one","two"]));
    var leases=new KeyReservation<string>[64];
    Parallel.For(0,leases.Length,i=>leases[i]=new(pending,["one","same","same"]));
    Check(leases.Sum(lease=>lease.Count)==1);
    Parallel.ForEach(leases,lease=>lease.Dispose());
    Check(pending.SetEquals(["one","two"]));
    Console.WriteLine("Reservations: overlapping callers, duplicate keys, failed input and repeated release passed.");
}
CheckReservations();

static void CheckToolArguments()
{
    var schema=JsonNode.Parse("""
        {"type":"object","required":["kind"],"additionalProperties":false,"properties":{
          "kind":{"type":"string","enum":["inspect","preview"]},
          "labels":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":3,"uniqueItems":true},
          "priority":{"type":"integer","minimum":0,"maximum":4},
          "options":{"type":"object","minProperties":1},
          "ready":{"type":"boolean"},
          "key":{"type":"string","pattern":"ascii"}}}
        """)!.AsObject();
    string original=schema.ToJsonString();
    ToolArguments.Issue? CheckShape(string input)
    {
        var request=JsonNode.Parse(input);
        string? prior=request?.ToJsonString();
        var error=ToolArguments.Check(schema,request,(pattern,value)=>pattern=="ascii" && value.All(char.IsAscii));
        Check(prior==request?.ToJsonString() && !((error?.ToString()??"").Contains("private")));
        return error;
    }
    Check(CheckShape("""{"kind":"inspect","options":{"private":true},"priority":4,"labels":["A","a","夜"],"ready":false}""")==null);
    Check(CheckShape("""{"kind":"preview","priority":0,"key":"id"}""")==null);
    var hint=CheckShape("""{"kind":"private"}""")!;
    Check(hint is {Path:"$.kind",Rule:"enum"} && hint.Expected.AsArray().Count==2);
    hint.Expected.AsArray().Clear();
    Check(CheckShape("""{"kind":"inspect","private":1}""") is {Path:"$",Rule:"additionalProperties"});
    Check(CheckShape("""{"kind":"inspect","labels":["private","\u0070rivate"]}""") is {Path:"$.labels[1]",Rule:"uniqueItems"});
    Check(CheckShape("""{"kind":"inspect","labels":["ok",null]}""") is {Path:"$.labels[1]",Rule:"type"});
    Check(CheckShape("""{"kind":"inspect","labels":[]}""")?.Rule=="minItems");
    Check(CheckShape("""{"kind":"inspect","labels":["a","b","c","d"]}""")?.Rule=="maxItems");
    Check(CheckShape("""{"kind":"inspect","options":{}}""")?.Rule=="minProperties");
    Check(CheckShape("""{"kind":"inspect","priority":-1}""")?.Rule=="minimum");
    Check(CheckShape("""{"kind":"inspect","priority":5}""")?.Rule=="maximum");
    Check(CheckShape("""{"kind":"inspect","priority":0.1}""")?.Rule=="type");
    Check(CheckShape("""{"kind":"inspect","priority":9223372036854775808}""")?.Rule=="type");
    Check(CheckShape("""{"kind":"inspect","ready":"false"}""") is {Path:"$.ready",Rule:"type"});
    Check(CheckShape("""{"kind":"inspect","key":"非"}""")?.Rule=="pattern");
    Check(CheckShape("{}") is {Path:"$.kind",Rule:"required"} && CheckShape("null")?.Rule=="type");
    Check(original==schema.ToJsonString());
    Console.WriteLine("Tool arguments: typed constraints, private keys, duplicate strings and immutable schemas checked.");
}
CheckToolArguments();

// Display order stays put. Removing the middle selection renumbers those after it.
static void CheckSelectionOrder()
{
    var order=new SelectionOrder(["Alpha","Beta","夜班_2"]);
    var rows=order.Options;
    int changes=0,first=0,last=0;
    rows[0].PropertyChanged+=(_,_)=>first++;
    rows[2].PropertyChanged+=(_,_)=>last++;
    order.Changed+=(_,_)=>{
        changes++;
        Check(rows.Where(c=>c.Selected).OrderBy(c=>c.Position).Select(c=>c.Position)
            .SequenceEqual(Enumerable.Range(1,order.Count)));
        Check(order.Matches(rows.Where(c=>c.Selected).OrderBy(c=>c.Position).Select(c=>c.Name)));
    };
    Check(order.Count==0 && rows.All(c=>!c.Selected));
    rows[2].Selected=rows[1].Selected=false;
    rows[2].Selected=true;
    rows[0].Selected=true;
    rows[1].Selected=true;
    rows[1].Selected=true;
    var saved=order.Snapshot();
    Check(changes==3 && order.Matches(["夜班_2","Alpha","Beta"]) && rows[2].Caption=="1 · 夜班_2");
    rows[0].Selected=false;
    Check(rows[1].Position==2 && rows[0].Position==0 && rows[0].Caption=="Alpha");
    rows[0].Selected=true;
    Check(order.Matches(["夜班_2","Beta","Alpha"]) && !order.Matches(saved) && saved[1]=="Alpha");
    saved[0]="other";
    Check(rows[2].Name=="夜班_2" && changes==5 && first==3 && last==1);
    order.Clear();
    order.Clear();
    Check(changes==6 && order.Count==0 && !rows.Any(c=>c.Selected) && first==4 && last==2);
    foreach (string bad in new[]{"A"," ",""})
    {
        try { _=new SelectionOrder(["A",bad]); Check(false); }
        catch (ArgumentException) { }
    }
}
CheckSelectionOrder();

static void CheckLatestSnapshot()
{
    var view=new LatestSnapshot<int,string>();
    var first=view.Offer(1,"initial")!;
    Check(view.Offer(1,"unchanged")==null);
    for (int i=2;i<=1000;i++) Check(view.Offer(i,i.ToString())==null);
    Check(!view.Finish(first,out var next) && next is {Key:1000,Input:"1000"});
    Check(!view.Finish(first,out var duplicate) && duplicate==null);
    Check(view.Finish(next!,out var more) && more==null);
    Check(view.Offer(1000,"still unchanged")==null);
    var forced=view.Offer(1000,"manual",force:true)!;
    Check(view.Offer(1000,"newer",force:true)==null);
    Check(!view.Finish(forced,out next) && next?.Input=="newer");
    Check(view.Offer(42,"pending")==null);
    view.Reset();
    var reopened=view.Offer(1000,"new instance")!;
    Check(!view.Finish(next!,out more) && more==null);
    Check(view.Finish(reopened,out more) && more==null);
    var old=view.Offer(5,"old")!;
    Check(view.Offer(6,"unused")==null && view.Offer(5,"replacement")==null);
    Check(!view.Finish(old,out next) && next?.Input=="replacement");
    Check(view.Finish(next!,out more) && more==null);
}
CheckLatestSnapshot();

static async Task CheckTransfer()
{
    // An archive can be resumed only after the caller has pinned its size and digest.
    byte[] bytes=Encoding.UTF8.GetBytes("one immutable release");
    string pin=Convert.ToHexString(SHA256.HashData(bytes));
    var source=new Uri("https://download.invalid/archive.zip");
    using var scratch=new MemoryStream();
    var events=new List<VerifiedTransfer.Update>();
    var ranges=new List<long>();
    var replies=new Queue<HttpResponseMessage>();
    using var client=new HttpClient(new OfflineReplies(request=>{
        Check(request.Method==HttpMethod.Get && request.RequestUri==source);
        var range=request.Headers.Range?.Ranges.Single();
        Check(range==null || range.To==bytes.Length-1);
        ranges.Add(range?.From ?? 0);
        return replies.Dequeue();
    }));
    void Answer(byte[] data,int? from=null,int? size=null,HttpStatusCode? status=null)
    {
        var content=new ByteArrayContent(data);
        if (from is {} start)
            content.Headers.ContentRange=new ContentRangeHeaderValue(start,start+data.Length-1,size ?? bytes.Length);
        replies.Enqueue(new(status ?? (from==null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)){Content=content});
    }
    Task Get(Action<VerifiedTransfer.Update>? observe=null,CancellationToken token=default)=>
        VerifiedTransfer.FetchAsync(client,source,scratch,bytes.Length,pin,observe ?? events.Add,token);
    static async Task Fails<T>(Task attempt) where T:Exception
    {
        try { await attempt; } catch(T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
    void Reset(byte[] prefix)
    {
        scratch.SetLength(0);
        scratch.Write(prefix);
        ranges.Clear();
        events.Clear();
    }
    Answer(bytes[..4]);
    replies.Peek().Content.Headers.ContentLength=bytes.Length;
    await Fails<EndOfStreamException>(Get());
    Check(scratch.ToArray().SequenceEqual(bytes[..4]) && events.All(x=>x.Stage!=VerifiedTransfer.Phase.Verified));
    Answer(bytes[4..8],4);
    Answer(bytes[8..],8);
    await Get();
    Check(ranges.SequenceEqual(new long[]{0,4,8}) && scratch.Position==0 && scratch.ToArray().SequenceEqual(bytes));
    Check(events[^1] is {Stage:VerifiedTransfer.Phase.Verified,Reused:4});
    await Get(); // No HTTP when the complete cached file still matches.
    Check(ranges.Count==3 && events[^1].Reused==bytes.Length);

    Reset(bytes[..4]);
    Answer(bytes); // The server ignored Range.
    await Get();
    Check(ranges.Single()==4 && events[^1].Reused==0 && scratch.ToArray().SequenceEqual(bytes));
    Reset(bytes[..9]);
    Answer(bytes[..3]); // Ignored Range followed by another interruption.
    replies.Peek().Content.Headers.ContentLength=bytes.Length;
    await Fails<EndOfStreamException>(Get());
    Check(scratch.ToArray().SequenceEqual(bytes[..9]));
    Answer(bytes);
    await Get();
    Check(ranges.SequenceEqual(new long[]{9,9}) && events[^1].Reused==0 && scratch.ToArray().SequenceEqual(bytes));
    Reset(new byte[9]);
    Answer(bytes[..3]); // The new full response disagrees with the saved bytes.
    replies.Peek().Content.Headers.ContentLength=bytes.Length;
    await Fails<EndOfStreamException>(Get());
    Check(scratch.ToArray().SequenceEqual(bytes[..3]));
    Reset(bytes[..4]);
    Answer([],status:HttpStatusCode.RequestedRangeNotSatisfiable);
    Answer(bytes);
    await Get();
    Check(ranges.SequenceEqual(new long[]{4,0}) && events[^1].Reused==0);

    foreach (var tampered in new[]{bytes[..4],bytes.ToArray()})
    {
        tampered[0]^=1;
        Reset(tampered);
        if (tampered.Length<bytes.Length) Answer(bytes[4..],4);
        Answer(bytes);
        await Get();
        Check(scratch.ToArray().SequenceEqual(bytes) && ranges.Count(n=>n==0)==1 && events[^1].Reused==0);
    }
    Reset([]);
    Answer(new byte[bytes.Length]);
    await Fails<InvalidDataException>(Get());
    Check(scratch.Length==0 && ranges.Count==1);

    Reset(bytes[..4]);
    Answer(bytes[3..],3);
    await Fails<InvalidDataException>(Get());
    Answer(bytes[4..],4,bytes.Length+1);
    await Fails<InvalidDataException>(Get());
    Answer(bytes[4..],4);
    replies.Peek().Content.Headers.ContentEncoding.Add("gzip");
    await Fails<InvalidDataException>(Get());
    Answer(bytes[..3]);
    await Fails<InvalidDataException>(Get());
    Answer([],status:HttpStatusCode.Forbidden);
    await Fails<HttpRequestException>(Get());
    Check(scratch.ToArray().SequenceEqual(bytes[..4]) && ranges.Count==5 && ranges.All(n=>n==4));
    Answer(bytes[4..],4);
    Check(replies.Peek().Content.Headers.TryAddWithoutValidation("Content-Range","bytes 3-4/5"));
    await Fails<InvalidDataException>(Get());
    Answer(bytes[4..],4);
    replies.Peek().Content.Headers.ContentRange=new ContentRangeHeaderValue(4,5,bytes.Length);
    replies.Peek().Content.Headers.ContentLength=null;
    await Fails<InvalidDataException>(Get());
    Check(scratch.ToArray().SequenceEqual(bytes[..4]));
    using var beforeConnect=new CancellationTokenSource();
    int count=ranges.Count;
    await Fails<OperationCanceledException>(Get(_=>beforeConnect.Cancel(),beforeConnect.Token));
    Check(ranges.Count==count);
    using var cancel=new CancellationTokenSource();
    Answer(bytes[4..9],4);
    await Fails<OperationCanceledException>(Get(p=>{
        if (p.Stage==VerifiedTransfer.Phase.Downloading) cancel.Cancel();
    },cancel.Token));
    Check(scratch.ToArray().SequenceEqual(bytes[..9]));
    Answer(bytes[9..],9);
    replies.Peek().Content.Headers.ContentLength=null;
    await Get();
    Check(ranges[^1]==9 && events[^1].Reused==9 && replies.Count==0);
    var clock=new TransferClock();
    TimeSpan limit=TimeSpan.FromSeconds(90);
    Task Timed(Action<VerifiedTransfer.Update>? observer=null,CancellationToken token=default)=>
        VerifiedTransfer.FetchAsync(client,source,scratch,bytes.Length,pin,limit,observer,clock,token);
    Reset([]);
    replies.Enqueue(new(HttpStatusCode.OK){Content=new StreamContent(new SlowBody(bytes,clock))});
    await Timed(update=>{
        if (update.Stage==VerifiedTransfer.Phase.Verifying) clock.Advance(600);
    });
    Check(scratch.ToArray().SequenceEqual(bytes) && clock.Seconds>1200 && ranges.Single()==0);
    Reset([]);
    replies.Enqueue(new(HttpStatusCode.OK){Content=new StreamContent(new SlowBody(bytes,clock,stallAt:4))});
    await Fails<TimeoutException>(Timed());
    Check(scratch.ToArray().SequenceEqual(bytes[..4]));
    Answer(bytes[4..],4);
    await Timed();
    Check(ranges.SequenceEqual(new long[]{0,4}) && scratch.ToArray().SequenceEqual(bytes));
    Reset([]);
    using var abort=new CancellationTokenSource();
    await Fails<OperationCanceledException>(Timed(_=>abort.Cancel(),abort.Token));
    Check(ranges.Count==0 && replies.Count==0);
    Console.WriteLine("Virtual time: continued beyond ten minutes, timed out on a 91-second stall and resumed; manual cancellation remained distinct.");
    Console.WriteLine("Resumable downloads: interruption, cancellation, ranges, ignored Range, cached file and digest checks passed.");
}
await CheckTransfer();

static async Task CheckMcpProgress()
{
    foreach (JsonNode token in new JsonNode[]{JsonValue.Create(0),JsonValue.Create("安装 1")})
    {
        var clock=new TransferClock();
        var sent=new List<JsonObject>();
        var progress=new McpProgress(token,sent.Add,clock);
        Check(progress.Report("download","10%"));
        Check(!progress.Report("download","11%"));
        Check(progress.Report("verify","Checking"));
        Check(!progress.Report("download","12%"));
        clock.Advance(1);
        Check(!progress.Report("verify","Checking"));
        Check(progress.Report("unpack","1 of 5 files"));
        await progress.DisposeAsync();
        Check(sent.Count==3 && !progress.Report("done","Late notification"));
        for (int i=0;i<sent.Count;i++)
        {
            var data=sent[i]["params"]!.AsObject();
            Check(sent[i]["method"]!.GetValue<string>()=="notifications/progress" &&
                !sent[i].ContainsKey("id") && !data.ContainsKey("total") &&
                JsonNode.DeepEquals(data["progressToken"],token) && data["progress"]!.GetValue<long>()==i+1);
        }
    }
    Check(!McpProgress.IsToken(null) && !McpProgress.IsToken(new JsonObject()) &&
        !McpProgress.IsToken(JsonValue.Create(true)) && !McpProgress.IsToken(JsonValue.Create(1.25)));
    using var started=new ManualResetEventSlim();
    using var release=new ManualResetEventSlim();
    var clock2=new TransferClock();
    var delivered=new List<string>();
    var slow=new McpProgress("slow",note=>{
        started.Set();
        if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("blocked producer");
        delivered.Add(note["params"]!["message"]!.GetValue<string>());
    },clock2);
    try
    {
        Check(slow.Report("a","start") && started.Wait(TimeSpan.FromSeconds(5)));
        for (int n=1;n<=100;n++)
        {
            clock2.Advance(1);
            Check(slow.Report("a",$"row {n}"));
        }
    }
    finally { release.Set(); }
    await slow.DisposeAsync();
    Check(delivered.Count==9 && delivered[0]=="start" && delivered[1]=="row 93" && delivered[^1]=="row 100");
    using var cancel=new CancellationTokenSource();
    cancel.Cancel();
    await using var dropped=new McpProgress("cancel",_=>throw new Exception("late update"),cancellationToken:cancel.Token);
    Check(!dropped.Report("a","cancelled"));
    Console.WriteLine("MCP progress: token types, increasing sequence, throttling, slow output, finalization and cancellation passed.");
}
await CheckMcpProgress();

// Two in-memory streams exercise the complete exchange, without launching a server.
static async Task CheckRpc()
{
    const string first = """{"jsonrpc":"2.0","id":1,"result":{"text":"连接正常"}}""";
    const string second = """{"jsonrpc":"2.0","id":2,"result":{"count":2}}""";
    using var sent=new MemoryStream();
    using var answers=new MemoryStream(Encoding.UTF8.GetBytes(first+"\r\n"+second+"\n"));
    var rpc=new JsonLineRpc(answers,sent);
    var parameters=new JsonObject { ["value"]="one\ntwo" };
    var response=await rpc.CallAsync("read",parameters,default);
    Check(response["text"]!.GetValue<string>()=="连接正常");
    await rpc.NotifyAsync("ready",parameters,default);
    Check((await rpc.CallAsync("list",new(),default))["count"]!.GetValue<int>()==2);
    await rpc.ExpectEofAsync(default);
    var lines=Encoding.UTF8.GetString(sent.ToArray()).Split('\n');
    Check(lines.Length==4 && lines[3]=="" && parameters.Parent==null);
    Check(JsonNode.Parse(lines[0])!["params"]!["value"]!.GetValue<string>()=="one\ntwo");
    Check(!JsonNode.Parse(lines[1])!.AsObject().ContainsKey("id") && JsonNode.Parse(lines[2])!["id"]!.GetValue<int>()==2);

    static async Task Reject(byte[] wire)
    {
        using var stream=new MemoryStream(wire);
        var bad=new JsonLineRpc(stream,Stream.Null,128);
        try { await bad.CallAsync("test",new(),default); Check(false); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { }
        bool refused=false;
        try { await bad.NotifyAsync("do_not_send",new(),default); }
        catch (InvalidOperationException) { refused=true; }
        Check(refused);
    }
    foreach (string invalid in new[] {
        first, first.Replace("\"id\":1","\"id\":1,\"id\":1")+"\n", second+"\n",
        first.Replace("2.0","1.0")+"\n",first.Replace("\"id\":1","\"id\":\"1\"")+"\n",
        first.Replace("\"text\":","\"text\":true,\"text\":")+"\n",
        first.Replace("\"result\":","\"error\":null,\"result\":")+"\n",
        new string(' ',128)+first+"\n", "not JSON\n","[]\n" })
        await Reject(Encoding.UTF8.GetBytes(invalid));
    var broken=Encoding.UTF8.GetBytes(first+"\n");
    broken[Array.FindIndex(broken,b=>b>=128)]=0xff;
    await Reject(broken);
    const string note = """{"jsonrpc":"2.0","method":"progress","params":{}}"""+"\n";
    using var mixed=new MemoryStream(Encoding.UTF8.GetBytes(note+first+"\n"+note));
    rpc=new JsonLineRpc(mixed,Stream.Null,ignoreNotification:"progress");
    Check((await rpc.CallAsync("read",new(),default))["text"]!.GetValue<string>()=="连接正常");
    await rpc.ExpectEofAsync(default);
    foreach (var invalid in new[] { note.Replace("\"params\"", "\"id\":null,\"params\""),
                                    note.Replace("progress","other"),string.Concat(Enumerable.Repeat(note,33)) })
    {
        using var noise=new MemoryStream(Encoding.UTF8.GetBytes(invalid+first+"\n"));
        try { await new JsonLineRpc(noise,Stream.Null,ignoreNotification:"progress").CallAsync("read",new(),default); Check(false); }
        catch (InvalidDataException) { }
    }
    using var extra=new MemoryStream(Encoding.UTF8.GetBytes(first+"\nextra\n"));
    rpc=new JsonLineRpc(extra,Stream.Null);
    await rpc.CallAsync("read",new(),default);
    try { await rpc.ExpectEofAsync(default); Check(false); }
    catch (InvalidDataException) { }
    try { await new JsonLineRpc(Stream.Null,Stream.Null).CallAsync("read",new(),new CancellationToken(true)); Check(false); }
    catch (OperationCanceledException) { }
    // The multibyte value straddles the internal read buffer.
    string split=first.Replace("连接正常",new string('x',8191-first.IndexOf("连接正常",StringComparison.Ordinal))+"界");
    using var chunked=new MemoryStream(Encoding.UTF8.GetBytes(split+"\n"));
    rpc=new JsonLineRpc(chunked,Stream.Null,Encoding.UTF8.GetByteCount(split));
    Check((await rpc.CallAsync("read",new(),default))["text"]!.GetValue<string>().EndsWith('界'));
    Console.WriteLine("UTF-8 JSON-RPC replies, byte limits, cancellation and EOF checked.");
}
await CheckRpc();

// Stable archives for source text. Comparison never opens the candidate as a ZIP.
var bundle=SourceZip.Create(new Dictionary<string,byte[]> {
    ["doc/指南.md"]="你好\r\n"u8.ToArray(), ["first.txt"]="one\r\ntwo"u8.ToArray() });
var same=SourceZip.Create(new Dictionary<string,byte[]> {
    ["first.txt"]="one\ntwo"u8.ToArray(), ["doc/指南.md"]="你好\n"u8.ToArray() });
Check(bundle.SequenceEqual(same) && SourceZip.Matches(new MemoryStream(same),bundle));
Check(!SourceZip.Matches(new MemoryStream(same[..^1]),bundle));
Check(!SourceZip.Matches(new MemoryStream([..same,0]),bundle));
using (var checkZip=new ZipArchive(new MemoryStream(bundle)))
{
    Check(checkZip.Entries.Count==2 && checkZip.Entries[0].FullName=="doc/指南.md");
    using var text=new StreamReader(checkZip.Entries[0].Open(),Encoding.UTF8);
    Check(text.ReadToEnd()=="你好\n");
}
foreach (string bad in new[]{"../x","/x","x\\y","x/./y","a:b","two//files","name."})
{
    try { SourceZip.Create(new Dictionary<string,byte[]> { [bad]=[] }); Check(false); }
    catch (ArgumentException) { }
}
try { SourceZip.Create(new Dictionary<string,byte[]> { ["a.txt"]=[],["A.txt"]=[] }); Check(false); }
catch (ArgumentException) { }
try { SourceZip.Create(new Dictionary<string,byte[]> { ["bad.txt"]=[0xff] }); Check(false); }
catch (DecoderFallbackException) { }

Check(AccountNames.Validate([" １２３****４５６７ "], "Official").Single()=="123****4567");
Check(AccountNames.Selectors(["alpha***@example.org","beta***@example.org"],"txwy")
    .SequenceEqual(["alpha","beta"]));
try
{
    AccountNames.Validate(["abc","xabc"],"Bilibili");
    throw new Exception("Ambiguous login should have been rejected.");
}
catch (InvalidOperationException) { }

// Compare selectors only within a common device and client. Results are
// position pairs, so a report can identify collisions without login values.
var overlaps=QueueReview.Conflicts([
    ("server","device","abc"),
    ("server","device","ＡＢＣ＊"),
    ("server","another","abc"),
    ("other","device","abc"),
    ("server","device","")
]).ToArray();
Check(overlaps.Length==1 && overlaps[0]==(0,1));
var sample=new JsonObject {
    ["UseMedicine"]=false, ["UseStone"]=true, ["UseExpiringMedicine"]=false,
    ["PlanList"]=new JsonArray(new JsonObject {
        ["UseMedicine"]=true, ["MedicineCount"]=1, ["UseStone"]=true, ["StoneCount"]=2
    })
};
Check(QueueReview.Permissions("DepotMaintain",sample).SequenceEqual(["stone"]));
sample["UseExpiringMedicine"]=true;
Check(QueueReview.Permissions("DepotMaintain",sample).SequenceEqual(["medicine","stone"]));
sample.Remove("PlanList");
try
{
    QueueReview.Permissions("DepotMaintain",sample);
    throw new Exception("Missing plan data must not be treated as free.");
}
catch (QueueReview.DepotUnavailableException) { }
var combat=new JsonObject {
    ["StagePlan"]=new JsonArray("1-7"), ["TimesLimit"]=3, ["EnableTimesLimit"]=true,
    ["Series"]=2, ["UseMedicine"]=null, ["UseStone"]=false
};
Check(QueueReview.Combat(combat)["uneven_series"]!.GetValue<bool>());
Check(QueueReview.Permissions("Fight",combat).SequenceEqual(["medicine"]));
combat["TimesLimit"]=int.MaxValue;
Check(QueueReview.Combat(combat)["times_limit"]==null);

var evening=new DateTime(2026,12,31,23,52,0);
var day=DailyTimeline.Project([new(2,new TimeOnly(0,1),"A"),new(1,new TimeOnly(0,2),"B")],evening,"A",2);
Check(day[0].StartAt.Date==evening.Date.AddDays(1) && day[0].Mismatch && day[0].ActiveAtStart=="B");
Check(day[1].PrepareAt==evening.Date.AddDays(1) && !day[1].Mismatch);
var midnight=new DateTime(2027,1,1,0,0,0);
var overlap=DailyTimeline.Project([new(1,new TimeOnly(0,1),"B"),new(2,new TimeOnly(23,59))],midnight,"A",2);
Check(overlap[0].MissedPreparation && overlap[1].StartPreemptedBy==1);
var once=DailyTimeline.Project([new(1,new TimeOnly(0,1),"B",Repeats:false),new(2,new TimeOnly(23,59))],midnight,"A",2);
Check(once[1].StartPreemptedBy==null);

var title=WindowLabels.FormatTitle("Custom - MAA (Test) - v1.0 (已注入)");
Check(title=="MAA with AA# - Custom (Test) - v1.0" && WindowLabels.FormatTitle(title)==title);
Check(WindowLabels.FormatTray("Test (已注入)")=="Test with AA#");
Check(WindowLabels.FormatTray("Test with AA#")=="Test with AA#");

var watch=new ResourceWatch();
var start=DateTimeOffset.UnixEpoch;
var pending=new ResourceView(start,"GitHub",true,false,true);
var installed=pending with { Pending=false };
watch.OnStartup(installed,checkOnStartup:true,afterUpgrade:true);
Check(!watch.TryBeginUpgradeCheck(installed,true,true,idle:false));
Check(watch.TryBeginUpgradeCheck(installed,true,true,idle:true));
Check(!watch.Observe(installed,start,true) && watch.State=="checking");
watch.EndUpgradeCheck();
Check(!watch.TryBeginUpgradeCheck(installed,true,true,idle:true));
Check(!watch.Observe(pending,start,true));
Check(!watch.Observe(pending,start.AddSeconds(4),false));
Check(watch.Observe(pending,start.AddSeconds(5),true));
watch.Finished(start.AddSeconds(6));
Check(!watch.Observe(pending with {Pending=false,Version=start.AddDays(1)},start.AddSeconds(7),true));
Check(watch.Report()?["state"]?.GetValue<string>()=="applied");
Check(typeof(AccountNames).Assembly.GetManifestResourceNames().Length==0);
// The first destination finished both operations. A transport timeout on the
// second one leaves it uncertain, even when its first operation was confirmed.
string[][] batch=[["load","save"],["load","save"],["load"]];
RunProgress.Receipt[] prefix=[new(1,"load","a",true),new(1,"save","b",true)];
Check(RunProgress.Observe(true,false,false,"old",null)==RunProgress.Activity.Idle);
Check(RunProgress.Observe(null,false,false,null,null)==RunProgress.Activity.Unavailable);
Check(RunProgress.Observe(false,false,false,"a","a")==RunProgress.Activity.Busy);
Check(RunProgress.Observe(false,true,false,"a","a")==RunProgress.Activity.Running);
Check(RunProgress.Observe(false,true,false,"a","b")==RunProgress.Activity.Unverified);
Check(RunProgress.Observe(false,true,false,null,null)==RunProgress.Activity.Unverified);
Check(RunProgress.Observe(true,true,false,"a",null)==RunProgress.Activity.BetweenSteps);
Check(RunProgress.Observe(null,true,true,"a",null)==RunProgress.Activity.Stopping);
var clean=RunProgress.Assess(batch,[1],prefix,2,"b",false,false,false);
Check(clean is { AtBoundary:true, FirstUnstarted:2 } && clean.Value.State(1)==RunProgress.ItemState.Completed);
Check(RunProgress.Assess(batch,[1],prefix,2,"b",true,false,false) is {AtBoundary:false,Check:2});
Check(RunProgress.Assess(batch,[1],[..prefix,new(2,"load","c",true)],2,"c",false,false,false)
    is {AtBoundary:false,Check:2,FirstUnstarted:3});
Check(RunProgress.Assess(batch,[1],prefix,2,"b",false,true,false) is {AtBoundary:false,Active:2,HasOpenStep:false});
Check(RunProgress.Assess(batch,[1],prefix,2,"b",true,true,false) is {AtBoundary:false,Active:2,HasOpenStep:true});
Check(RunProgress.Assess(batch,[1],prefix,2,"x",false,true,false) is {AtBoundary:false,Active:2,HasOpenStep:true});
Check(RunProgress.Assess(batch,[1],prefix,2,"x",false,false,false) is {AtBoundary:false,Check:2});
Check(RunProgress.Assess(batch,[1],prefix,2,"b",true,false,false) is
    {ReviewStep:{ Operation:"load",Confirmed:0,Reason:RunProgress.Gap.SubmissionUnknown }});
Check(RunProgress.Assess(batch,[1],prefix,2,"x",false,false,false) is
    {ReviewStep:{ Operation:"load",Confirmed:0,Reason:RunProgress.Gap.ResultUnknown }});
RunProgress.Receipt[] half=[..prefix,new(2,"load","c",true)];
Check(RunProgress.Assess(batch,[1],half,2,"c",false,true,false) is {Active:2,HasOpenStep:true});
Check(RunProgress.Assess(batch,[1],half,2,"c",false,false,false) is
    {ReviewStep:{ Operation:"save",Confirmed:1,Reason:RunProgress.Gap.BetweenOperations }});
Check(RunProgress.Assess(batch,[1],half,2,"c",true,false,false) is
    {ReviewStep:{ Operation:"save",Confirmed:1,Reason:RunProgress.Gap.SubmissionUnknown }});
Check(RunProgress.Assess(batch,[1],half,2,"x",false,false,false) is
    {ReviewStep:{ Operation:"save",Confirmed:1,Reason:RunProgress.Gap.ResultUnknown }});
Check(RunProgress.Assess(batch,[1],half,2,"x",false,true,false) is {Active:2,ReviewStep:null});
RunProgress.Receipt[] notCommitted=[..half,new(2,"save","d",true)];
Check(RunProgress.Assess(batch,[1],notCommitted,2,"d",false,false,false) is
    {Check:2,AtBoundary:false,ReviewStep:{ Operation:null,Confirmed:2,Reason:RunProgress.Gap.NotFinalized }});
Check(RunProgress.Assess(batch,[1],notCommitted,2,"d",true,false,false)==null);
Check(RunProgress.Assess(batch,[1],notCommitted,2,"e",false,false,false)==null);
Check(RunProgress.Assess(batch,[1],prefix,2,"a",false,false,false)==null);
Check(RunProgress.Assess(batch,[2],prefix,2,"b",false,false,false)==null);
Check(RunProgress.Assess(batch,[1],prefix,2,"b",false,false,true)==null);
Check(RunProgress.Assess(batch,[1],[new(1,"load","a",false),prefix[1]],2,"b",false,false,false)==null);
Check(RunProgress.Assess(batch,[1],prefix,1,"b",true,false,false)==null);
Check(RunProgress.Assess([["load"]],[1],[prefix[0]],1,"a",false,false,true)
    is {AtBoundary:false,Completed:1,FirstUnstarted:2});

// The same absolute run can span two dates in one zone and one date in another.
var boundary=new DateTimeOffset(2027,1,1,0,0,0,TimeSpan.FromHours(8));
var east=TimeZoneInfo.CreateCustomTimeZone("East",boundary.Offset,"East","East");
var beforeMidnight=boundary.AddMinutes(-2);
var afterMidnight=boundary.AddMinutes(2);
var split=RunTimeline.Project(beforeMidnight,afterMidnight,
    [boundary.AddSeconds(-1),null,boundary],afterMidnight,east);
Check(split is { SpansDates:true, OffsetChanged:false } && split.First.DayOffset==-1 &&
    split.Checkpoints[0]?.DayOffset==-1 && split.Checkpoints[1]==null && split.Checkpoints[2]?.DayOffset==0);
Check(RunTimeline.Project(beforeMidnight,afterMidnight,[],afterMidnight,TimeZoneInfo.Utc) is {SpansDates:false});
Check(RunTimeline.Project(boundary,null,[],afterMidnight,east) is {Last:null});
Check(RunTimeline.Project(boundary,null,[boundary],afterMidnight,east)==null);
Check(RunTimeline.Project(boundary,afterMidnight,[afterMidnight,boundary],afterMidnight,east)==null);
Check(RunTimeline.Project(boundary,afterMidnight,[beforeMidnight],afterMidnight,east)==null);
Check(RunTimeline.Project(boundary,afterMidnight,[],boundary,east)==null);
Check(RunTimeline.CompareActivity(null,boundary,afterMidnight,afterMidnight)==RunTimeline.Timing.Unknown);
Check(RunTimeline.CompareActivity(boundary,beforeMidnight,null,afterMidnight)==RunTimeline.Timing.Unknown);
Check(RunTimeline.CompareActivity(boundary,beforeMidnight,beforeMidnight,afterMidnight)==RunTimeline.Timing.Before);
Check(RunTimeline.CompareActivity(boundary,beforeMidnight,boundary,afterMidnight)==RunTimeline.Timing.Overlap);
Check(RunTimeline.CompareActivity(boundary,boundary,null,afterMidnight)==RunTimeline.Timing.Overlap);
Check(RunTimeline.CompareActivity(boundary,afterMidnight,null,afterMidnight)==RunTimeline.Timing.After);
Check(RunTimeline.CompareActivity(boundary,afterMidnight,boundary,afterMidnight)==RunTimeline.Timing.Unknown);
Check(RunTimeline.CompareActivity(boundary,afterMidnight,null,boundary)==RunTimeline.Timing.Unknown);
// Synthetic fall-back. 01:15 can occur after 01:45 without the clock evidence being contradictory.
var atTwo=new DateTime(1,1,1,2,0,0);
var rule=TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new(2026,1,1),new(2026,12,31),TimeSpan.FromHours(1),
    TimeZoneInfo.TransitionTime.CreateFixedDateRule(atTwo,3,8),
    TimeZoneInfo.TransitionTime.CreateFixedDateRule(atTwo,11,1));
var seasonal=TimeZoneInfo.CreateCustomTimeZone("Seasonal",TimeSpan.FromHours(-5),"Seasonal","STD","DST",[rule]);
var earlier=new DateTimeOffset(2026,11,1,1,45,0,TimeSpan.FromHours(-4));
var later=earlier.AddMinutes(30);
var fall=RunTimeline.Project(earlier,later,[earlier,later],later,seasonal);
Check(fall is { OffsetChanged:true, SpansDates:false } && fall.First.Local.Minute==45 && fall.Last?.Local.Minute==15);

// Count receipts, not unique names. An exact copy from a handoff counts once.
var morning=new ReceiptBook.Entry<string>("first",1,beforeMidnight,"Shared");
var midnightEntry=new ReceiptBook.Entry<string>("first",2,boundary,"Shared");
var again=new ReceiptBook.Entry<string>("second",1,afterMidnight,"Shared");
var dayReceipts=new[]{morning,midnightEntry,again,again with {When=afterMidnight.ToUniversalTime()}};
var byDate=ReceiptBook.Today(dayReceipts,afterMidnight,east,10);
Check(!byDate.Limited && byDate.Entries.SequenceEqual(new[]{again,midnightEntry}));
Check(ReceiptBook.Today(dayReceipts,afterMidnight,TimeZoneInfo.Utc,10).Entries.Count==3);
var latestOnly=ReceiptBook.Recent(dayReceipts,afterMidnight,TimeSpan.FromMinutes(2),1);
Check(latestOnly.Limited && !latestOnly.Rejected && latestOnly.TruncatedAt==boundary &&
    latestOnly.Entries.Single()==again);
var conflict=ReceiptBook.Today(dayReceipts.Append(midnightEntry with {When=beforeMidnight})
    .Append(morning with {Position=0}).Append(again with {Batch=" "})
    .Append(again with {Batch="future",When=afterMidnight.AddTicks(1)}),afterMidnight,east,10);
Check(conflict.Rejected && conflict.Entries.Single()==again);
Check(!ReceiptBook.Recent(dayReceipts.Append(again with {Detail="Other"}),afterMidnight,
    TimeSpan.Zero,1).Entries.Any());
var fallWindow=ReceiptBook.Today(new[]{morning with {When=earlier},again with {When=later}},later,seasonal,2);
Check(!fallWindow.Limited && fallWindow.Entries[0].When==later && fallWindow.Entries[1].When==earlier);
// The local fall-back day spans 25 hours. A rolling 24-hour filter loses the first receipt.
var longDay=new DateTimeOffset(2026,11,1,23,59,0,TimeSpan.FromHours(-5));
var firstMinute=longDay.AddHours(-24).AddMinutes(-59);
Check(ReceiptBook.Today(new[]{morning with {When=firstMinute}},longDay,seasonal,2).Entries.Count==1);
Check(ReceiptBook.Recent(new[]{morning with {When=firstMinute}},longDay,TimeSpan.FromDays(1),2).Entries.Count==0);

// A service resets once per day on its own clock. The device can cross
// midnight or repeat an hour without changing the service date.
var serviceOffset=TimeSpan.FromMinutes(345);
var resetTime=new TimeOnly(4,15,10).Add(TimeSpan.FromTicks(1));
var resetAt=new DateTimeOffset(2028,3,1,4,15,10,serviceOffset).AddTicks(1);
var beforeReset=ServiceDay.At(resetAt.AddTicks(-1).ToUniversalTime(),serviceOffset,resetTime);
var afterReset=ServiceDay.At(resetAt.ToOffset(TimeSpan.FromHours(-7)),serviceOffset,resetTime);
Check(beforeReset.Date==new DateOnly(2028,2,29) && beforeReset.Next.EqualsExact(resetAt));
Check(afterReset.Date==new DateOnly(2028,3,1) && afterReset.Start.EqualsExact(resetAt));
Check(!beforeReset.Contains(resetAt) && beforeReset.Contains(resetAt.AddTicks(-1)) &&
    afterReset.Contains(resetAt.ToUniversalTime()) && !afterReset.Contains(afterReset.Next));
Check(afterReset.Next-afterReset.Start==TimeSpan.FromDays(1));
Check(afterReset.CompletedAcrossReset(resetAt.AddTicks(-1),resetAt.ToUniversalTime()) &&
    !afterReset.CompletedAcrossReset(resetAt,resetAt.AddTicks(1)) &&
    !afterReset.CompletedAcrossReset(resetAt.AddDays(-2),afterReset.Next) &&
    !afterReset.CompletedAcrossReset(resetAt.AddDays(-1),resetAt.AddTicks(-1)));
var repeatedHour=ServiceDay.At(earlier,TimeSpan.FromHours(-7),new TimeOnly(4,0));
Check(repeatedHour.Contains(later) && repeatedHour.Contains(earlier));
var yearEnd=ServiceDay.At(new DateTimeOffset(2027,1,1,0,0,0,TimeSpan.Zero),TimeSpan.Zero,new TimeOnly(4,0));
Check(yearEnd.Date==new DateOnly(2026,12,31) && yearEnd.Next.Year==2027);
var sharedDate=ServiceDay.CommonWindow([yearEnd, ServiceDay.At(yearEnd.Next.AddMinutes(-5),
    TimeSpan.FromHours(1),new TimeOnly(4,0))]);
Check(sharedDate!=null && sharedDate.Start==yearEnd.Next.AddHours(-1) && sharedDate.End==yearEnd.Next &&
    sharedDate.Contains(sharedDate.Start) && !sharedDate.Contains(sharedDate.Start.AddTicks(-1)) &&
    !sharedDate.Contains(sharedDate.End) && sharedDate.Contains(sharedDate.End.AddTicks(-1)));
Check(ServiceDay.CommonWindow([])==null && ServiceDay.CommonWindow([beforeReset,afterReset])==null);

// A five-item job paused twice. Receipts can arrive out of order and
// another batch can use the same labels. Only the named links are valid.
BatchSequence.Segment[] parts=[new("first",5,2),new("second",3,1)];
BatchSequence.Receipt<string>[] proof=[
    new("unrelated",1,"A"),new("second",1,"C"),new("first",2,"B"),new("first",1,"A")];
var joined=BatchSequence.Join("third","second",new[]{"D","E"},parts,proof,3);
Check(joined is {Total:5} && joined.Earlier.Select(row=>row.Key).SequenceEqual(new[]{"A","B","C"}));
Check(BatchSequence.Join("third","first",new[]{"D","E"},parts,proof,3)==null);
Check(BatchSequence.Join("first","second",new[]{"D","E"},parts,proof,3)==null);
Check(BatchSequence.Join("third","second",new[]{"D","E"},parts,proof,2)==null);
Check(BatchSequence.Join("third","second",new[]{"D","E"},parts,proof.Skip(2),3)==null);
Check(BatchSequence.Join("third","second",new[]{"D","E"},parts,proof.Append(proof[1]),3)==null);
Check(BatchSequence.Join("third","second",new[]{"D","E"},parts,proof.Append(new("second",2,"F")),3)==null);
Check(BatchSequence.Join("third","second",new[]{"a","E"},parts,proof,3,StringComparer.OrdinalIgnoreCase)==null);
Check(BatchSequence.Join("third","second",new[]{"D","D"},parts,proof,3)==null);
Check(BatchSequence.Join("third","second",new[]{"D"},parts,proof,3)==null);
Check(BatchSequence.Join("third","second",new[]{"D","E"},[parts[0],new("second",4,2)],proof,3)==null);
Check(BatchSequence.Join("third","second",new[]{"D","E"},[new("second",int.MaxValue,1)],proof,3)==null);
Console.WriteLine("Batch continuations: linked suffixes, mixed receipts, gaps, duplicates and bounds checked.");
// The scheduler and manual runs can both issue record 7. One bad snapshot
// must neither double count the good source nor pick a winner for record 8.
(string Source,int Number,string Result)[] observations=[
    ("user",7,"done"), ("timer",7,"done"), ("user",7,"done"),
    ("timer",8,"done"), ("timer",8,"stopped")
];
var consistent=ReceiptBook.ConsistentBy(observations,r=>(r.Source,r.Number),
    (a,b)=>a.Result==b.Result,out bool hadConflict);
var independent=ReceiptBook.ConsistentBy(observations.Take(3),r=>(r.Source,r.Number),
    (a,b)=>a.Result==b.Result,out bool rejectedCopy);
Check(!rejectedCopy && independent.SequenceEqual(observations.Take(2)));
Check(hadConflict && consistent.SequenceEqual(observations.Take(2)));
var receiptMatch=ReceiptBook.Compare<string>(["Build","Inspect","Build","Print"],
    [(boundary,["inspect","Build","Build"]),(afterMidnight,["Other"]),(afterMidnight,null),
        (beforeMidnight,["Inspect"])],StringComparer.OrdinalIgnoreCase);
Check(receiptMatch.Matches==2 && receiptMatch.LastMatch==boundary && receiptMatch.MissingDetails==1 &&
    receiptMatch.Common.SequenceEqual(new[]{"Build","Inspect"}));
Check(ReceiptBook.Compare<string>(["A"],[(boundary,["a"]),(boundary,[])]) is
    { Matches:0,LastMatch:null,MissingDetails:0,Common.Count:0 });

// A spring jump can remove a switch without removing the start two minutes later.
var spring=new DateTime(2026,3,8,1,57,50);
var skipped=DailyTimeline.Project([new(1,new(2,58),"B"),new(2,new(3,0),"C")],spring,"A",2,null,seasonal);
Check(skipped[0].StartClock==DailyTimeline.ClockState.Missing && !skipped[0].Mismatch);
Check(skipped[1].PrepareClock==DailyTimeline.ClockState.Missing && skipped[1].Mismatch);
Check(skipped[1].ActiveAtStart=="A" && skipped[1].CompetingStart==null && skipped[0].StartPreemptedBy==null);
var jump=DailyTimeline.Project([new(1,new(2,0),"B"),new(2,new(3,5))],spring,"A",2,null,seasonal);
Check(jump[0].StartClock==DailyTimeline.ClockState.Missing && jump[1].ActiveAtStart=="B");
var afterFallback=TimeZoneInfo.ConvertTime(later,seasonal).DateTime;
// 01:15 after the fall transition follows 01:45 before it in real time.
Check(RunTimeline.CompareActivity(earlier,TimeZoneInfo.ConvertTime(later,seasonal),null,later)==RunTimeline.Timing.After);
var repeated=DailyTimeline.Project([new(1,new(1,35))],afterFallback,"A",2,null,seasonal);
Check(repeated.Count==1 && repeated[0].StartClock==DailyTimeline.ClockState.Ambiguous);
var held=DailyTimeline.Project([new(1,new(1,45),"B"),new(2,new(1,46),"C")],
    afterFallback,"A",2,earlier.DateTime,seasonal);
Check(held[0].StartClock==DailyTimeline.ClockState.Behind && !DailyTimeline.CanMatch(held[0].StartClock));
Check(held[1].PrepareClock==DailyTimeline.ClockState.Behind && held[1].Mismatch && held[1].ActiveAtStart=="A");
Check(DailyTimeline.CheckClock(midnight,midnight.AddSeconds(35),midnight,TimeZoneInfo.Utc)==DailyTimeline.ClockState.Visited);
Check(DailyTimeline.CheckClock(midnight.AddMinutes(1),midnight,midnight,TimeZoneInfo.Utc)==DailyTimeline.ClockState.Open);
// The next intervention may be a configuration change for a later start.
DailyTimeline.Project([new(1,new(0,5)),new(2,new(0,6),"B")],midnight,"A",2,null,null,out var firstAction);
Check(firstAction is {Prepare:true,Slot.Number:2} && firstAction.Value.At==midnight.AddMinutes(4));
DailyTimeline.Project([new(1,new(0,2),"B"),new(2,new(0,0))],midnight,"A",2,midnight,null,out var afterTick);
Check(afterTick is {Prepare:false,Slot.Number:1} && afterTick.Value.At==midnight.AddMinutes(2));
DailyTimeline.Project([new(1,new(0,0),"B")],midnight,"A",2,midnight,null,out var tomorrow);
Check(tomorrow is {Prepare:true} && tomorrow.Value.At==midnight.AddDays(1).AddMinutes(-2) &&
    tomorrow.Value.StartAt==midnight.AddDays(1));
DailyTimeline.Project([new(1,new(0,0),"B",Repeats:false)],midnight,"A",2,midnight,null,out var temporary);
Check(temporary==null);
DailyTimeline.Project([new(1,new(3,0),"B")],spring,"A",2,null,seasonal,out var afterGap);
Check(afterGap is {Prepare:false,Slot.Number:1} && afterGap.Value.At.Hour==3);
DailyTimeline.Project([new(1,new(0,3),ProbeOnly:true),new(2,new(0,1))],midnight,"A",2,null,null,out var probe);
Check(probe is {Prepare:false,Slot.Number:1} && probe.Value.At==midnight.AddMinutes(3));

// A reviewed plan is a one-use copy. A late click cannot submit a different batch.
var readyTail=JsonNode.Parse("""
    {"ok":true,"scope":"profiles","hazards":[],"missing_allow":[],
     "remaining_request":{"scope":"profiles","profiles":["B"],"remaining_from":"run","preserve_inventory":true},
     "review":{"state":"ready","busy":false,"preserve_inventory":true,
       "items":[{"state":"ready","profile":"B","tasks":["StartUp","Award"],"issues":[],"uses":[],"hazards":[],"missing_allow":[]}]}}
    """)!.AsObject();
var confirmation=RemainingReview.FromPlan(readyTail,"run")!;
Check(confirmation.Count==1 && confirmation.Take("run",false)==null && confirmation.Take("run",true)==null);
confirmation=RemainingReview.FromPlan(readyTail,"run")!;
Check(confirmation.Take("another",true)==null && confirmation.Take("run",true)==null);
confirmation=RemainingReview.FromPlan(readyTail,"run")!;
confirmation.Cancel();
Check(confirmation.Take("run",true)==null && RemainingReview.FromPlan(readyTail,"other")==null);
foreach (Action<JsonObject> change in new Action<JsonObject>[] {
    x=>x["ok"]=false, x=>x["scope"]="all", x=>x["review"]!["busy"]=true,
    x=>x["review"]!["state"]="blocked", x=>x["review"]!["preserve_inventory"]=false,
    x=>x["review"]!["items"]![0]!["profile"]="A", x=>x["review"]!["items"]![0]!["state"]="needs_approval",
    x=>x["review"]!["items"]![0]!["tasks"]=new JsonArray(), x=>x["review"]!["items"]![0]!["issues"]=null,
    x=>x["review"]!["items"]![0]!["uses"]=new JsonArray("stone"), x=>x["hazards"]=new JsonArray("Shutdown"),
    x=>x["missing_allow"]=new JsonArray("medicine"), x=>x["remaining_request"]!["allow"]=new JsonArray("medicine"),
    x=>x["remaining_request"]!["profiles"]=new JsonArray("B","B") })
{
    var copy=readyTail.DeepClone().AsObject();
    change(copy);
    Check(RemainingReview.FromPlan(copy,"run")==null);
}
confirmation=RemainingReview.FromPlan(readyTail,"run")!;
readyTail["remaining_request"]!["profiles"]![0]="A";
var clicks=Enumerable.Range(0,12).AsParallel().Select(_=>confirmation.Take("run",true)).Where(n=>n!=null).ToArray();
Check(clicks.Length==1 && clicks[0]!["profiles"]![0]!.GetValue<string>()=="B");

// Multiple clients can look up a preview. Only the first Take can succeed.
var clock=new PreviewClock();
var previews=new ReviewWindow<string>(TimeSpan.FromMinutes(15),2,clock);
string early=previews.Add("old");
clock.Step(1);
string recent=previews.Add("recent");
clock.Step(13);
Check(previews.Read(early)=="old" && previews.Read(recent)=="recent");
clock.Step(1);
Check(previews.Take(early)==null && previews.Read(recent)=="recent");
string second=previews.Add("same input"), third=previews.Add("same input");
Check(second!=third && previews.Read(recent)==null);
var winners=Enumerable.Range(0,32).AsParallel().Count(_=>previews.Take(second)!=null);
Check(winners==1 && previews.Read(second)==null && previews.Read(third)=="same input");
previews.Clear();
Check(previews.Take(third)==null);
if (args.Contains("--check-clocks")) ClockCheck.Run();
Console.WriteLine("CC0 sources work without MAA, game data, Windows UI, network access or bridge binaries.");

// Model a slow network without sleeping or changing the machine clock.
sealed class TransferClock : TimeProvider
{
    public long Seconds { get; private set; }
    public override long TimestampFrequency=>1;
    public override long GetTimestamp()=>Seconds;
    Deadline? next;
    public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
    {
        next=new Deadline(this,callback,state);
        next.Change(dueTime,period);
        return next;
    }
    public void Advance(int seconds)
    {
        Seconds+=seconds;
        next?.FireIfDue();
    }
    sealed class Deadline(TransferClock owner,TimerCallback callback,object? state) : ITimer
    {
        long due=long.MaxValue;
        public bool Change(TimeSpan delay,TimeSpan period)
        {
            if (period!=Timeout.InfiniteTimeSpan) throw new InvalidOperationException();
            due=delay==Timeout.InfiniteTimeSpan ? long.MaxValue : owner.Seconds+(long)delay.TotalSeconds;
            return true;
        }
        public void FireIfDue()
        {
            if (owner.Seconds<due) return;
            due=long.MaxValue;
            callback(state);
        }
        public void Dispose()=>due=long.MaxValue;
        public ValueTask DisposeAsync() { Dispose();return ValueTask.CompletedTask; }
    }
}

sealed class SlowBody(byte[] data,TransferClock clock,int stallAt=-1) : MemoryStream(data)
{
    public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)
    {
        clock.Advance(Position==stallAt ? 91 : 45);
        return base.ReadAsync(buffer[..Math.Min(1,buffer.Length)],cancellationToken);
    }
}

sealed class OfflineReplies(Func<HttpRequestMessage,HttpResponseMessage> reply) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result=reply(request);
        result.RequestMessage=request;
        return Task.FromResult(result);
    }
}

sealed class PreviewClock : TimeProvider
{
    long ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => ticks;
    public void Step(int minutes) => ticks+=TimeSpan.FromMinutes(minutes).Ticks;
}

// Optional deterministic stress test. No system clock or device is consulted.
static class ClockCheck
{
    public static void Run()
    {
        var rng=new Random(317944);
        var clock=new DateTime(1,1,1,2,0,0);
        var daylight=TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new(2026,1,1),new(2026,12,31),TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(clock,3,8),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(clock,11,1));
        var zone=TimeZoneInfo.CreateCustomTimeZone("Local",TimeSpan.FromHours(-5),"Local","Standard","Daylight",[daylight]);
        int total=0,starts=0,collisions=0,shifts=0,gaps=0;
        for(int test=0;test<5000;test++) {
            var day=(test%4) switch { 0=>new DateTime(2026,3,7),1=>new DateTime(2026,11,1),2=>new DateTime(2026,12,31),_=>new DateTime(2026,3,8) };
            var now=day.AddMinutes(rng.Next(1440));
            if(zone.IsInvalidTime(now)) now=now.AddHours(1);
            int lag=rng.Next(6) switch { 0=>rng.Next(1,281),1=>0,_=>-1 };
            int advance=test%5==0?rng.Next(1,150):2;
            // Draw clusters of starts to make priority ties common.
            int shared=rng.Next(1440);
            var rows=Enumerable.Range(1,1+rng.Next(8)).Select(i=> {
                int m=rng.Next(5) switch { 0=>rng.Next(1440),1=>shared,2=>(shared+advance)%1440,3=>rng.Next(10),_=>rng.Next(6) };
                int role=rng.Next(5);
                string? to=role<3?new[]{"a","b","c"}[role]:null;
                return new DailyTimeline.Slot(i,TimeOnly.FromDateTime(now.AddMinutes(m)),to,rng.Next(8)>0,role==4,rng.Next(3)>0);
            }).ToArray();
            var delta=rows.Select(r=>((r.Start.Hour-now.Hour)*60+r.Start.Minute-now.Minute+1440)%1440).ToArray();
            var forecast=DailyTimeline.Project(rows.Reverse(),now,"a",advance,now.AddMinutes(lag),zone,out var first).OrderBy(x=>x.Slot.Number).ToArray();
            string current="a";
            (int,DateTime,bool)? expected=null;
            // Compare the sorted projection against a minute-by-minute simulation.
            // A change takes effect only after checking all starts for this minute.
            for(int tick=0;tick<1440;tick++) {
                var at=now.AddMinutes(tick);
                bool skip=tick<=lag || zone.IsInvalidTime(at);
                int hit=-1;
                bool shift=false;
                for(int i=0;i<rows.Length;i++) {
                    var s=rows[i];
                    bool launch=tick==delta[i];
                    bool prep=(s.ProbeOnly || (s.Target!=null && s.Target!=current)) &&
                        tick+advance==delta[i]+(tick+advance>=1440 && s.Repeats?1440:0);
                    if(launch) {
                        total++;
                        if(skip)gaps++;
                        if(forecast[i].StartAt!=at||forecast[i].ActiveAtStart!=current ||
                            DailyTimeline.CanMatch(forecast[i].StartClock)==skip ||
                            forecast[i].StartPreemptedBy!=(!skip && hit>=0?hit+1:(int?)null))
                            throw new Exception($"start: test {test} tick {tick} row {i} hit {hit} at {at}");
                    }
                    if(!skip && (launch||prep)) {
                        if(hit>=0) {collisions++;continue;}
                        hit=i;shift=prep;
                    }
                }
                if(hit<0 || (shift && rows[hit].ProbeOnly)) continue;
                expected??=(hit+1,at,shift);
                if(!shift) starts++;
                else if(rows[hit].Available) {shifts++;current=rows[hit].Target!;}
            }
            if(expected.HasValue!=first.HasValue || (first is {} action && expected!=(action.Slot.Number,action.At,action.Prepare)))
                throw new Exception($"first action: {test}");
        }
        Console.WriteLine($"5,000 local days, {total} slots, {starts} starts, {shifts} changes, {collisions} collisions, {gaps} suppressed starts, all matched.");
    }
}
