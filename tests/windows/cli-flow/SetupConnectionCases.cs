// SPDX-License-Identifier: CC0-1.0
using System.IO.Pipes;

namespace AASharp;

internal static partial class Cli
{
    // Opt-in integration test. Seed a complete pinned cache, exercise the
    // actual installer on one stdio session, cancel before host dispatch.
    // FLOW_FIXTURE can only launch gui/MAA.exe, which deliberately does not exist.
    internal static int CheckSetupArchive(string archive)
    {
        string root=Path.Combine(LocalPrograms,"AASharp");
        var asset=MaaAsset(WindowsArch);
        Require(!Path.Exists(root) && !File.Exists(AppPath()) && IsRegularLocal(archive) &&
            File.Exists(archive) && new FileInfo(archive).Length==asset.Size && BinaryHash(archive)==asset.Hash,
            "Pass the absolute path of the pinned official ZIP.");
        Directory.CreateDirectory(root);
        using (var claim=ClaimPrivateMaa(root))
        using (var seed=MaaCache.Acquire(root,asset))
        using (var source=File.OpenRead(archive))
        {
            Require(claim!=null && seed!=null,"isolated cache");
            source.CopyTo(seed);
        }
        Require(MaaCache.SavedBytes(root,asset)==asset.Size,"complete ZIP");
        using var child=Process.Start(new ProcessStartInfo(Self) { UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,ArgumentList={"mcp"} })!;
        try
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(4));
            void Write(string method,int? id,Obj args)
            {
                var req=new Obj {["jsonrpc"]="2.0",["method"]=method,["params"]=args};
                if (id.HasValue) req["id"]=id.Value;
                child.StandardInput.WriteLine(Json(req));
                child.StandardInput.Flush();
            }
            string? Line()=>child.StandardOutput.ReadLineAsync(limit.Token).AsTask().GetAwaiter().GetResult();
            Write("initialize",1,new() {["protocolVersion"]="2025-11-25",["capabilities"]=new Obj(),
                ["clientInfo"]=new Obj {["name"]="archive-test",["version"]="1"}});
            Require(Int(JsonNode.Parse(Line()!),"id")==1,"MCP initialization");
            Write("notifications/initialized",null,new());
            Write("tools/call",2,new() {["name"]="maa_setup",["arguments"]=new Obj(),
                ["_meta"]=new Obj {["progressToken"]="archive"}});
            bool verifying=false,query=false,status=false,cancel=false,ping=false;
            int sequence=0;
            while (Line() is {} line)
            {
                var packet=JsonNode.Parse(line)!.AsObject();
                if (Int(packet,"id")==3)
                {
                    var data=packet["result"]!["structuredContent"]!["readiness"]!;
                    Require(Str(data,"code")=="PREPARING" && Int(data["transfer"],"total_files")>0 &&
                        !Flag(data,"ready"),"concurrent transfer query");
                    status=true;
                    continue;
                }
                if (Int(packet,"id")==4 && packet["result"] is Obj) { ping=true; continue; }
                var note=packet["params"];
                Require(Str(packet,"method")=="notifications/progress" && Str(note,"progressToken")=="archive" &&
                    Int(note,"progress")==++sequence && !ping,"late, missing or duplicate progress");
                string message=Str(note,"message");
                Require(!message.Contains(Dir) && !message.Contains(archive) && !message.Contains("://"),"private payload");
                verifying|=message.StartsWith("正在校验 MAA");
                if (!query && message.StartsWith("正在解压 MAA"))
                {
                    Write("tools/call",3,new() {["name"]="maa_desktop_status",["arguments"]=new Obj()});
                    query=true;
                }
                if (!cancel && message.StartsWith("正在核对 MAA 文件"))
                {
                    Write("notifications/cancelled",null,new() {["requestId"]=2});
                    Write("ping",4,new());
                    child.StandardInput.Close();
                    cancel=true;
                }
            }
            Require(verifying && query && status && cancel && ping && child.WaitForExit(3000) && child.ExitCode==0,
                "progress lifecycle");
            Require(File.Exists(PrivateMaaExe) && !File.Exists(Path.Combine(Dir,"launch.lock")) &&
                !File.Exists(Path.Combine(Dir,"workflow.json")) && BinaryHash(archive)==asset.Hash,
                "setup dispatched after cancellation");
            Console.WriteLine($"Official cached ZIP: {sequence} opt-in updates, same-session file counts, cancellation before MAA handoff.");
            return 0;
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    // The test host holds the first request until its caller has received
    // independent replies. No latency threshold, device, real MAA or network.
    static void CheckSetupConnection(Process child,MaaTransferView view,MaaProgress progress,bool cancel,JsonNode? progressToken)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token=timeout.Token;
        bool modern=cancel;
        JsonNode Id(int id)=>modern ? JsonValue.Create($"id-{id}") : JsonValue.Create(id);
        void Write(string method,JsonNode? id,Obj payload)
        {
            if (modern) payload["_meta"]=new Obj {
                ["io.modelcontextprotocol/protocolVersion"]="2026-07-28",
                ["io.modelcontextprotocol/clientCapabilities"]=new Obj(),
                ["io.modelcontextprotocol/clientInfo"]=new Obj {["name"]="fixture",["version"]="1"}
            };
            if (method=="tools/call" && progressToken!=null &&
                (JsonNode.DeepEquals(id,Id(2)) || JsonNode.DeepEquals(id,Id(9)) || JsonNode.DeepEquals(id,Id(10))))
            {
                payload["_meta"]??=new Obj();
                payload["_meta"]!["progressToken"]=JsonNode.DeepEquals(id,Id(10)) ? new Obj() : progressToken.DeepClone();
            }
            var request=new Obj {["jsonrpc"]="2.0",["method"]=method,["params"]=payload};
            if (id!=null) request["id"]=id;
            child.StandardInput.WriteLine(Json(request));
            child.StandardInput.Flush();
        }
        void Tool(string name,int id,Obj arguments)=>Write("tools/call",Id(id),new() {
            ["name"]="maa_"+name,["arguments"]=arguments });
        string? Line()=>child.StandardOutput.ReadLineAsync(token).AsTask().GetAwaiter().GetResult();
        Obj Read(int id)
        {
            var reply=JsonNode.Parse(Line() ?? throw new IOException("missing reply"))!.AsObject();
            Require(JsonNode.DeepEquals(reply["id"],Id(id)),"unexpected response order");
            if (modern && reply["result"]!=null)
                Require(Str(reply["result"],"resultType")=="complete","modern reply lost its envelope");
            return reply;
        }
        Obj Data(int id)=>Read(id)["result"]!["structuredContent"]!.AsObject();
        if (modern) Write("server/discover",Id(1),new());
        else Write("initialize",Id(1),new() {["protocolVersion"]="2025-11-25",["capabilities"]=new Obj(),
            ["clientInfo"]=new Obj {["name"]="setup-test",["version"]="1"}});
        Require(Read(1)["result"]!=null,"initialize");
        if (!modern) Write("notifications/initialized",null,new());
        using var host=new NamedPipeServerStream(DesktopId,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        Tool("setup",2,new() {["index"]=3,["resume"]=true});
        host.WaitForConnectionAsync(token).GetAwaiter().GetResult();
        CheckPeer(host);
        var first=ReceivePacket(host,135168,token).GetAwaiter().GetResult();
        Require(Str(first,"action")=="setup" && Int(first["arguments"],"index")==3 &&
            Flag(first["arguments"],"resume"),"original setup options changed");
        if (progressToken!=null)
        {
            var update=JsonNode.Parse(Line()!)!.AsObject();
            var data=update["params"]!.AsObject();
            Require(Str(update,"method")=="notifications/progress" && !update.ContainsKey("id") &&
                JsonNode.DeepEquals(progressToken,data["progressToken"]) && Int(data,"progress")==1 &&
                Str(data,"message")=="正在检查 MAA 连接。" && !data.ContainsKey("total"),"unscoped progress");
            foreach (int id in new[]{9,10})
            {
                Tool("desktop_status",id,new());
                Require(Int(Read(id)["error"],"code")==-32602,"invalid or duplicate progress token");
            }
        }
        Write("ping",Id(3),new());
        Require(Read(3)["result"] is Obj,"ping blocked by setup");
        Write("ping",Id(2),new());
        Require(Int(Read(2)["error"],"code")==-32600,"duplicate pending ID");
        Tool("setup",4,new());
        Tool("shutdown",5,new() {["pid"]=child.Id});
        foreach (int id in new[]{4,5})
        {
            var blocked=Data(id);
            Require(Str(blocked,"code")=="BUSY" && Str(blocked,"next_action")=="check_status" &&
                !Flag(blocked,"ok") && !Flag(blocked,"retryable"),"conflicting action was not held");
        }
        Tool("desktop_status",6,new());
        var status=Data(6);
        Require(Str(status["readiness"],"code")=="PREPARING" && Str(status,"next_action")=="check_status" &&
            JsonNode.DeepEquals(status["readiness"]!["transfer"],progress.Payload()),"status blocked by setup");
        // No valid byte sample is available during handoff to the host.
        view.Publish(progress with {Step=MaaStep.Saved});
        Tool("desktop_status",7,new());
        var switching=Data(7);
        Require(Str(switching["readiness"],"code")=="PREPARING" && Str(switching,"next_action")=="check_status" &&
            switching["readiness"]!["transfer"]==null && !Flag(switching,"requires_user"),"handoff encouraged a retry");
        view.Publish(progress);
        if (cancel) Write("notifications/cancelled",null,new() {["requestId"]=Id(2)});
        Write("ping",Id(8),new());
        Require(Read(8)["result"]!=null,"liveness after cancellation");
        child.StandardInput.Close();
        SendPacket(host,new Obj {["id"]=Str(first,"id"),["result"]=Preparing("setup")},token)
            .GetAwaiter().GetResult();
        if (!cancel) Require(Str(Data(2),"code")=="PREPARING","EOF lost an accepted setup");
        Require(Line()==null && child.WaitForExit(3000) && child.ExitCode==0,
            "duplicate or cancelled response, or invalid shutdown");
        Console.WriteLine($"MCP setup pending: ping, transfer and duplicate protection passed ({(cancel ? "cancel" : "EOF")}, progress={progressToken!=null}).");
    }
}
