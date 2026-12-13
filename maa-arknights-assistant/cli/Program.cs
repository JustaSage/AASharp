global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Diagnostics;
global using System.Globalization;
global using System.Text.RegularExpressions;
global using Obj = System.Text.Json.Nodes.JsonObject;
global using Arr = System.Text.Json.Nodes.JsonArray;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace AASharp;

internal static partial class Cli
{
    static readonly string[] Actions = ["doctor","status","settings","configure","plan","start","stop","shutdown",
        "accounts","profiles","schedule","docs","diagnose","repair","catalog","wait_event","updates","capture","capture_test","screenshot"];
    static readonly string[] Tasks = ["StartUp","Fight","Mall","Infrast","Recruit","Award","Roguelike"];
    static readonly string[] ActiveStates = ["queued","preparing","scanning","syncing","switch","remaining","daily","task","stopping"];
    // ASCII-safe JSON survives Windows shells which decode native UTF-8 as GBK.
    static readonly JsonSerializerOptions Format = new(JsonSerializerOptions.Default);
    static readonly string[] ManagementActions = ["inventory","emulators","connect","verify","setup","self-update","desktop-status"];
    static string Self => HostLauncher ?? Environment.ProcessPath ?? throw new InvalidOperationException("无法确定当前 AA# 入口");
    static string Json(JsonNode node) => node.ToJsonString(Format);
    static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
    static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    static string Str(JsonNode? node, string key, string fallback = "") =>
        node?[key] is JsonValue v && v.TryGetValue<string>(out var value) ? value : fallback;
    static bool Flag(JsonNode? node, string key, bool fallback = false) =>
        node?[key] is JsonValue v && v.TryGetValue<bool>(out var value) ? value : fallback;
    static int Int(JsonNode? node, string key, int fallback = 0) =>
        node?[key] is JsonValue v && v.TryGetValue<int>(out var value) ? value : fallback;
    static double Num(JsonNode? node, string key, double fallback = 0) =>
        node?[key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ?
        double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture) : fallback;

    static Obj Catalog() => new()
    {
        ["ok"] = true, ["actions"] = JsonSerializer.SerializeToNode(Actions), ["tasks"] = JsonSerializer.SerializeToNode(Tasks),
        ["management"] = JsonSerializer.SerializeToNode(ManagementActions), ["protocol"]=1,
        ["examples"] = JsonNode.Parse("""
            [{"scope":"all"},{"task":"Fight","overrides":{"Fight.StagePlan":["1-7"],"Fight.TimesLimit":3,"Fight.EnableTimesLimit":true}},{"changes":{"Infrast.DormThreshold":35}}]
            """)
    };

    static Obj Dispatch(string action, Obj p)
    {
        Require(Actions.Contains(action), "无效操作，请用 aa# catalog 查看命令");
        if (action is not ("configure" or "plan" or "start" or "stop" or "shutdown" or "accounts" or "docs" or "wait_event" or "schedule" or "status"))
            Require(p.Count == 0, "此操作不需要参数");
        switch (action)
        {
            case "catalog": return Catalog();
            case "status" when Str(p,"view")=="game_day":
                return GameDayStatus(p);
            case "status" when p.Count!=0:
                if (p.Count!=1 || Str(p,"view") is not ("brief" or "today" or "recent"))
                    return Problem("STATUS_USAGE","请用 aa# status --help 查看查询范围，client 仅用于 game_day。");
                return Str(p,"view")=="brief" ? BriefStatus() : ReceiptView(Current(),DateTimeOffset.UtcNow,
                    TimeZoneInfo.Local,Str(p,"view")=="recent" ? ReceiptPeriod.Recent : ReceiptPeriod.Today);
            case "docs":
                Require(p.Count == 1 && Str(p,"query").Trim().Length is > 0 and <= 160, "请提供 query");
                return Docs(Str(p,"query"));
            case "profiles": return Profiles(Connected());
            case "schedule":
                Require(p.Count==0 || p.Count==1 && Str(p,"view")=="recent","请用 aa# schedule 或 aa# schedule --recent");
                return Schedule(p.Count!=0);
            case "configure": return Configure(p);
            case "accounts": return Accounts(p);
            case "plan": return PreviewPlan(Connected(withTimers:true), p);
            case "start": return Submit(p);
            case "stop": return Stop(p);
            case "shutdown": return Shutdown(p);
            case "screenshot": return Screenshot();
            case "capture_test": return CaptureTest();
            case "capture": return CaptureReport();
            case "wait_event": return WaitEvent(p);
            case "updates": return Updates();
        }
        Obj s;
        try { s = Connected(action == "repair"); }
        catch (UnauthorizedAccessException) when (action == "doctor")
        {
            return new() { ["ok"]=false, ["connected"]=null, ["reason"]="permission_denied", ["live_bridge"]="unverified",
                ["error"]="当前执行环境拒绝访问诊断所需的本地文件，未能核实桌面桥接是否在线。" };
        }
        catch (Exception e) when (e is TimeoutException or InvalidOperationException or IOException)
        {
            var failed = new Obj { ["ok"]=false, ["connected"]=false, ["error"]=e.Message, ["workflow"]=PublicWorkflow(),
                ["help"]=Docs("GUI 桥接 启动 日志") };
            if (action is "doctor" or "diagnose") failed["capture_tool"]="maa_capture";
            if (action=="status") failed["activity"]=ActivityReport(failed["workflow"]!.AsObject(),null);
            return failed;
        }
        if (action=="status")
        {
            var workflow=PublicWorkflow(s);
            return new Obj { ["ok"]=true, ["workflow"]=workflow, ["gui"]=Present(s),
                ["activity"]=ActivityReport(workflow,s) };
        }
        return action switch
        {
            "settings" => Present(s),
            "doctor" => new Obj { ["ok"]=true, ["connected"]=true, ["gui"]=Present(s), ["diagnosis"]=Diagnosis(s) },
            "diagnose" => Diagnosis(s),
            "repair" => Repair(s),
            _ => throw new InvalidOperationException("未知操作")
        };
    }

    static Obj ParsePayload(string raw)
    {
        if (raw == "-")
        {
            using var input = Console.OpenStandardInput();
            byte[] buffer = new byte[131073];
            int length = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream:false);
            Require(length <= 131072, "请求过长");
            raw = new UTF8Encoding(false, true).GetString(buffer, 0, length).TrimStart('\uFEFF');
        }
        Require(raw.Length <= 131072, "请求过长");
        return JsonNode.Parse(raw, documentOptions:new() { AllowDuplicateProperties=false }) as Obj
            ?? throw new InvalidOperationException("参数必须为 JSON 对象");
    }

#if !MAA_HOST
    [DllImport("kernel32.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern nint GetStdHandle(int standard);

    [DllImport("kernel32.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool SetHandleInformation(nint handle,uint mask,uint flags);

    // The GUI outlives the CLI. A copy of a caller's output pipe in MAA keeps
    // PowerShell and MCP waiting for EOF even after this process has exited.
    // Leave the CLI's own handles open and don't change an interactive console.
    static void KeepCallerStreamsLocal()
    {
        if (!OperatingSystem.IsWindows()) return;
        static void Local(int standard)
        {
            var handle=GetStdHandle(standard);
            const uint Inherit=1;
            if (handle!=0 && handle!=-1) SetHandleInformation(handle,Inherit,0);
        }
        if (Console.IsInputRedirected) Local(-10);
        if (Console.IsOutputRedirected) Local(-11);
        if (Console.IsErrorRedirected) Local(-12);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        KeepCallerStreamsLocal();
        Console.OutputEncoding = new UTF8Encoding(false);
        bool machine = args.Contains("--json");
        try
        {
            if (args is ["_finish-uninstall", var token]) return FinishUninstall(token);
            if (args is ["mcp"]) return RunMcp();
            if (args is ["_work", var key])
            {
                Require(Regex.IsMatch(key, @"\A[a-f0-9]{32}\z"), "无效任务 ID");
                Workflow(key);
                return 0;
            }
            if (args is [] or ["desktop"] or ["desktop","--tray"])
                return RunDesktop(args.Length==2, args.Length==0 && Path.GetFileName(Self).StartsWith("AASharp-Setup",StringComparison.OrdinalIgnoreCase));
            if (args is ["uninstall"] or ["uninstall","--quiet"])
                return UninstallInteractive(args.Length==2);
            // Keep no-argument desktop startup and internal commands above
            // this point. Removing a format flag must never open an application.
            if (args[0] is "--text" or "--json") args=args[1..];
            else if (args[^1] is "--text" or "--json") args=args[..^1];
            if (args is ["mcp","--config"]) { machine=true; Console.WriteLine(Json(McpConfig())); return 0; }
            if (args is ["--help"] or ["-h"] or ["help"])
            {
                Console.WriteLine(machine ? Json(Catalog()) : HumanHelp);
                return 0;
            }
            if (args is ["--version"] or ["version"] or ["-V"])
            {
                Console.WriteLine(machine ? Json(new Obj { ["ok"]=true, ["version"]=BuildVersion }) : "AA# "+BuildVersion);
                return 0;
            }
            if (args is ["--licenses"] && !machine) { PrintLicenses(); return 0; }
            if (args is ["--bundle-info"]) { Console.WriteLine(Json(BundleInfo())); return 0; }
            if (args is ["help" or "-h" or "--help",var topic]) args=[topic,"--help"];
            if (args is ["status","--game-day","--help" or "-h"]) args=["status","--help"];
            if (args is [var command,"--help" or "-h"])
            {
                if (command=="examples") return PrintResult("examples",ExampleCommand([]),machine);
                if (LocalTopic(command) is {} usage)
                {
                    Console.WriteLine(machine ? Json(new Obj { ["ok"]=true, ["command"]=command, ["usage"]=usage }) : usage);
                    return 0;
                }
                Require(Actions.Contains(command) || ManagementActions.Contains(command),"请使用 aa# help 查看用法");
                using var session = new NativeMcp();
                Console.WriteLine(session.ToolHelp(command,machine));
                return 0;
            }
            if (args is ["mcp","--check"]) return PrintResult("mcp-check",McpCheckAsync().GetAwaiter().GetResult(),machine);
            if (args is ["examples",..]) return PrintResult("examples",ExampleCommand(args[1..]),machine);
            if (args is ["bootstrap",..])
            {
                string? zip=null;
                if (args is [..,"--maa-zip",var archive]) { zip=archive; args=args[..^2]; }
                Require(args is ["bootstrap"] or ["bootstrap","--install-only" or "--queue" or "--status"] &&
                    !(zip!=null && args.Contains("--status")), "Use aa# bootstrap [--install-only | --queue | --status]");
                return PrintResult("bootstrap",Bootstrap(args.Length==2?args[1]:"",zip),machine);
            }
            if (args is ["call", ..])
            {
                machine = true;
                Require(args.Length is 2 or 3, "Use aa# call maa_tool [JSON or -]");
                Environment.SetEnvironmentVariable("MAA_SKILL_MCP_CALL", "1");
                using var session = new NativeMcp();
                return PrintResult("call",session.Once(args[1],ParsePayload(args.Length==3 ? args[2] : "{}")),true);
            }
            if (args is ["install","--upgrade"]) args=["install","{\"upgrade\":true}"];
            if (args is ["install","--terminal"]) args=["install","{\"terminal\":true}"];
            if (args is ["install","--migrate"]) args=["install","{\"migrate\":true}"];
            if (args is ["self-update","--check-rollback"]) args=["self-update","{\"view\":\"rollback\"}"];
            if (args is ["self-update","--rollback"]) args=["self-update","{\"rollback\":true}"];
            if (args is ["setup","--resume"]) args=["setup","{\"resume\":true}"];
            if (args is ["schedule","--recent"]) args=["schedule","{\"view\":\"recent\"}"];
            if (args is ["status","--brief"]) args=["status","{\"view\":\"brief\"}"];
            if (args is ["status","--today"]) args=["status","{\"view\":\"today\"}"];
            if (args is ["status","--recent"]) args=["status","{\"view\":\"recent\"}"];
            if (args is ["status","--game-day"]) args=["status","{\"view\":\"game_day\"}"];
            if (args is ["status","--game-day",var client]) args=["status",Json(new Obj {
                ["view"]="game_day",["client"]=GameClock.ClientArgument(client) })];
            if (args is ["stop","--run",var runId] && RunId(runId)) args=["stop",Json(StopRequest(runId))];
            if (args is ["--launch","--skip-startup-auto-run"]) args=["--launch"];
            if (args is ["--launch"] or ["open"]) return PrintResult("open",OpenMaa(),machine);
            bool desktop = args.Length>0 && args[0]=="--desktop";
            if (desktop) args=args[1..];
            if (args is ["plan",var option,..] && option.StartsWith("--",StringComparison.Ordinal))
            {
                Obj preview;
                try { preview=ReadPlanOptions(args[1..]); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    return PrintResult("plan",Problem("INVALID_ARGUMENT","Use aa# plan --help."),machine);
                }
                return PrintResult("plan",desktop ? DesktopRequest("plan",preview) : Invoke("plan",preview),machine);
            }
            Require(args.Length is 1 or 2, "请使用 aa# help 查看用法");
            Require(Actions.Contains(args[0]) || ManagementActions.Contains(args[0]) || args[0]=="install",
                "未知命令或选项，请用 aa# help 查看用法");
            var payload=ParsePayload(args.Length==2 ? args[1] : "{}");
            #if !FLOW_FIXTURE
            if (!desktop && args[0] is "start" or "setup" or "verify")
                return PrintResult(args[0],CallModel(args[0],payload),machine);
#endif
            return PrintResult(args[0],desktop ? DesktopRequest(args[0],payload) : Invoke(args[0],payload),machine);
        }
        catch (Exception e) { return PrintResult("", Failure(e),machine); }
    }
#endif
}
