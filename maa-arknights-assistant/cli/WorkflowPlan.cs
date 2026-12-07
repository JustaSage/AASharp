// SPDX-License-Identifier: CC0-1.0
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    private static Arr SortedSetArray(IEnumerable<string> values) =>
        new(values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    private static string Pin(JsonNode value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Json(value))));

    private static string RosterPin(JsonNode? names, string client) =>
        Pin(SortedSetArray(ValidateAccounts(names, client)));

    private static Obj Plan(Obj s, Obj p)
    {
        if (Str(p, "scope") == "profiles") return ProfilePlan(s, p).Preview;
        Require(p.All(k => k.Key is "scope" or "task" or "overrides" or "allow" or "expected_accounts"),
            "不支持的计划字段");
        var scope = p.ContainsKey("scope") ? Str(p, "scope") : "current";
        var task = Str(p, "task");
        Require(scope is "current" or "all", "scope 只能为 current、all 或 profiles");
        Require(p["task"] is null || Tasks.Contains(task), "未知任务类型");
        Require(scope != "all" || task is "" or "Fight", "全账号支持日常或单独作战");
        if (scope == "all" && task == "Fight")
            Require(Str(s, "platform") == "windows", "免同步的全账号单独作战仅支持 Windows");
        if (p.ContainsKey("expected_accounts"))
        {
            Require(scope == "all", "预期登录列表仅适用于全账号扫描");
            RosterPin(p["expected_accounts"], Str(s, "client"));
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal);
        if (p.ContainsKey("allow"))
        {
            Require(p["allow"] is Arr, "未知授权项");
            foreach (var entry in p["allow"]!.AsArray())
            {
                var permission = entry?.GetValue<string>();
                Require(permission is "stone" or "free_gacha" or "medicine", "未知授权项");
                allowed.Add(permission!);
            }
        }
        var changes = new Obj();
        if (p.ContainsKey("overrides"))
        {
            changes = p["overrides"] as Obj ?? throw new InvalidOperationException("请提供非空 GUI 字段变更");
            Validate(changes, true);
            VerifyFields(s, changes);
        }

        var selected = new Arr();
        var risks = new HashSet<string>(StringComparer.Ordinal);
        var rows = s["tasks"]!.AsArray().Select(n => n!.AsObject()).ToArray();
        foreach (var row in rows)
        {
            var kind = Str(row, "type");
            if (!(task.Length > 0 ? kind == task : Flag(row, "enabled")) ||
                (scope == "all" && kind == "StartUp")) continue;
            var settings = row["settings"]!.DeepClone().AsObject();
            foreach (var (name, value) in changes)
                if (name.StartsWith(kind + ".", StringComparison.Ordinal))
                    settings[name[(kind.Length + 1)..]] = value?.DeepClone();
            switch (kind)
            {
                case "StartUp":
                    // A current-account request must never inherit an old switch selector.
                    settings["AccountSwitchEnabled"] = false;
                    settings["AccountName"] = "";
                    break;
                case "Fight":
                    if (Str(s, "platform") == "windows")
                        Require(settings["UseExpireMedicineForActivity"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
                            "当前桥接无法核对活动临期药，请更新并重新加载 Windows 桥接");
                    if (settings.ContainsKey("UseStone") && settings["UseStone"]?.GetValueKind() != JsonValueKind.False)
                        risks.Add("stone");
                    if ((settings.ContainsKey("UseMedicine") && settings["UseMedicine"]?.GetValueKind() != JsonValueKind.False)
                        || Flag(settings, "UseExpiringMedicine") || Flag(settings, "UseExpireMedicineForActivity"))
                        risks.Add("medicine");
                    break;
                case "Award":
                    if (Flag(settings, "FreeGacha")) risks.Add("free_gacha");
                    break;
            }
            selected.Add(new Obj { ["type"] = kind, ["settings"] = settings });
        }
        Require(selected.Count > 0 && (task.Length == 0 || selected.Count == 1), "没有可执行任务或同名任务不唯一");
        Require(changes.All(c => selected.Any(t => Str(t, "type") == c.Key.Split('.')[0])), "临时设置包含不运行的任务");
        var result = new Obj
        {
            ["ok"] = true, ["scope"] = scope, ["client"] = Str(s, "client"),
            ["address"] = s["address"]?.DeepClone(), ["tasks"] = selected,
            ["hazards"] = s["hazards"]?.DeepClone() ?? new Arr(),
            ["missing_allow"] = SortedSetArray(risks.Except(allowed))
        };
        if (scope == "all")
        {
            if (task.Length > 0)
                Require(!Flag(s, "detect_once"), "全账号单独作战需要固定设备，请先完成 GUI 的首次连接检测");
            Require(!rows.Any(OneTimeTask), "GUI 队列含单次勾选，切号后会重置。请先明确每个任务的长期勾选状态");
            Require(SupportsAccounts(Str(s, "client")) && Str(s, "connection") == "adb", "该服或连接方式不支持模拟器多账号切换");
            Require(rows.Count(r => Str(r, "type") == "StartUp") == 1, "请在 GUI 保留唯一的开始唤醒任务");
            Require(!Flag(s, "auto_detect"), "多账号需关闭每次自动检测并固定目标设备");
            result["sync"] = task.Length == 0;
            if (p.ContainsKey("expected_accounts")) result["expected_count"] = p["expected_accounts"]!.AsArray().Count;
        }
        return result;
    }

    private static bool OneTimeTask(JsonNode? row) =>
        row?["settings"] is Obj settings && settings.ContainsKey("IsEnable") && settings["IsEnable"] is null;

    private static void CheckPlan(Obj gui, Obj preview)
    {
        Require(Flag(gui, "idle"), "GUI 正忙，未接管或重启当前任务");
        var hazards = preview["hazards"]!.AsArray();
        var missing = preview["missing_allow"]!.AsArray();
        Require(hazards.Count == 0, "GUI 的脚本或结束动作可能干扰运行 " + string.Join(", ", hazards));
        Require(missing.Count == 0, "请核对资源授权 " + string.Join(", ", missing));
    }

    private static (Obj Row, string Account, string Pin) ProfileSpec(Obj s, Obj p)
    {
        Require(SupportsAccounts(Str(s, "client")) && Str(s, "connection") == "adb" && Str(s, "address").Length > 0 &&
            !Flag(s, "auto_detect") && !Flag(s, "detect_once"), "配置需指向支持切号的固定模拟器和客户端");
        var tasks = s["tasks"]!.AsArray();
        Require(!tasks.Any(OneTimeTask), "配置包含单次勾选，无法稳定轮换");
        Require(!tasks.Any(t => Flag(t, "enabled") && Str(t, "type") == "Custom"), "配置含有需从 GUI 手动执行的自定义任务");
        var account = Wake(s);
        var request = new Obj();
        foreach (var key in new[] { "allow", "overrides" })
            if (p.ContainsKey(key)) request[key] = p[key]?.DeepClone();
        var row = Plan(s, request);
        var selected = row["tasks"]!.AsArray();
        var startup = selected.Single(t => Str(t, "type") == "StartUp")!;
        selected.Remove(startup);
        startup["settings"]!["AccountSwitchEnabled"] = true;
        startup["settings"]!["AccountName"] = "[已设置]";
        selected.Insert(0, startup);
        row["scope"] = "profiles";
        row["profile"] = Str(s, "profile");
        // GUI field order is immaterial. Bind the hidden login name to the
        // actual two-phase queue while keeping it out of status and receipts.
        return (row, account, Pin(new Arr(CanonicalPlan(row), account)));
    }

    private static JsonNode? CanonicalPlan(JsonNode? item) => item switch
    {
        Obj o => new Obj(o.OrderBy(k => k.Key, StringComparer.Ordinal)
            .Select(k => KeyValuePair.Create(k.Key, CanonicalPlan(k.Value)))),
        Arr a => new Arr(a.Select(CanonicalPlan).ToArray()),
        _ => item?.DeepClone()
    };

    private static (Obj Preview, Obj Pins) ProfilePlan(Obj gui, Obj p)
    {
        Require(p.All(k => k.Key is "scope" or "profiles" or "allow" or "overrides"), "多配置计划含有未支持的字段");
        var names = p["profiles"] as Arr;
        Require(names is { Count: > 0 } && names.All(n => n?.GetValueKind() == JsonValueKind.String &&
            n.GetValue<string>().Length > 0) && names.Select(n => n!.GetValue<string>()).Distinct().Count() == names.Count,
            "请按执行顺序提供不重复的官方配置全名");
        var configs = ProfileInventory(gui);
        var pins = new Obj();
        var runs = new Arr();
        var targets = new List<(string Client, string Address, string Account)>();
        foreach (var name in names!.Select(n => n!.GetValue<string>()))
        {
            Require(configs.ContainsKey(name), "找不到指定的官方配置 " + name);
            (Obj row, string account, string pin) spec;
            try { spec = ProfileSpec(configs[name], p); }
            catch (InvalidOperationException e) { throw new InvalidOperationException(name + "：" + e.Message); }
            var client = Str(spec.row, "client");
            var address = Str(spec.row, "address");
            Require(!targets.Any(t => client == t.Client && address == t.Address &&
                (t.Account.Contains(spec.account, StringComparison.OrdinalIgnoreCase) ||
                 spec.account.Contains(t.Account, StringComparison.OrdinalIgnoreCase))),
                "同一客户端与设备的多个配置含有相同或互相包含的登录名");
            targets.Add((client, address, spec.account));
            pins[name] = spec.pin;
            runs.Add(spec.row);
        }
        Arr Union(string key) => SortedSetArray(runs.SelectMany(x => x![key]!.AsArray()).Select(x => x!.GetValue<string>()));
        return (new Obj { ["ok"] = true, ["scope"] = "profiles", ["runs"] = runs,
            ["hazards"] = Union("hazards"), ["missing_allow"] = Union("missing_allow") }, pins);
    }
}
