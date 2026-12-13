// SPDX-License-Identifier: CC0-1.0
using System.IO.Pipes;

namespace AASharp;

internal static partial class Cli
{
    // The test host holds the first request until its caller has received
    // independent replies. No latency threshold, device, real MAA or network.
    static void CheckSetupConnection(Process child,MaaTransferView view,MaaProgress progress,bool cancel)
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
        Console.WriteLine($"MCP setup pending: ping, transfer and duplicate protection passed ({(cancel ? "cancel" : "EOF")}).");
    }
}
