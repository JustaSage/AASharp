// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
namespace AASharp;

internal static partial class Cli
{
    static partial class AccountReader
    {
        static string[] Merge(string[] first, string[] second)
        {
            for (int n = Math.Min(first.Length, second.Length); n > 0; --n)
                if (first.AsSpan(first.Length - n).SequenceEqual(second.AsSpan(0, n)))
                    return [.. first, .. second.Skip(n)];
            throw new InvalidOperationException("相邻账号页没有重叠，无法证明中间没有遗漏");
        }

        static Observation Navigate(Func<Observation> read, Action<string, Box> act, Action<int> wait)
        {
            HashSet<string> actions = [];
            int repeats = 0;
            string expected = "";
            Observation page = new();
            for (int i = 0; i < 14; i++)
            {
                page = read();
                if (page.Sensitive) throw new SensitivePageException(page.Blocked);
                string step = page.Step;
                if (!actions.Contains(step) && (step != "" || page.Signature.Length > 0))
                {
                    Require(expected == "" || expected == step, "未确认关卡快捷菜单到首页的完整路径，已停止");
                    if (expected == "" && step is "关卡快捷菜单" or "快捷菜单首页")
                        Require(step == "关卡快捷菜单" && actions.Count == 0, "未核对普通关卡详情，未操作快捷菜单");
                }
                if (page.Signature.Length > 0) return page;
                if (step == "")
                {
                    Require(page.Blocked is "" or "无法确认账号列表入口", page.Blocked);
                    if (i < 13) wait(1500);
                    continue;
                }
                if (step == "返回标题入口") Require(actions.Contains("主界面设置"), "未能确认返回标题的完整路径，请检查游戏画面");
                if (step == "确认仅返回登录界面") Require(actions.Contains("返回标题入口") || page.RetainsLogin,
                    "未能确认返回标题的完整路径，请检查游戏画面");
                if (actions.Contains(step) && repeats < 2)
                {
                    // An animating sheet can still show the old button; never click it twice.
                    repeats++;
                    wait(1000);
                    continue;
                }
                Require(!actions.Contains(step) && actions.Count(action => action is not ("关卡快捷菜单" or "快捷菜单首页")) < 6,
                    "需要展开历史账号列表，未能确认是否展开");
                repeats = 0;
                actions.Add(step);
                act("tap", page.Bounds);
                expected = step switch { "关卡快捷菜单" => "快捷菜单首页", "快捷菜单首页" => "主界面设置", _ => "" };
            }
            throw new InvalidOperationException(page.Blocked == "" ? "未检测到可读的历史账号列表" : page.Blocked);
        }

        internal static Obj ScanList(string client, Func<Observation> read, Action<string, Box> act,
            bool prepareSwitch, Action<int> wait, int maxPages = 22, bool setupOnly = false)
        {
            var page = Navigate(read, act, wait);
            var first = page;
            var rows = AccountNames.Validate(page.Rows, client);
            bool needsHistory = page.NeedsHistoryMatch;
            int pages = 1;
            Observation Recheck(bool final)
            {
                var next = read();
                if (next.Sensitive) throw new SensitivePageException(final ? "复核时出现验证提示" : "滚动时出现验证提示");
                Require(next.Blocked == "", next.Blocked);
                Require(next.Signature.Length > 0 && next.Source == first.Source && next.Bounds == first.Bounds &&
                    first.Current.SequenceEqual(next.Current) && next.ExpandedOfficial == first.ExpandedOfficial &&
                    (!final || page.Rows.SequenceEqual(next.Rows)), final ? "复核时列表发生变化" : "账号列表中途变化，未完成核对");
                return next;
            }
            if (page.Scroll)
            {
                // Two matching observations in each direction prove the edges of one list.
                foreach (var direction in new[] { "up", "down" })
                {
                    int same = 0;
                    for (int i = 0; i < maxPages; i++)
                    {
                        act(direction, page.Bounds);
                        var next = Recheck(false);
                        var names = AccountNames.Validate(next.Rows, client);
                        needsHistory &= next.NeedsHistoryMatch;
                        int tolerance = client == "Official" && first.Source == "windows-ocr+maa" ? 10 : 0;
                        bool unchanged = next.Signature.Length == page.Signature.Length &&
                            next.Signature.Zip(page.Signature).All(pair => pair.First.Name == pair.Second.Name &&
                                Math.Abs(pair.First.Y - pair.Second.Y) <= tolerance);
                        page = next;
                        if (unchanged)
                        {
                            if (++same == 2) break;
                            continue;
                        }
                        same = 0;
                        ++pages;
                        rows = AccountNames.Validate(direction == "down" ? Merge(rows, names) : Merge(names, rows), client);
                    }
                    Require(same == 2, "滚动达到限制，无法确认列表边界");
                    if (direction == "up") rows = AccountNames.Validate(page.Rows, client);
                }
            }
            var last = Recheck(true);
            if (first.Current is [var selected] && !rows.Contains(selected))
            {
                Require(!needsHistory || !last.NeedsHistoryMatch, "当前栏的局部识别结果未在完整历史列表中得到复核");
                rows = [selected, .. rows];
            }
            var roster = AccountStrings(rows);
            var selectors = Selectors(roster, client);
            if (prepareSwitch && last.ExpandedOfficial)
            {
                // A collapsed manager is required for MaaCore. Only hit the verified caret.
                if (last.Fold is not Box caret)
                    throw new InvalidOperationException("未识别到展开列表的收起箭头，未开始切号");
                act("tap", caret);
                var after = read();
                if (after.Sensitive) throw new SensitivePageException("收起列表后出现验证提示");
                Require(after.Step == "展开账号列表" && after.Source == first.Source, "未确认历史列表已收起，未开始切号");
            }
            var result = new Obj { ["ok"] = true, ["complete"] = true, ["accounts"] = roster, ["selectors"] = AccountStrings(selectors),
                ["source"] = first.Source, ["pages"] = pages, ["reason"] = "" };
            // The first history row is not necessarily the selected account.
            // Only an observed, stable header (or a single choice) proves which one to wake.
            if (setupOnly)
                result["current_index"] = first.Current is [var current] ? Array.IndexOf(rows,current) : rows.Length==1 ? 0 : -1;
            return result;
        }
    }
}
