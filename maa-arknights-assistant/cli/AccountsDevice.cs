// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
using System.Xml;
using System.Xml.Linq;

namespace AASharp;

internal static partial class Cli
{
    static partial class AccountReader
    {
        static readonly Regex AccountField = new(@"(?:account|login|user|history)[_-]?(?:name|phone|email|nick(?:name)?|id|label|text)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ListField = new(@"(?:account|login|user|history)[_-]?(?:list|recycler|records|history)|listview|recyclerview",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static Observation? XmlPage(string raw, string client)
        {
            int start = raw.IndexOf("<hierarchy", StringComparison.Ordinal), end = raw.IndexOf("</hierarchy>", StringComparison.Ordinal);
            if (start < 0 || end < start || raw.Length > 4_000_000 || raw.Contains("<!DOCTYPE", StringComparison.Ordinal)) return null;
            using var reader = XmlReader.Create(new StringReader(raw[start..(end + 12)]),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            XElement root = XElement.Load(reader);
            List<(XElement Node, string Key, string Text, Box Bounds)> nodes = [];
            List<(XElement Node, string Key, Box Bounds)> containers = [];
            static string Attr(XElement n, string key) => (string?)n.Attribute(key) ?? "";
            foreach (var n in root.Descendants("node"))
            {
                if (Attr(n, "package") != AccountPackages[client] || Attr(n, "visible-to-user") == "false") continue;
                if (Attr(n, "password") == "true") return Block("登录验证页", true);
                string type = Attr(n, "class");
                if (type.Contains("EditText", StringComparison.Ordinal)) continue;
                var coords = Regex.Matches(Attr(n, "bounds"), @"-?[0-9]+").Select(m =>
                    int.TryParse(m.Value, out int i) ? i : -1).ToArray();
                if (coords.Length != 4 || coords[0] < 0 || coords[1] < 0 || coords[2] <= coords[0] || coords[3] <= coords[1]) continue;
                Box box = new(coords[0], coords[1], coords[2], coords[3]);
                string key = Attr(n, "resource-id").Split('/')[^1];
                string text = Attr(n, "text");
                text = (text.Length > 0 ? text : Attr(n, "content-desc")).Trim();
                if (text.Length > 0)
                {
                    if (AccountNames.Sensitive.IsMatch(text)) return Block("出现验证或账号操作提示", true);
                    nodes.Add((n, key, text, box));
                }
                if (ListField.IsMatch(key) || ListField.IsMatch(type) || Attr(n, "scrollable") == "true")
                    containers.Add((n, key, box));
            }
            foreach (var (container, key, bounds) in containers)
            {
                if (!ListField.IsMatch(key) && !nodes.Any(n => AccountNames.Headings.Contains(n.Text) || AccountNames.Manage.Contains(n.Text))) continue;
                var descendants = container.DescendantsAndSelf().ToHashSet();
                List<(int Y, string Name)> names = [];
                foreach (var (n, id, text, rect) in nodes.Where(n => descendants.Contains(n.Node)))
                {
                    bool account = AccountField.IsMatch(id);
                    if (AccountNames.Row(text, client, account) is string name) names.Add((rect.T, name));
                    else if (account || client != "Bilibili" && Regex.IsMatch(text, @"\*{2,}|@|…|\.\.\."))
                        return Block("有账号行被截断或无法识别");
                }
                if (names.Count == 0) continue;
                if (client == "Bilibili" && container.Elements().Where(e => Attr(e, "class").EndsWith("Layout", StringComparison.Ordinal))
                    .Any(row => !nodes.Any(n => AccountField.IsMatch(n.Key) && n.Node.AncestorsAndSelf().Contains(row))))
                    return Block("B 服部分列表项没有可验证的登录名");
                var current = nodes.Where(n => !descendants.Contains(n.Node) && n.Bounds.B <= bounds.T)
                    .Select(n => AccountNames.Row(n.Text, client, AccountField.IsMatch(n.Key))).OfType<string>().Distinct().ToArray();
                if (current.Length > 1) return Block("账号列表之外有多个登录名，无法核对当前账号");
                return new Observation { Source = "uiautomator", Signature = names.OrderBy(pair => pair.Y).ToArray(),
                    Current = current, Bounds = bounds, Scroll = Attr(container, "scrollable") != "false" };
            }
            var options = nodes.Where(n => (AccountNames.Manage.Contains(n.Text) || AccountNames.Expand.Contains(n.Text)) &&
                Attr(n.Node, "enabled") != "false" && Attr(n.Node, "clickable") == "true").ToArray();
            return options.Length == 1 ? new Observation { Source = "uiautomator", Step = options[0].Text,
                Bounds = options[0].Bounds } : null;
        }

        internal readonly record struct Display(int Id, int Width, int Height);
        internal sealed class Device(string adb, string address, string client, string maaDir, Action guard, Func<byte[]> capture)
        {
            readonly string package = AccountPackages[client];
            bool preferTty;
            Display? pageDisplay;
            (int Width, int Height)? pageSize;
            internal byte[]? Diagnostic { get; private set; }

            string Run(params string[] args) => AdbRun(adb, ["-s", address, ..args]);
            bool IsGame(string line) => Regex.IsMatch(line, @"(?<![\w.])" + Regex.Escape(package) + "/");

            bool LegacyForeground()
            {
                var lines = Run("shell", "dumpsys", "window", "windows").Split('\n')
                    .Where(line => Regex.IsMatch(line, @"mCurrentFocus\s*=")).ToArray();
                if (lines.Length == 0)
                    lines = Run("shell", "dumpsys", "activity", "activities").Split('\n')
                        .Where(line => Regex.IsMatch(line, @"(?:mResumedActivity|topResumedActivity)\s*[:=]")).ToArray();
                return lines.Length > 0 && lines.All(IsGame);
            }

            // Do not infer a logical Android display number from a MuMu renderer name.
            internal Display? Foreground()
            {
                string raw = Run("shell", "dumpsys", "window", "displays");
                var sections = Regex.Split(raw, @"(?m)^[ \t]*Display: mDisplayId=(\d+)\b");
                if (sections.Length < 3)
                {
                    Require(Regex.IsMatch(Run("shell", "dumpsys", "display"), @"(?m)^\s*Logical Displays: size=1\s+Display 0:\s*$"),
                        "无法读取目标游戏所在的 Android 显示屏");
                    sections = ["", "0", ""];
                }
                bool single = sections.Length == 3 && sections[1] == "0";
                Display? found = null;
                for (int i = 1; i + 1 < sections.Length; i += 2)
                {
                    string body = sections[i + 1];
                    var focus = Regex.Match(body, @"(?m)^[ \t]*mCurrentFocus\s*=(.*)$");
                    if (!(focus.Success ? IsGame(focus.Groups[1].Value) : single && LegacyForeground())) continue;
                    var size = Regex.Match(body, @"\bcur=(\d+)x(\d+)\b");
                    if (!size.Success && single)
                    {
                        string wm = Run("shell", "wm", "size");
                        size = Regex.Match(wm, @"(?m)^Override size: (\d+)x(\d+)\s*$");
                        if (!size.Success) size = Regex.Match(wm, @"(?m)^Physical size: (\d+)x(\d+)\s*$");
                    }
                    if (!size.Success || !int.TryParse(size.Groups[1].Value, out int width) ||
                        !int.TryParse(size.Groups[2].Value, out int height) || width <= 0 || height <= 0 ||
                        !int.TryParse(sections[i], out int id)) throw new InvalidOperationException("无法核对游戏显示屏尺寸");
                    Require(found == null, "多个显示屏同时聚焦目标游戏，无法确定输入位置");
                    found = new Display(id, width, height);
                }
                return found;
            }

            internal Display EnsureGame(bool launch = false)
            {
                guard();
                if (Foreground() is { } screen) return screen;
                Require(launch, "目标游戏不在前台");
                Require(Run("shell", "pm", "path", package).Contains("package:", StringComparison.Ordinal),
                    "模拟器里没有安装对应的游戏客户端");
                guard();
                Run("shell", "am", "start", "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER", "-p", package);
                for (int i = 0; i < 15; i++)
                {
                    Thread.Sleep(1000);
                    guard();
                    if (Foreground() is { } started) return started;
                }
                throw new InvalidOperationException("目标游戏没有进入前台，请检查启动状态");
            }

            internal Observation Page()
            {
                Diagnostic = null;
                pageSize = null;
                var target = EnsureGame();
                pageDisplay = target;
                // uiautomator cannot select a secondary Android display. Its XML stays in memory.
                if (target.Id == 0)
                {
                    foreach (bool tty in new[] { preferTty, !preferTty })
                    {
                        try
                        {
                            var raw = tty ? Run("shell", "-tt", "uiautomator", "dump", "/dev/tty")
                                          : Run("exec-out", "uiautomator", "dump", "/dev/tty");
                            if (!raw.Contains("<hierarchy") || !raw.Contains("</hierarchy>")) continue;
                            var page = XmlPage(raw, client);
                            preferTty = tty;
                            if (page != null) return page;
                            break;
                        }
                        catch (Exception error) when (error is XmlException or InvalidOperationException or TimeoutException) { }
                    }
                }
                Require(target == EnsureGame(), "截图前游戏显示屏发生变化");
                var png = capture();
                Require(EnsureGame() == target, "截图期间游戏显示屏发生变化");
                pageSize = Size(png);
                var result = Vision(png, maaDir, client);
                if (!result.Sensitive && result.Blocked != "Windows OCR 不可用" &&
                    !result.Blocked.StartsWith("Windows 模板识别", StringComparison.Ordinal)) Diagnostic = png;
                return result;
            }

            internal void Act(string kind, Box bounds)
            {
                Diagnostic = null;
                var display = EnsureGame();
                Require(display == pageDisplay, "游戏显示屏或尺寸发生变化，停止账号导航");
                var args = InputArgs(kind, bounds, display, pageSize);
                guard();
                Run(args);
                Thread.Sleep(700);
            }
        }

        internal static string[] InputArgs(string kind, Box bounds, Display display, (int Width, int Height)? png)
        {
            var (x1, y1, x2, y2) = bounds;
            var (id, width, height) = display;
            var args = new List<string> { "shell", "input" };
            static string I(int n) => n.ToString(CultureInfo.InvariantCulture);
            if (id != 0) args.AddRange(["-d", I(id)]);
            if (png is { } image)
            {
                var (w, h) = image;
                Require(w > 0 && h > 0 && Math.Abs((double)width / height - (double)w / h) <= .01,
                    "MAA 截图与游戏显示屏比例不符，未发送触控");
                x1 = Round(x1 * (double)width / w);
                x2 = Round(x2 * (double)width / w);
                y1 = Round(y1 * (double)height / h);
                y2 = Round(y2 * (double)height / h);
            }
            Require(x1 >= 0 && x2 <= width && y1 >= 0 && y2 <= height && x2 > x1 && y2 > y1,
                "账号入口位置超出游戏显示屏范围");
            int x = x1 + (x2 - x1) / 2, y = y1 + (y2 - y1) / 2;
            if (kind == "tap") args.AddRange(["tap", I(x), I(y)]);
            else
            {
                Require(kind is "up" or "down" && y2 - y1 >= 70, "账号列表可滚动区域过小，停止自动读取");
                int dy = (y2 - y1) / 5 * (kind == "up" ? 1 : -1);
                args.AddRange(["swipe", I(x), I(y - dy), I(x), I(y + dy), "420"]);
            }
            return args.ToArray();
        }
    }
}
