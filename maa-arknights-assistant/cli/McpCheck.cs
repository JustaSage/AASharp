// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    const string McpHelp = """
        aa# mcp --check [--json]   Test the exported local command and MAA connection
        aa# mcp --config           Print the configuration to import in your assistant
        aa# mcp                    Serve MCP over standard input and output

        The check does not open MAA, change settings or run tasks. It cannot
        confirm that a third-party assistant has imported the configuration.
        """;

    sealed partial class NativeMcp
    {
        const string Ns = "io.modelcontextprotocol/";
        const string Modern = "2026-07-28";
        static readonly string[] Legacy = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
        static Obj Info() => new() { ["name"]="maa-arknights-assistant", ["title"]="AA#", ["version"]=BuildVersion };
        static Arr Versions() => new(new[] { Modern }.Concat(Legacy).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
        static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties=false, MaxDepth=64 };
        static Arr LoadTools() => JsonNode.Parse(ResourceText("McpTools.json"), documentOptions:Strict)!.AsArray();

        // Both exchanges use the exact same embedded tool definitions. Only
        // one tool is invoked, with fixed empty arguments, after both lists match.
        internal static async Task<(Obj Status,Obj Protocols)> CheckWire(JsonLineRpc rpc,Action<string> stage,CancellationToken stop)
        {
            var tools=LoadTools();
            static Obj Client() => new() { ["name"]="aasharp-local-check", ["version"]=BuildVersion };
            static Obj Metadata() => new() { ["_meta"]=new Obj {
                [Ns+"protocolVersion"]=Modern, [Ns+"clientCapabilities"]=new Obj(), [Ns+"clientInfo"]=Client() } };
            static bool ModernReply(Obj result) => Str(result,"resultType")=="complete" &&
                JsonNode.DeepEquals(result["_meta"]?[Ns+"serverInfo"],Info());
            bool ValidList(Obj result) => !result.ContainsKey("nextCursor") && tools.Count>0 &&
                tools.OfType<Obj>().Any(t=>Str(t,"name")=="maa_desktop_status") && JsonNode.DeepEquals(result["tools"],tools);

            stage("discover");
            var discovery=await rpc.CallAsync("server/discover",Metadata(),stop);
            Require(ModernReply(discovery) && JsonNode.DeepEquals(discovery["supportedVersions"],Versions()) &&
                discovery["capabilities"]?["tools"] is Obj,"discovery");
            stage("discover_list");
            var current=await rpc.CallAsync("tools/list",Metadata(),stop);
            Require(ModernReply(current) && ValidList(current),"tools");

            stage("initialize");
            var init=await rpc.CallAsync("initialize",new Obj { ["protocolVersion"]=Legacy[0],
                ["clientInfo"]=Client(), ["capabilities"]=new Obj() },stop);
            Require(Str(init,"protocolVersion")==Legacy[0] && JsonNode.DeepEquals(init["serverInfo"],Info()) &&
                init["capabilities"]?["tools"] is Obj,"initialization");
            await rpc.NotifyAsync("notifications/initialized",new(),stop);
            stage("initialize_list");
            Require(ValidList(await rpc.CallAsync("tools/list",new(),stop)),"tools");

            stage("desktop_status");
            var call=await rpc.CallAsync("tools/call",new Obj { ["name"]="maa_desktop_status", ["arguments"]=new Obj() },stop);
            Require(call["structuredContent"] is Obj && call["isError"] is JsonValue error &&
                error.TryGetValue<bool>(out bool failed) && call["structuredContent"]!["ok"] is JsonValue ok &&
                ok.TryGetValue<bool>(out bool success) && failed!=success && call["content"] is Arr { Count:1 } blocks &&
                Str(blocks[0],"type")=="text" && Str(blocks[0],"text")==Json(call["structuredContent"]!),"status");
            return (call["structuredContent"]!.AsObject(),new Obj {
                ["tool_count"]=tools.Count, ["discover"]=Modern, ["initialize"]=Legacy[0] });
        }
    }

    // Project only known flags and our own messages. No paths, user data, raw
    // stderr, status text, receipt IDs or assumptions about another application.
    static Obj McpReport(string stage,string code,Obj? status=null,Obj? wire=null)
    {
        var setup=status?["readiness"] as Obj;
        bool online=Flag(status,"ok");
        bool? allowed=online && status?["authorized"] is JsonValue a && a.TryGetValue<bool>(out bool enabled) ? enabled : null;
        bool denied=Str(status,"code")=="PERMISSION_DENIED" || Str(setup,"code")=="PERMISSION_DENIED";
        bool pending=Str(status,"next_action")=="check_status" || Str(setup,"code") is "PREPARING" or "RECEIPT_UNKNOWN";
        if (wire!=null)
        {
            code=denied ? "PERMISSION_DENIED" :
                Str(status,"code")=="MCP_CLIENT_CHANGED" ? "MCP_CLIENT_CHANGED" :
                !online ? Str(status,"code")=="DESKTOP_REQUIRED" ? "DESKTOP_REQUIRED" : "DESKTOP_UNCONFIRMED" :
                Str(status,"version")!=BuildVersion || Str(status,"host")!="MAA" ||
                !Flag(status,"private_maa") || !Flag(status,"auto_load") ? "BRIDGE_UPDATE_REQUIRED" :
                !Flag(status,"tab_ready") ? "BRIDGE_INCOMPLETE" :
                allowed==null ? "DESKTOP_UNCONFIRMED" : allowed.Value ? "LOCAL_MCP_OK" : "MCP_DISABLED";
        }
        bool connected=code=="LOCAL_MCP_OK";
        bool verified=connected && Flag(setup,"ready") && Str(setup,"code")=="VERIFIED";
        (string note,string next)=code switch
        {
            "LOCAL_MCP_OK" when verified=>("MAA is connected. The last game check passed.","none"),
            "LOCAL_MCP_OK" when pending=>("MAA is connected. Check setup progress with aa# desktop-status.","check_status"),
            "LOCAL_MCP_OK"=>("MAA is connected. The game screen is unconfirmed. See aa# desktop-status.","check_status"),
            "DESKTOP_REQUIRED" when pending=>("MAA has not replied. Check setup progress with aa# desktop-status.","check_status"),
            "DESKTOP_REQUIRED" when setup?["transfer"] is Obj transfer && Flag(transfer,"can_resume")=>
                ("The MAA download was saved. Open AA# to continue setup.","resume"),
            "DESKTOP_REQUIRED"=>("MAA has not replied. Open AA# from the Start menu if it is closed.","open_desktop"),
            "MCP_DISABLED"=>("MAA is open. Local control is off. Review the permission on the AA# tab.","enable_mcp"),
            "BRIDGE_INCOMPLETE"=>("MAA is open. Wait for the AA# tab to load.","check_status"),
            "BRIDGE_UPDATE_REQUIRED"=>("MAA is using a different build. When idle, close MAA and reopen AA#.","open_desktop"),
            "MCP_CLIENT_CHANGED"=>("This command is out of date. Use the current AA# and refresh the maa-gui entry.","refresh_mcp"),
            "MCP_ENTRY_INVALID"=>("Could not verify the local AA# command. Check the installation.","inspect"),
            "PERMISSION_DENIED"=>("Access was denied. Stop and review the host permissions.","review_host_policy"),
            "MCP_CHECK_TIMEOUT"=>($"No response within 15 seconds ({stage}). Check the local installation.","inspect"),
            "MCP_CHECK_FAILED"=>($"The local MCP check failed ({stage}). Check the local installation.","inspect"),
            _=>("MAA status could not be confirmed. See aa# desktop-status.","check_status")
        };
        string title=wire==null ? "Local MCP not verified." : $"Local MCP passed with {Int(wire,"tool_count")} tools.";
        return new Obj { ["ok"]=connected, ["code"]=code, ["stage"]=stage, ["next_action"]=next,
            ["transport_verified"]=wire!=null, ["protocols"]=wire, ["external_client_checked"]=false,
            ["desktop_online"]=online ? true : code=="DESKTOP_REQUIRED" ? false : null,
            ["mcp_allowed"]=allowed, ["last_game_check_verified"]=verified,
            ["message"]=$"{title} {note}\nAssistant registration was not checked." };
    }

    const string AssistantCheckPrompt="请只通过已接入的 MCP 调用一次 maa_desktop_status，原样回复 connection_label 窗口标记，并告诉我是否允许控制及上次游戏验收结果。工具或标记不可用就直接说明，不要执行其他操作。";

#if MAA_HOST
    // A short-lived public label for the user to compare with a read-only
    // reply. Never accepted as input, permission, or evidence of identity.
    static readonly ReviewWindow<string> ConnectionLabels=new(TimeSpan.FromMinutes(2),1);
    static volatile string connectionLabelId="";
    static string? CurrentConnectionLabel() => AllowMcp ? ConnectionLabels.Read(connectionLabelId) : null;
    static string NewConnectionLabel()
    {
        string? previous=CurrentConnectionLabel();
        string label;
        do { label=Random.Shared.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789",6).Insert(3,"-"); }
        while (label==previous);
        connectionLabelId=ConnectionLabels.Add(label);
        return label;
    }
#endif

    static string McpPageText(Obj report)
    {
        string tools=Flag(report,"transport_verified") ? $"已核对 {Int(report["protocols"],"tool_count")} 个工具。" : "";
        return Str(report,"code") switch
        {
            "LOCAL_MCP_OK"=>tools+"本机已连通 MAA。\n将验证提示发给助手，确认它也能连接。",
            "MCP_DISABLED"=>tools+"本机控制已关闭，检查未改动开关。",
            "DESKTOP_REQUIRED" or "DESKTOP_UNCONFIRMED"=>tools+"未收到有效的 MAA 状态，请检查当前窗口。",
            "BRIDGE_INCOMPLETE"=>tools+"请等待 AA# 标签页加载完毕。",
            "BRIDGE_UPDATE_REQUIRED" or "MCP_CLIENT_CHANGED"=>"入口版本已变更。请等任务结束，从 AA# 重新打开 MAA，再复制接入配置。",
            "MCP_ENTRY_INVALID"=>"无法核对当前的 AA# 安装记录。请检查安装。",
            "PERMISSION_DENIED"=>"访问被拒绝。请先检查本机权限，本次检查已停止。",
            "MCP_CHECK_TIMEOUT"=>"本机检查已超时，尚未确认连接。",
            _=>"本机 MCP 未通过检查，请核对安装版本。"
        };
    }

    static async Task<Obj> McpCheckAsync()
    {
        // Cover cold starts as well as reads. Process.Start itself can block
        // before a handle exists. A late start must not send any requests.
        string stage="entry";
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stop=deadline.Token;
        try
        {
            return await Task.Run(()=>CheckLocalMcp(value=>Volatile.Write(ref stage,value),stop),stop)
                .WaitAsync(stop).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            string at=Volatile.Read(ref stage);
            string code=AccessDenied(ex) ? "PERMISSION_DENIED" :
                stop.IsCancellationRequested ? "MCP_CHECK_TIMEOUT" :
                at=="entry" ? "MCP_ENTRY_INVALID" : "MCP_CHECK_FAILED";
            return McpReport(at,code);
        }
    }

    static async Task<Obj> CheckLocalMcp(Action<string> stage,CancellationToken stop)
    {
        // Never accept a command, tool, config file or process ID from the caller.
        // A retained client may export the current config, but it must not
        // start a different version to perform this check.
        if (!Distribution.CurrentMcpClient()) return McpReport("entry","MCP_CLIENT_CHANGED");
        var entry=McpConfig()["mcpServers"]!["maa-gui"]!;
        string command=Str(entry,"command");
        Require(IsRegularLocal(command),"entry");
        using var image=new FileStream(command,FileMode.Open,FileAccess.Read,FileShare.Read);
#if MAA_HOST
        // The host may only launch its own verified AA# client, never MAA.exe.
        if (!InMaaHost || launcherHash==null || !command.Equals(HostLauncher,StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(command).Equals("aa#.exe",StringComparison.OrdinalIgnoreCase) ||
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(image))!=launcherHash)
            return McpReport("entry","MCP_CLIENT_CHANGED");
#else
        if (!command.Equals(Self,StringComparison.OrdinalIgnoreCase) &&
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(image))!=BinaryHash(Self))
            return McpReport("entry","MCP_CLIENT_CHANGED");
#endif
        var start=new ProcessStartInfo(command) { UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true };
        foreach (var arg in entry["args"]!.AsArray()) start.ArgumentList.Add(arg!.GetValue<string>());
        stage("launch");
        stop.ThrowIfCancellationRequested();
        using var child=Process.Start(start) ?? throw new InvalidOperationException();
        static void CloseCheck(Process child)
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        using var cancel=stop.Register(()=>CloseCheck(child));
        try
        {
            stop.ThrowIfCancellationRequested();
            var drain=child.StandardError.BaseStream.CopyToAsync(Stream.Null,stop);
            var rpc=new JsonLineRpc(child.StandardOutput.BaseStream,child.StandardInput.BaseStream,
                ignoreNotification:"notifications/message");
            var (status,protocols)=await NativeMcp.CheckWire(rpc,stage,stop);
            stage("shutdown");
            child.StandardInput.BaseStream.Close();
            await rpc.ExpectEofAsync(stop);
            await child.WaitForExitAsync(stop);
            await drain;
            Require(child.ExitCode==0,"MCP exit");
            stage("entry");
            if (!Distribution.CurrentMcpClient() ||
                !Distribution.McpCommand().Equals(command,StringComparison.OrdinalIgnoreCase))
                return McpReport("entry","MCP_CLIENT_CHANGED");
            return McpReport("desktop","",status,protocols);
        }
        finally { CloseCheck(child); }
    }
}
