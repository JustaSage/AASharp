// SPDX-License-Identifier: AGPL-3.0-only
// Port of scripts/accounts.py. Only MAA's StartUp task may select an account.
namespace AASharp;

internal static partial class Cli
{
    static readonly Dictionary<string, string> AccountPackages = new()
    {
        ["Official"] = "com.hypergryph.arknights",
        ["Bilibili"] = "com.hypergryph.arknights.bilibili",
        ["txwy"] = "tw.txwy.and.arknights",
        ["YoStarKR"] = "com.YoStarKR.Arknights"
    };

    static bool SupportsAccounts(string client) => AccountPackages.ContainsKey(client);
    static Arr AccountStrings(IEnumerable<string> names) => new(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());

    static string[] ValidateAccounts(JsonNode? names, string client)
    {
        if (names is not Arr {Count: >= 1 and <= 100} array)
            throw new InvalidOperationException("请提供已完整核对的历史登录名列表");
        return AccountReader.Validate(array.Select(item => item is JsonValue value && value.TryGetValue<string>(out var text)
            ? text : throw new InvalidOperationException("账号登录名必须为字符串")), client);
    }

    static string[] Selectors(JsonNode? names, string client)
    {
        var all = ValidateAccounts(names, client);
        if (client is not ("txwy" or "YoStarKR")) return all;
        return all.Select(name => name.Split('*').OrderByDescending(part => part.Length).FirstOrDefault(part =>
            part.Length >= 2 && all.Count(other => other.Contains(part, StringComparison.OrdinalIgnoreCase)) == 1)
            ?? throw new InvalidOperationException("没有可唯一匹配的明文邮箱片段")).ToArray();
    }

    static Obj Accounts(Obj p)
    {
        Require(p.All(kv => kv.Key is "sync" or "names") &&
            (!p.ContainsKey("sync") || p["sync"] is JsonValue syncValue && syncValue.TryGetValue<bool>(out _)),
            "sync 应为布尔值");
        bool sync = Flag(p, "sync");
        Require(!p.ContainsKey("names") || sync, "使用已知登录名时请明确 sync=true");
        using var guard = Lock();
        Require(!Active(), "多步任务执行中，不能更改配置");
        Obj gui = Connected(true, skipAutoRun: true);
        string client = Str(gui, "client");
        Require(SupportsAccounts(client), "该服不支持模拟器切号");
        if (p.ContainsKey("names"))
        {
            Require(Str(gui, "platform") == "windows" && Str(gui, "connection") == "adb" && Flag(gui, "idle") &&
                Str(gui, "address").Length > 0 && !Flag(gui, "auto_detect") && !Flag(gui, "detect_once"),
                "需要空闲的 Windows MAA 和固定的模拟器连接");
            string[] names = Selectors(p["names"], client);
            // Explicit names may provision profiles, but never count as a verified live scan.
            string[] Matches(Dictionary<string, Obj> configs, string name)
            {
                var labels = new List<string>();
                foreach (var (label, cfg) in configs)
                {
                    if (Str(cfg, "client") != client || Str(cfg, "connection") != Str(gui, "connection") ||
                        Str(cfg, "address") != Str(gui, "address")) continue;
                    try { if (Wake(cfg) == name) labels.Add(label); }
                    catch (InvalidOperationException) { /* Profiles without a usable StartUp task. */ }
                }
                return labels.ToArray();
            }
            var before = ProfileInventory(gui);
            string[] missing = names.Where(n => Matches(before, n).Length == 0).ToArray();
            if (missing.Length > 0) SyncAccounts(gui, missing);
            var after = ProfileInventory(gui);
            var matched = names.Select(n => Matches(after, n)).ToArray();
            Require(matched.All(group => group.Length > 0), "未能从官方配置回读全部登录目标");
            return new Obj { ["ok"] = true, ["source"] = "provided", ["synced"] = matched.Length,
                ["profiles"] = new Arr(matched.Select(group => (JsonNode?)AccountStrings(group)).ToArray()) };
        }
        gui = ResolveDevice(gui);
        var found = Scan(gui);
        if (sync && Flag(found, "ok") && Flag(found, "complete"))
        {
            var names = Selectors(found["accounts"], client);
            SyncAccounts(gui, names);
            found["synced"] = names.Length;
        }
        return found;
    }

    static void SyncAccounts(Obj gui, string[] names)
    {
        var current = Rpc("status");
        Require(Same(gui, current) && Flag(current, "idle") && !Flag(current, "auto_detect"),
            "GUI 已接管或切换设备，未同步");
        Obj receipt = Rpc("sync", new Obj { ["pid"] = Int(gui, "pid"), ["accounts"] = AccountStrings(names),
            ["expected_profile"] = Str(gui, "profile"), ["client"] = Str(gui, "client"), ["address"] = Str(gui, "address") });
        Require(Int(receipt, "count", -1) == names.Length, "GUI 未确认完整账号数量");
    }

    static Obj Scan(Obj gui, Action? cancel = null, bool prepareSwitch = false, bool setupOnly = false)
    {
        string client = Str(gui, "client");
        Require(SupportsAccounts(client), "此客户端不支持切号");
        Require(!Flag(gui, "auto_detect"), "请关闭每次自动检测，避免 MAA 切换设备");
        var (adb, address) = Emulator(gui, cancel);
        Obj Guard()
        {
            cancel?.Invoke();
            var recent = Rpc("status");
            if (!Flag(recent, "idle") || !Same(gui, recent) || Flag(recent, "auto_detect") ||
                Str(recent, "adb") != Str(gui, "adb"))
                throw new OperationCanceledException("GUI 已接管或切换设备，停止读取账号");
            return recent;
        }
        Guard();
        bool first = true;
        byte[] Capture()
        {
            var extras = Guard()["mumu_capture"];
            Require(!(Flag(extras, "preset_active") && Flag(extras, "enabled") && Flag(extras, "bridge_connection")),
                "MuMu 显式桥接索引可能指向另一个实例，无法将该截图与 ADB 账号导航绑定");
            if (first && extras?["connected"]?.GetValueKind() == JsonValueKind.False)
            {
                Obj reply = Rpc("capture_connect", new Obj { ["pid"] = Int(gui, "pid"), ["address"] = address,
                    ["client"] = client }, 45);
                Require(Int(reply, "pid") == Int(gui, "pid") && Str(reply, "address") == address &&
                    Str(reply, "client") == client, "MAA 截图连接回执与目标不符");
                Guard();
            }
            first = false;
            return CaptureFrame(gui);
        }

        var device = new AccountReader.Device(adb, address, client, Str(gui, "maa_dir"), () => Guard(), Capture);
        try
        {
            device.EnsureGame(launch: !setupOnly);
            AccountReader.Observation ReadPage()
            {
                var page = device.Page();
                if (setupOnly && page.Step is not ("" or "进入标题页" or "账号管理" or "帳號管理" or "展开账号列表" or "展开登录记录"))
                    throw new InvalidOperationException("游戏已离开登录页，未返回标题或切换账号");
                return page;
            }
            var result = AccountReader.ScanList(client, ReadPage, device.Act, prepareSwitch, Thread.Sleep, setupOnly:setupOnly);
            Guard();
            return result;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or FormatException)
        {
            // No partial roster, no retained verification screen, and no extra capture after an RPC failure.
            cancel?.Invoke();
            string reason = ex is InvalidOperationException or TimeoutException ? ex.Message : "游戏画面、ADB 或本机视觉组件未就绪";
            var result = new Obj { ["ok"] = false, ["complete"] = false, ["accounts"] = new Arr(), ["selectors"] = new Arr(),
                ["source"] = "", ["pages"] = 0, ["reason"] = reason,
                ["guidance"] = "账号管理列表已展开时保留现场，按失败原因核对历史行。列表上方的当前账号栏可与历史行显示同一登录名。未确认列表完整前不要同步或执行全账号任务。遇到登录、验证或删除提示应停止。" };
            if (ex is AccountReader.SensitivePageException) result["sensitive"] = true;
            else if (!setupOnly && device.Diagnostic is { } png)
            {
                try
                {
                    string path = Path.Combine(Dir, $"screen-{Guid.NewGuid():N}.png");
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        output.Write(png);
                    result["screenshot"] = Path.GetFullPath(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            return result;
        }
    }

    static partial class AccountReader
    {
        static readonly Regex Phone = new(@"\A[0-9]{3}\*{4}[0-9]{4}\z");
        static readonly Regex Email = new(@"\A[a-zA-Z0-9._+*-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}\z", RegexOptions.NonBacktracking);
        static readonly Regex Sensitive = new(
            "删除账号|移除账号|注销账号|验证码登录|输入验证码|确认退出|是否退出|清除登录|重新验证|密码登录|实名认证|请输入密码|帐号注销|验证码|密码|二次验证|安全验证|인증번호|비밀번호|password|passcode",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly HashSet<string> Headings = ["登录记录", "历史账号", "切换账号", "账号列表", "历史登录账号", "帳號列表", "登入記錄", "계정 목록"];
        static readonly HashSet<string> Manage = ["账号管理", "帳號管理"];
        static readonly HashSet<string> Expand = ["展开账号列表", "历史账号列表", "显示历史账号", "展开登录记录", "展開帳號列表", "계정 목록 펼치기"];

        internal class SensitivePageException(string reason) : InvalidOperationException(reason);

        internal readonly record struct Box(int L, int T, int R, int B);
        internal sealed record Observation
        {
            public string Source { get; init; } = "windows-ocr+maa";
            public string Step { get; init; } = "";
            public string Blocked { get; init; } = "";
            public bool Sensitive { get; init; }
            public bool RetainsLogin { get; init; }
            public Box Bounds { get; init; }
            public bool Scroll { get; init; }
            public string[] Current { get; init; } = [];
            public (int Y, string Name)[] Signature { get; init; } = [];
            public string[] Rows => Signature.Select(r => r.Name).ToArray();
            public bool NeedsHistoryMatch { get; init; }
            public bool ExpandedOfficial { get; init; }
            public Box? Fold { get; init; }
        }

        static Observation Block(string message, bool sensitive = false) => new() { Blocked = message, Sensitive = sensitive };
        static string Normalized(string name) => name.Normalize(NormalizationForm.FormKC).Trim();
        static string? Row(string raw, string client, bool explicitName = false)
        {
            string name = Normalized(raw);
            if (client == "Bilibili") return explicitName && name.Length != 0 ? name : null;
            name = Regex.Replace(name, @"\s+", "").Replace('✱', '*');
            return (client == "Official" ? Phone : Email).IsMatch(name) ? name : null;
        }

        static bool Printable(Rune rune) => rune.Value == ' ' || Rune.GetUnicodeCategory(rune) is not
            (UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse
             or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

        internal static string[] Validate(IEnumerable<string> names, string client)
        {
            Require(SupportsAccounts(client), "当前移动客户端不支持 MAA 已登录账号切换");
            string[] result = names.Select(Normalized).ToArray();
            Require(result.Length is >= 1 and <= 100, "请提供已完整核对的历史登录名列表");
            foreach (string name in result)
            {
                Require(name.Length > 0 && name.EnumerateRunes().Count() <= 128 && name.EnumerateRunes().All(Printable)
                    && !name.Contains('…') && !name.Contains("..."), "登录名为空、截断或含有不可见字符");
                if (client == "Official") Require(Phone.IsMatch(name), "请使用界面显示的完整脱敏手机号，例如 123****8901");
                if (client is "txwy" or "YoStarKR") Require(Email.IsMatch(name), "需要完整可辨认的邮箱显示名，不能用昵称代替");
                if (client == "Bilibili") Require(!Headings.Contains(name) && !Manage.Contains(name) && !Expand.Contains(name)
                    && !Regex.IsMatch(name, "登录|登出|删除|上次|密码|注册|验证码|注销|切换账号"), "B 服登录名与界面按钮混淆，需要核对");
            }
            // MAA uses a substring match. Reject duplicate/overlapping identifiers, including Unicode folds.
            var folded = result.Select(n => n.Replace("ß", "ss").Replace("ẞ", "ss").ToUpperInvariant()).ToArray();
            Require(!folded.Any(n => folded.Count(other => other.Contains(n, StringComparison.Ordinal)) > 1),
                "登录名重复或互相包含，MAA 模糊匹配不能唯一定位");
            return result;
        }
    }
}
