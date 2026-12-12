// SPDX-License-Identifier: AGPL-3.0-only
// MAA v6.23.3 template names and regions follow resource/tasks/tasks.json and UiTheme/QuickSwitch.json.
using System.Buffers.Binary;

namespace AASharp;

internal static partial class Cli
{
    static partial class AccountReader
    {
        static string Templates(string maaDir, string client)
        {
            var result = new Arr();
            if (string.IsNullOrWhiteSpace(maaDir) || !Path.IsPathRooted(maaDir)) return "[]";
            var root = Path.Combine(maaDir, "resource");
            if (!Directory.Exists(Path.Combine(root, "template")) && Directory.Exists(Path.Combine(maaDir, "template")))
                root = maaDir;
            var standard = Path.Combine(root, "template");
            var regional = Path.Combine(root, "global", client, "resource", "template");
            void Add(string name, string relative, int[] roi, bool useRegional = false)
            {
                string file = Path.Combine(useRegional ? regional : standard, relative);
                if (!File.Exists(file)) file = Path.Combine(standard, relative);
                if (!File.Exists(file)) return;
                void Register(string key) => result.Add(new Obj { ["name"] = key, ["file"] = Path.GetFullPath(file),
                    ["roi"] = new Arr(roi.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()) });
                Register(name);
                if (client == "Official" && name == "AccountManagerTrashButton") Register("OfficialTrashCandidate");
                if (client == "Official" && name == "AccountManagerListAccount") Register("OfficialCollapse");
            }
            void Manager(string name, int[] roi) => Add(name, $"WakeUp/AccountManager/{name}.png", roi, true);
            Manager("AccountManager", [693, 655, 310, 54]);
            Manager("AccountManagerOfficial", [570, 165, 140, 80]);
            Manager("AccountManagerListAccount", client switch
            {
                "txwy" => [860, 240, 90, 90], "YoStarKR" => [830, 280, 85, 65], _ => [770, 315, 85, 65]
            });
            Manager(client == "Bilibili" ? "AccountManagerTrashButtonBili" : "AccountManagerTrashButton", client switch
            {
                "Bilibili" => [770, 270, 50, 280], "txwy" => [790, 370, 35, 150],
                "YoStarKR" => [810, 320, 105, 235], _ => [790, 375, 50, 175]
            });
            Add("GameStart", "WakeUp/GameStart.png", [550, 600, 200, 120], true);
            if (client is "Official" or "Bilibili")
            {
                Add("Settings", "WakeUp/AccountManager/Settings.png", [20, 15, 55, 50]);
                Add("MainUI", "UiTheme/SwitchTheme/SwitchTheme@ToggleSettingsMenu.png", [227, 327, 159, 152]);
                Add("MainUI2", "UiTheme/SwitchTheme/SwitchTheme@ToggleSettingsMenu-v2.png", [227, 327, 159, 152]);
                Add("BackToTitle", "WakeUp/AccountManager/AccountLogout.png", [40, 610, 66, 75]);
                Add("ReturnConfirm", "PopupConfirm.png", [630, 445, 650, 95]);
            }
            if (client == "Official")
            {
                Add("StageReturn", "ReturnButton/Return.png", [0, 0, 180, 80]);
                Add("StageMenu", "QuickSwitch/Menu.png", [197, 0, 144, 134]);
                Add("StageHome", "QuickSwitch/Home.png", [11, 206, 164, 149]);
            }
            return result.ToJsonString();
        }

        static (int Width, int Height) Size(byte[] png)
        {
            Require(png.Length >= 24 && png.AsSpan(0, 8).SequenceEqual(new byte[] {137, 80, 78, 71, 13, 10, 26, 10}),
                "未取得有效的游戏 PNG 截图");
            int w = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
            int h = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
            Require(w is > 0 and <= 8192 && h is > 0 and <= 8192, "截图尺寸无效");
            return (w, h);
        }

        internal static Observation Vision(byte[] png, string maaDir, string client)
        {
            var (width, height) = Size(png);
            if (Math.Abs((double)width / height - 16.0 / 9) > .04) return Block("当前画面非 16:9，官方模板坐标不适用");
            // Only trusted code is passed to PowerShell. OCR data never becomes command text.
            string path = Path.Combine(Path.GetTempPath(), $"maa-account-{Guid.NewGuid():N}.png");
            var image = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (image) image.Write(png);
                string shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                var info = new ProcessStartInfo(shell) { CreateNoWindow = true, RedirectStandardOutput = true,
                    RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false,
                    StandardOutputEncoding = Encoding.UTF8 };
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(ResourceText("AccountsVision.ps1")));
                foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded })
                    info.ArgumentList.Add(arg);
                info.Environment["MAA_VIEW"] = path;
                info.Environment["MAA_VISION_CLIENT"] = client;
                info.Environment["MAA_TEMPLATES"] = Templates(maaDir, client);
                using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动 Windows OCR");
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(28000))
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    process.WaitForExit(2500);
                    throw new TimeoutException("Windows 模板识别超时，已停止");
                }
                Task.WaitAll(output, error);
                if (process.ExitCode != 0) return Block("Windows 模板识别未能运行，请检查 Windows PowerShell 与本机 OCR 语言包");
                if (JsonNode.Parse(output.Result.TrimStart('\uFEFF')) is not Obj data)
                    return Block("Windows 模板识别未能返回结果");
                return VisualPage(data, client, width, height);
            }
            finally { File.Delete(path); }
        }

        readonly record struct Label(string Text, int X, int Y);
        static int Round(double value) => checked((int)Math.Round(value));
        static int[] Hit(Obj data, string name) => data["hits"]?[name] is Arr hits ?
            hits.Select(v => v!.GetValue<int>()).ToArray() : [];
        static IEnumerable<(int X, int Y)> Centers(int[] coordinates)
        {
            Require(coordinates.Length % 2 == 0, "模板标记坐标不完整");
            for (int i = 0; i < coordinates.Length; i += 2)
                yield return (coordinates[i], coordinates[i + 1]);
        }

        static string StripBadge(string text) => text.EndsWith("最近", StringComparison.Ordinal) ? text[..^2] : text;

        // The current account above the list is not an extra history row. Each actual row must
        // have one independent anchor and all matched crops must agree on the visible digits.
        static Observation? OfficialList(List<Label> labels, Obj data)
        {
            var icons = Centers(Hit(data, "AccountManagerTrashButton")).ToList();
            foreach (var point in Centers(Hit(data, "OfficialTrashCandidate")))
                if (!icons.Any(i => Math.Abs(point.X - i.X) <= 10 && Math.Abs(point.Y - i.Y) <= 10))
                    icons.Add(point);
            var history = labels.Where(t => t.X is > 480 and < 775 && t.Y is >= 375 and <= 550).ToArray();
            var mismatch = Block("历史账号行和删除图标未能逐行对应，无法确认完整列表");
            List<(string Name, int Y)> phones = [];
            const string prefix = @"\A([0-9]{3})[*✱“”‘’""'\x60.·]{1,5}";
            foreach (var (text, _, y) in history)
            {
                string? value = Row(StripBadge(text), "Official");
                var damaged = Regex.Match(StripBadge(Normalized(text)), prefix + @"([0-9]{4,5})\z");
                if (value == null && !damaged.Success)
                {
                    if (Regex.IsMatch(text, @"[*＊✱]{2,}|…|\.{3}")) return mismatch;
                    continue;
                }
                var cropsForRow = (data["row_phones"] as Arr ?? []).Where(r => Math.Abs(Int(r, "y") - y) <= 18).ToArray();
                var reads = cropsForRow.Select(r => Row(Str(r, "text"), "Official")).OfType<string>().Distinct().ToArray();
                if (value != null)
                {
                    if (reads.Any(read => read != value)) return mismatch;
                }
                else
                {
                    // Windows OCR may join the green 最近 badge to the final digit.
                    // Use only exact masks from two different crops ending before the
                    // badge. Never derive an account by truncating the full line.
                    string suffix = damaged.Groups[2].Value;
                    if (suffix.Length == 5)
                    {
                        var anchors = icons.Where(i => Math.Abs(i.Y - y) <= 18).ToArray();
                        if (anchors.Length != 1 || reads.Length != 1 ||
                            cropsForRow.Where(r => Int(r, "y") == anchors[0].Y && Flag(r, "recent") &&
                                Row(Str(r, "text"), "Official") == reads[0])
                            .Select(r => Int(r, "width")).Where(w => w is 122 or 124).Distinct().Count() != 2)
                            return Block("账号行末尾多出一位，未能通过「最近」标记和两次独立识别核对");
                    }
                    if (reads.Length != 1 || reads[0][..3] != damaged.Groups[1].Value ||
                        reads[0][^4..] != suffix[..4]) return mismatch;
                    value = reads[0];
                }
                phones.Add((value, y));
            }
            var notes = history.Where(t => t.Text.StartsWith("上次", StringComparison.Ordinal) ||
                Regex.IsMatch(t.Text, @"(?:分钟|小时|天)前\z")).ToArray();
            if (icons.Count == 0 && phones.Count == 0 && notes.Length == 0) return null;
            if (icons.Count != phones.Count) return mismatch;
            List<(int Y, string Name)> rows = [];
            HashSet<int> used = [];
            foreach (var (_, cy) in icons.OrderBy(point => point.Y))
            {
                var candidates = Enumerable.Range(0, phones.Count).Where(i => Math.Abs(phones[i].Y - cy) <= 18).ToArray();
                if (candidates.Length != 1 || !used.Add(candidates[0])) return mismatch;
                rows.Add((cy, phones[candidates[0]].Name));
            }
            if (notes.Any(note => !phones.Any(phone => (note.Y - phone.Y) is > 0 and < 48))) return mismatch;
            var header = labels.Where(t => t.X is > 365 and < 930 && t.Y is > 240 and < 375).Select(t => t.Text).ToArray();
            var direct = header.Select(text => Row(StripBadge(text), "Official")).OfType<string>().ToArray();
            var crops = (data["header_phones"] as Arr ?? []).Select(t => Row(t!.GetValue<string>(), "Official")).OfType<string>();
            var current = direct.Concat(crops).Distinct().ToArray();
            if (current.Length != 1) return Block("列表上方的当前账号未能唯一辨认");
            foreach (var text in header)
            {
                var damaged = Regex.Match(StripBadge(Normalized(text)), prefix + @"([0-9]{4,5})\z");
                if (damaged.Success && (current[0][..3] != damaged.Groups[1].Value ||
                    !damaged.Groups[2].Value.Contains(current[0][^4..], StringComparison.Ordinal)))
                    return Block("当前栏的可见数字与局部识别结果不一致");
            }
            return new Observation { Signature = rows.ToArray(), Current = current, NeedsHistoryMatch = direct.Length == 0,
                ExpandedOfficial = true, Scroll = true };
        }

        internal static Observation VisualPage(Obj data, string client, int width, int height)
        {
            var labels = new List<Label>();
            foreach (var line in data["lines"] as Arr ?? [])
            {
                if (line?["words"] is not Arr {Count: > 0} words) continue;
                string text = string.Concat(words.Select(word => Str(word, "text")));
                if (Sensitive.IsMatch(text)) return Block("登录或验证提示，已停止", true);
                labels.Add(new Label(text, Round(words.Average(w => Num(w, "x")) * 1280 / width),
                    Round(words.Average(w => Num(w, "y")) * 720 / height)));
            }
            int[] Hits(string name) => Hit(data, name);
            bool Unique(string name) => Hits(name).Length == 2;
            int X(int x) => Round(x * (double)width / 1280);
            int Y(int y) => Round(y * (double)height / 720);
            Box Region(int l, int t, int r, int b) => new(X(l), Y(t), X(r), Y(b));
            Observation Tap(string step, int[] point) => new() { Step = step,
                Bounds = new Box(X(point[0])-2, Y(point[1])-2, X(point[0])+2, Y(point[1])+2) };
            if (client == "Official" && Unique("AccountManagerOfficial"))
            {
                var official = OfficialList(labels, data);
                if (official != null)
                {
                    if (official.Blocked != "") return official;
                    Box? fold = Unique("OfficialCollapse") ? Tap("收起账号列表", Hits("OfficialCollapse")).Bounds : null;
                    return official with { Bounds = Region(480, 375, 775, 550), Fold = fold };
                }
            }
            var trash = Hits(client == "Bilibili" ? "AccountManagerTrashButtonBili" : "AccountManagerTrashButton");
            if (trash.Length > 0)
            {
                List<(int, string)> rows = [];
                foreach (var (cx, cy) in Centers(trash).OrderBy(p => p.Y))
                {
                    var names = labels.Where(t => t.X > 320 && t.X < cx - 10 && Math.Abs(t.Y - cy) <= 18)
                        .Select(t => Row(t.Text, client, true)).OfType<string>().Distinct().ToArray();
                    if (names.Length != 1) return Block("历史列表有账号行无法唯一辨认，需查看本地截图");
                    rows.Add((cy, names[0]));
                }
                (int left, int top, int right, int bottom) = client switch
                {
                    "Bilibili" => (420, 270, 760, 550), "txwy" => (420, 370, 775, 520),
                    "YoStarKR" => (465, 320, 795, 555), _ => (480, 375, 775, 550)
                };
                string[] current = client == "Bilibili" ? [] : labels.Where(t =>
                        t.X is > 365 and < 930 && t.Y > 240 && t.Y < Math.Min(top, 375))
                    .Select(t => Row(t.Text, client)).OfType<string>().Distinct().ToArray();
                if (current.Length > 1) return Block("列表之外有多个可能的当前登录名");
                return new Observation { Signature = rows.ToArray(), Current = current, Scroll = true,
                    Bounds = Region(left, top, right, bottom) };
            }
            if (client != "Bilibili" && Unique("AccountManagerListAccount") && (Hits("AccountManagerOfficial").Length > 0 ||
                labels.Any(t => t.X is > 340 and < 930 && t.Y is > 240 and < 370 && Row(t.Text, client) != null)))
                return Tap("展开账号列表", Hits("AccountManagerListAccount"));
            if (client is "Official" or "Bilibili" && Unique("AccountManager")) return Tap("账号管理", Hits("AccountManager"));
            foreach (var (text, x, y) in labels)
            {
                if (Manage.Contains(text) && x is > 690 and < 1010 && y is > 650 and < 714) return Tap(text, [x, y]);
                if (client == "Bilibili" && text == "上次登录" && x is > 311 and < 973 && y is > 167 and < 433 &&
                    labels.Any(t => t.Text == "登录记录")) return Tap("展开登录记录", [x, y]);
            }
            if (Unique("GameStart")) return Tap("进入标题页", Hits("GameStart"));
            if (client is "Official" or "Bilibili")
            {
                if (Unique("Settings") && (Hits("MainUI").Length > 0 || Hits("MainUI2").Length > 0))
                    return Tap("主界面设置", Hits("Settings"));
                if (Unique("ReturnConfirm"))
                {
                    var lines = labels.Where(t => t.X is > 180 and < 1100 && t.Y is > 190 and < 460)
                        .Select(t => (Text: Regex.Replace(t.Text, @"[，。,.？！?!\s]", ""), t.Y)).ToArray();
                    const string caption = "即将返回登录界面是否继续";
                    if (lines.Length == 2 && lines[0].Text == caption &&
                        lines[1].Text.TrimStart('*', '＊') == "该账号将保留在登录列表中便于下次快捷登录" &&
                        (lines[1].Y - lines[0].Y) is >= 12 and <= 64)
                        return Tap("确认仅返回登录界面", Hits("ReturnConfirm")) with { RetainsLogin = true };
                    if (string.Concat(lines.Select(t => t.Text)) == caption) return Tap("确认仅返回登录界面", Hits("ReturnConfirm"));
                    return Block("未能核对返回标题的确认内容");
                }
                if (Unique("BackToTitle")) return Tap("返回标题入口", Hits("BackToTitle"));
            }
            if (client == "Official" && !Flag(data, "ocr_error") && Hits("ReturnConfirm").Length == 0)
            {
                if (Unique("StageHome")) return Tap("快捷菜单首页", Hits("StageHome"));
                bool Has(string text, int l, int r, int t, int b) =>
                    labels.Any(a => a.Text == text && l < a.X && a.X < r && t < a.Y && a.Y < b);
                if (Unique("StageMenu") && Unique("StageReturn") && Has("敌方情报", 965, 1095, 355, 415) &&
                    Has("地图", 1110, 1250, 355, 415) && Has("代理指挥", 1040, 1250, 565, 620))
                    return Tap("关卡快捷菜单", Hits("StageMenu"));
            }
            return Block(Flag(data, "ocr_error") ? "Windows OCR 不可用" : "无法确认账号列表入口");
        }
    }
}
