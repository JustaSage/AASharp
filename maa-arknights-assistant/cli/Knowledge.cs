namespace AASharp;

internal static partial class Cli
{
    const string DocsRoot="https://docs.maa.plus/zh-cn/";
    static readonly Lazy<Obj> Knowledge=new(()=>JsonNode.Parse(ResourceText("Knowledge.json"))!.AsObject());
    static string Norm(string s)=>s.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace("帐号","账号");
    static HashSet<string> Terms(string text)
    {
        var terms=new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(text,@"[a-z][a-z0-9_]+|[\u3400-\u9fff]+"))
        {
            if (m.Value[0]<128) terms.Add(m.Value);
            else for(int i=0;i+1<m.Length;i++) terms.Add(m.Value.Substring(i,2));
        }
        return terms;
    }
    static string[] Links(string section) => Regex.Matches(section,@"\((https://[^\s)]+)\)")
        .Select(m=>m.Groups[1].Value).Distinct().ToArray();
    sealed record Section(Obj Payload,string Head,string Body,HashSet<string> H,HashSet<string> T,HashSet<string> B);
    static Obj Docs(string query)
    {
        string q=Norm(query.Trim());
        var words=Terms(q);
        var aliases=Knowledge.Value["aliases"]!.AsObject().Where(a=>q.Contains(a.Key)
            || a.Value!.AsArray().Any(s=>q.Contains(s!.ToString()))).Select(a=>a.Key).ToHashSet();
        foreach(string alias in aliases) words.UnionWith(Terms(alias));
        var rows=new List<Section>();
        var freq=new Dictionary<string,int>();
        foreach (var source in typeof(Cli).Assembly.GetManifestResourceNames().Where(x=>x.StartsWith("manual/")).Order())
        {
            var contents=ResourceText(source).Replace("\r\n","\n");
            var title=contents.Split('\n',2)[0].TrimStart('#',' ');
            var sources=Links(contents);
            foreach (var section in Regex.Split(contents,@"(?m)^## ").Skip(1))
            {
                var pair=section.Split('\n',2);
                string header=pair[0], plain=Regex.Replace(pair.ElementAtOrDefault(1)??"", @"\[([^\]]+)\]\([^)]+\)","$1").Trim();
                string head=Norm(header), content=Norm(plain);
                var h=Terms(head); var t=Terms(Norm(title)); var b=Terms(content);
                foreach(string w in h.Union(t).Union(b)) freq[w]=freq.GetValueOrDefault(w)+1;
                var urls=Links(section);
                rows.Add(new Section(new Obj { ["title"]=title, ["file"]=Path.GetFileName(source), ["section"]=header,
                    ["text"]=plain, ["sources"]=JsonSerializer.SerializeToNode(urls.Length==0?sources:urls) },head,content,h,t,b));
            }
        }
        var scores=new List<Obj>();
        foreach (var (item,head,content,h,t,b) in rows)
        {
            double weight=words.Where(w=>h.Contains(w)||t.Contains(w)||b.Contains(w))
                .Sum(w=>(1+Math.Log((rows.Count+1d)/(freq[w]+1d)))*(h.Contains(w)?4:t.Contains(w)?1.5:1));
            if (weight==0) continue;
            weight+=head.Contains(q)?28:content.Contains(q)?10:0;
            weight+=aliases.Sum(a=>head.Contains(a)?13:content.Contains(a)?4:0);
            if (Str(item,"file")=="00-index.md") weight*=Regex.IsMatch(q,"文档|链接|索引|官网|官方|source|docs")?1.4:.18;
            if (Str(item,"file")=="06-macos.md")
            {
                if (aliases.Contains("macos")||q.Contains("mac")||q.Contains("playcover")) weight*=2.3;
                if (q.Contains("windows")) weight*=.4;
            }
            if (aliases.Contains("全部账号") && head.StartsWith("所有账号")) weight+=60;
            if (aliases.Contains("清日常") && !aliases.Contains("全部账号") && head.StartsWith("单号清日常")) weight+=75;
            if (aliases.Contains("触控增强") && head.Contains("保活") && head.Contains("触控增强")) weight+=65;
            item["score"]=Math.Round(weight,2);
            scores.Add(item);
        }
        var top=scores.OrderByDescending(s=>Num(s,"score")).Take(4).ToArray();
        var hits=new Arr();
        foreach (var hit in top) if (Num(hit,"score")>=Num(top[0],"score")*.25) hits.Add(hit);
        return new(){["ok"]=true,["hits"]=hits,["version"]="v6.23.3",["index"]="references/manual/00-index.md",
            ["official"]=DocsRoot+"manual/newbie.html"};
    }

    // Only return fixed diagnoses. Log fragments and OCR strings stay local.
    static Obj BasicDiagnosis(Obj gui)
    {
        var run=gui["run"] as Obj ?? new Obj();
        string state=Str(run,"state","idle").ToLowerInvariant();
        var evidence=run["evidence"] as Arr ?? new Arr(run["evidence"]?.DeepClone());
        var lines=(gui["logs"] as Arr ?? new Arr()).TakeLast(64).Append(run["reason"]).Append(run["error"])
            .Concat(evidence.TakeLast(32)).OfType<JsonValue>().Where(v=>v.TryGetValue<string>(out _))
            .Select(v=>v.GetValue<string>()).Select(line=>line[..Math.Min(line.Length,1500)]).ToArray();
        var diagnoses=new Arr();
        void Add(string code,string problem,string advice,string source) => diagnoses.Add(new Obj {
            ["code"]=code,["problem"]=problem,["advice"]=advice,["sources"]=new Arr(DocsRoot+source+".html")});
        if (gui["hazards"] is Arr {Count:>0})
            Add("hazards","GUI 配有脚本或结束动作","核对启动和结束脚本、关机、退出模拟器等操作，避免中断多账号日常。","manual/introduction/others");
        if (!Flag(gui,"idle",true) || state is "running" or "busy" or "stopping" or "pending" or "starting")
            Add("active","GUI 正在运行或切换状态","观察当前任务进度和重连结果，不要重复启动或并行控制设备。","protocol/callback-schema");
        int MatchIndex(string pattern)
        {
            var regex=new Regex(pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(200));
            return Array.FindLastIndex(lines,line=>regex.IsMatch(line));
        }
        int recovered=MatchIndex(Str(Knowledge.Value,"recovered"));
        bool connection=false;
        foreach (var rule in Knowledge.Value["rules"]!.AsArray())
        {
            var parts=rule!.AsArray().Select(v=>v!.ToString()).ToArray();
            int last=MatchIndex(parts[1]);
            if(last<0) continue;
            if(parts[0]=="connection")
            {
                if(last<=recovered || state is "completed" or "success") continue;
                connection=true;
            }
            Add(parts[0],parts[2],parts[3],parts[4]);
        }
        if (diagnoses.All(d=>Str(d,"code") is "active" or "hazards") &&
            (state is "failed" or "error" or "unverified" or "unknown" or "timeout" or "stopped"
                || MatchIndex("TaskChainError|TaskChainStopped|SubTaskError|任务失败|任务错误|任务出错|:Error|:failure")>=0))
            Add("incomplete","本轮未能确认全部完成","按当前任务 ID 查首个错误、跳过或手动停止的原因，核实已完成部分，不重放整队。","protocol/callback-schema");
        var tcp=Regex.Match(Str(gui,"address"),@"\A(?:127\.0\.0\.1|localhost):([0-9]{1,5})\z",RegexOptions.IgnoreCase);
        bool repair=connection && diagnoses.Count==1 && state is "idle" or "failed" or "error"
            && Flag(gui,"idle") && Str(gui,"connection")=="adb" && Str(gui,"adb")!="" && tcp.Success
            && int.Parse(tcp.Groups[1].Value) is >0 and <=65535;
        if (connection && Str(gui,"connection")=="PlayCover")
            Add("playcover","请核对 PlayCover 连接","使用游戏标题栏的实际工具地址及 MacPlayTools，保持窗口可见，不要执行 ADB 重连。","manual/device/macos");
        return new() { ["ok"]=true, ["diagnoses"]=diagnoses, ["repair"]=repair?"reconnect":null,
            ["summary"]=diagnoses.Count>0?string.Join("。",diagnoses.Select(d=>Str(d,"problem"))):"当前信息未显示已知故障，不能据此确认日常已完成。" };
    }
}
