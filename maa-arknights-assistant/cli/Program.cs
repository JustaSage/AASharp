global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Diagnostics;
global using System.Globalization;
global using System.Text.RegularExpressions;
global using Obj = System.Text.Json.Nodes.JsonObject;
global using Arr = System.Text.Json.Nodes.JsonArray;
using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;

namespace AASharp;

internal static partial class Cli
{
    static readonly string[] Actions = ["doctor","status","settings","configure","plan","start","stop","shutdown",
        "accounts","profiles","docs","diagnose","repair","catalog","wait_event","updates","capture","capture_test","screenshot"];
    static readonly string[] Tasks = ["StartUp","Fight","Mall","Infrast","Recruit","Award","Roguelike"];
    static readonly string[] ActiveStates = ["queued","preparing","scanning","syncing","switch","remaining","daily","task","stopping"];
    static readonly JsonSerializerOptions Format = new(JsonSerializerOptions.Default) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static string Self => Environment.ProcessPath ?? throw new InvalidOperationException("无法确定当前 AA# 入口");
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
        ["examples"] = JsonNode.Parse("""
            [{"scope":"all"},{"task":"Fight","overrides":{"Fight.StagePlan":["1-7"],"Fight.TimesLimit":3,"Fight.EnableTimesLimit":true}},{"changes":{"Infrast.DormThreshold":35}}]
            """)
    };

    static Obj Dispatch(string action, Obj p)
    {
        Require(Actions.Contains(action), "无效操作，请用 aa# catalog 查看命令");
        if (action is not ("configure" or "plan" or "start" or "shutdown" or "accounts" or "docs" or "wait_event"))
            Require(p.Count == 0, "此操作不需要参数");
        switch (action)
        {
            case "catalog": return Catalog();
            case "docs":
                Require(p.Count == 1 && Str(p,"query").Trim().Length is > 0 and <= 160, "请提供 query");
                return Docs(Str(p,"query"));
            case "profiles": return Profiles(Connected());
            case "configure": return Configure(p);
            case "accounts": return Accounts(p);
            case "plan": return Plan(Connected(), p);
            case "start": return Submit(p);
            case "stop": return Stop();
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
            var failed = new Obj { ["ok"]=false, ["connected"]=false, ["error"]=e.Message, ["workflow"]=Current(),
                ["help"]=Docs("GUI 桥接 启动 日志") };
            if (action is "doctor" or "diagnose") failed["capture_tool"]="maa_capture";
            return failed;
        }
        return action switch
        {
            "status" => new Obj { ["ok"]=true, ["workflow"]=Current(), ["gui"]=Present(s) },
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

    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Obj result;
        try
        {
            if (args is ["_work", var key])
            {
                Require(Regex.IsMatch(key, @"\A[a-f0-9]{32}\z"), "无效任务 ID");
                Workflow(key);
                return 0;
            }
            if (args is [] or ["--help"] or ["-h"])
            {
                Console.WriteLine("AA#  |  Windows · .NET 10\n用法  aa# <操作> [JSON 对象或 - 从标准输入读取]\n" +
                    string.Join("  ",Actions) + "\n\n  aa# catalog\n  aa# doctor\n  aa# docs '{\"query\":\"应用保活\"}'\n" +
                    "  aa# --version\n  aa# --bundle-info\n  aa# --launch\n  aa# --licenses");
                return 0;
            }
            if (args is ["--version"]) { Console.WriteLine("AA# " + BuildVersion); return 0; }
            if (args is ["--licenses"]) { PrintLicenses(); return 0; }
            if (args is ["--bundle-info"]) { Console.WriteLine(Json(BundleInfo())); return 0; }
            if (args is ["--launch"])
            {
                using var guard=Lock();
                Require(!Active(),"已有工作流，未尝试启动 GUI");
                var gui=Connected(launch:true,skipAutoRun:true);
                Console.WriteLine(Json(new Obj { ["ok"]=true, ["connected"]=true, ["pid"]=Int(gui,"pid") }));
                return 0;
            }
            Require(args.Length is 1 or 2, "用法  aa# <操作> [JSON 对象或 -]");
            result = Dispatch(args[0], ParsePayload(args.Length == 2 ? args[1] : "{}"));
        }
        catch (Exception e)
        {
            result = new Obj { ["ok"]=false, ["error"]=e is JsonException ? "JSON 格式无效或包含重复字段" : e.Message };
        }
        Console.WriteLine(Json(result));
        return Flag(result,"ok") ? 0 : 1;
    }
}
