// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
// Reusable display-name checks. No GUI, filesystem, OCR, network or game data required.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AASharp;

public static class AccountNames
{
    static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    static readonly Regex Phone = new(@"\A[0-9]{3}\*{4}[0-9]{4}\z");
    static readonly Regex Email = new(@"\A[a-zA-Z0-9._+*-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}\z", RegexOptions.NonBacktracking);
    internal static readonly Regex Sensitive = new(
        "删除账号|移除账号|注销账号|验证码登录|输入验证码|确认退出|是否退出|清除登录|重新验证|密码登录|实名认证|请输入密码|帐号注销|验证码|密码|二次验证|安全验证|인증번호|비밀번호|password|passcode",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static readonly HashSet<string> Headings = ["登录记录", "历史账号", "切换账号", "账号列表", "历史登录账号", "帳號列表", "登入記錄", "계정 목록"];
    internal static readonly HashSet<string> Manage = ["账号管理", "帳號管理"];
    internal static readonly HashSet<string> Expand = ["展开账号列表", "历史账号列表", "显示历史账号", "展开登录记录", "展開帳號列表", "계정 목록 펼치기"];

    internal static string Normalized(string name) => name.Normalize(NormalizationForm.FormKC).Trim();
    internal static string? Row(string raw, string client, bool explicitName = false)
    {
        string name = Normalized(raw);
        if (client == "Bilibili") return explicitName && name.Length != 0 ? name : null;
        name = Regex.Replace(name, @"\s+", "").Replace('✱', '*');
        return (client == "Official" ? Phone : Email).IsMatch(name) ? name : null;
    }

    static bool Printable(Rune rune) => rune.Value == ' ' || Rune.GetUnicodeCategory(rune) is not
        (UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse
         or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    /// <summary>Validate the complete list of displayed names and reject ambiguous matches.</summary>
    public static string[] Validate(IEnumerable<string> names, string client)
    {
        Require(client is "Official" or "Bilibili" or "txwy" or "YoStarKR", "当前移动客户端不支持 MAA 已登录账号切换");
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

    /// <summary>Return a unique visible selector for each name, preserving the input order.</summary>
    public static string[] Selectors(IEnumerable<string> names, string client) =>
        SelectValidated(Validate(names, client), client);

    internal static string[] SelectValidated(string[] all, string client)
    {
        if (client is not ("txwy" or "YoStarKR")) return all;
        return all.Select(name => name.Split('*').OrderByDescending(part => part.Length).FirstOrDefault(part =>
            part.Length >= 2 && all.Count(other => other.Contains(part, StringComparison.OrdinalIgnoreCase)) == 1)
            ?? throw new InvalidOperationException("没有可唯一匹配的明文邮箱片段")).ToArray();
    }
}
