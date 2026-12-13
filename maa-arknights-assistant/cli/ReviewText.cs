// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    static string VisibleLabel(string value) => IsPrintable(value) ? value : "[…]";

    static string ReviewLabel(string code,bool zh) => code switch
    {
        "StartUp"=>zh?"唤醒":"Wake up", "Fight"=>zh?"作战":"Combat",
        "Award"=>zh?"领奖":"Rewards", "Recruit"=>zh?"公招":"Recruitment",
        "Mall"=>zh?"信用商店":"Credit store", "Infrast"=>zh?"基建":"Base",
        "Roguelike"=>zh?"集成战略":"Integrated Strategies", "UserDataUpdate"=>zh?"数据更新":"Data update",
        "DepotMaintain"=>zh?"库存保持":"Depot maintenance", "OperProgress"=>zh?"干员进度":"Operator progress",
        "SwitchTheme"=>zh?"切换主题":"Switch theme", "Custom"=>zh?"自定义任务":"Custom task",
        "medicine"=>zh?"理智药":"sanity potions", "stone"=>zh?"源石":"Originite Prime",
        "free_gacha"=>zh?"免费寻访":"free pulls",
        "base_orders"=>zh?"基建可能交付订单":"base orders may use stock",
        "expedited"=>zh?"加急许可":"expedited plans",
        "recruitment"=>zh?"招聘许可":"recruitment permits",
        "credits"=>zh?"购物花费信用":"store purchases use credits",
        "credit_fight"=>zh?"信用作战消耗理智":"credit combat uses sanity",
        "depot_combat"=>zh?"库存保持可能追加作战":"depot maintenance may add battles",
        "PreRunScript"=>zh?"开始前脚本":"pre-run script", "PostRunScript"=>zh?"结束后脚本":"post-run script",
        "Shutdown"=>zh?"关机":"shut down", "Hibernate"=>zh?"休眠":"hibernate", "Sleep"=>zh?"睡眠":"sleep",
        "ExitArknights"=>zh?"退出游戏":"exit game", "ExitSelf"=>zh?"关闭 MAA":"close MAA",
        "ExitEmulator"=>zh?"关闭模拟器":"close emulator", "ExitPCClient"=>zh?"关闭 PC 客户端":"exit PC client",
        "LockScreen"=>zh?"锁屏":"lock screen", "BackToAndroidHome"=>zh?"返回安卓桌面":"return to Android home",
        _=>VisibleLabel(code)
    };

    static IEnumerable<string> ReviewValues(JsonNode? list) =>
        list is Arr values ? values.Select(v=>v!.GetValue<string>()) : [];

    static string CombatText(Obj f,bool zh)
    {
        var info=new List<string>();
        var stages=string.Join(" / ",ReviewValues(f["stages"]).Select(VisibleLabel));
        if (stages.Length>0) info.Add(stages);
        var modes=new List<string>();
        if (Flag(f,"weekly")) modes.Add(zh?"周计划":"weekly plan");
        if (Flag(f,"optional_stage")) modes.Add(zh?"备选":"alternates");
        if (Flag(f,"custom_annihilation")) modes.Add(zh?"剿灭":"annihilation");
        if (modes.Count>0)
            info.Add((zh?"实际关卡取决于":"stage depends on ")+string.Join(zh?"、":", ",modes));
        else if (stages.Length==0) info.Add(zh?"当前关卡":"current stage");
        if (f["times_limit"]!=null) info.Add(zh?$"最多 {Int(f,"times_limit")} 次":$"up to {Int(f,"times_limit")} runs");
        else info.Add(zh?"未限次数":"no run limit");
        if (Flag(f,"drop_target")) info.Add(zh?"有材料目标":"drop target");
        int series=Int(f,"series",-1);
        if (series==0) info.Add(zh?"自动连战":"auto repeat");
        if (series>1) info.Add(zh?$"{series} 连战":$"repeat ×{series}");
        if (Flag(f,"uneven_series")) info.Add(zh?"次数与连战倍率不整除":"limit does not fit repeat count");
        if (f["medicine_limit"]!=null) info.Add(zh?$"普通药上限 {Int(f,"medicine_limit")}":$"regular potion limit {Int(f,"medicine_limit")}");
        if (Flag(f,"expiring_medicine")) info.Add(zh?"另含临期药":"expiring potions separately");
        if (Flag(f,"activity_medicine")) info.Add(zh?"另含活动临期药":"event potions separately");
        if (f["stone_limit"]!=null) info.Add(zh?$"源石上限 {Int(f,"stone_limit")}":$"Prime limit {Int(f,"stone_limit")}");
        return string.Join(" · ",info);
    }

    static string GameDayCaption(Obj info,bool zh)
    {
        string date=Str(info,"game_date"),client=Str(info,"reference_client");
        var at=DateTimeOffset.ParseExact(Str(info,"next_reset_at"),LocalInstant,CultureInfo.InvariantCulture);
        string next=at.ToString(TimeZoneInfo.Local.IsAmbiguousTime(at) ? "MM-dd HH:mm zzz" : "MM-dd HH:mm",CultureInfo.InvariantCulture);
        return zh ? $"游戏日 {date} · 按 {client} 计时 · 下次刷新在本机 {next}" :
            $"Game day {date} · {client} · Next reset at {next} local time";
    }

    static string ReviewText(Obj plan,bool zh)
    {
        var summary=plan["review"]!.AsObject();
        var items=summary["items"]!.AsArray();
        string scope=Str(plan,"scope");
        string head=scope switch {
            "profiles"=>zh?$"{items.Count} 份配置":items.Count==1?"1 MAA profile":$"{items.Count} MAA profiles",
            "all"=>zh?"全部账号，逐号执行":"All saved accounts, one at a time",
            _=>zh?"当前账号，不切号":"Current account, no switching"
        };
        if (Int(summary,"blocked_count") is >0 and var blocked)
            head+=zh?$" · {blocked} 项无法执行":$" · {blocked} blocked";
        if (Int(summary,"approval_count") is >0 and var approvals)
            head+=zh?$" · {approvals} 项需要授权":$" · {approvals} need approval";
        var lines=new List<string> { (zh?"仅预览 · ":"Preview only · ")+head };
        if (summary["program_update"] is Obj program)
            lines.Add((zh?"切换配置可能重启 MAA。":"Switching profiles can restart MAA. ")+ProgramNotice(program,zh));
        if (plan["remaining_request"]!=null)
        {
            if (summary["rotation"] is Obj saved)
            {
                if (Str(saved,"state")=="tracked" && saved["completed_items"] is Arr completed)
                {
                    int total=Int(saved,"total");
                    lines.Add(zh?$"整次轮换已完成 {completed.Count} / {total} 份，以下配置本次不再执行。":
                        $"Already completed · {completed.Count} of {total}. These profiles will not run again.");
                    foreach (var row in completed.Take(4))
                    {
                        string at=MomentText(row,"confirmed",zh);
                        lines.Add("   "+RotationLabel(row,zh)+(at==""?"":" · "+at));
                    }
                    int extra=completed.Count-4;
                    if (extra>0) lines.Add(zh?$"   另有 {extra} 份已完成":$"   {extra} more already completed");
                }
                else lines.Add(zh?"更早的接续记录无法核对，仅预览上次未开始的配置。":
                    "Earlier receipts unavailable. Checking only the last run's unstarted profiles.");
            }
            lines.Add(zh?"本次只继续上次尚未开始的配置，资源授权需重新确认。":"Only unstarted profiles. Previous approvals do not carry over.");
        }
        bool shareClock=false;
        if (summary["game_day"] is Obj game)
        {
            var clocks=items.OfType<Obj>().Select(i=>i["game_day"]).OfType<Obj>().ToArray();
            shareClock=clocks.Length>0 && clocks.Length==items.Count &&
                clocks.All(c=>Str(c,"reference_client")==Str(clocks[0],"reference_client"));
            if (shareClock) lines.Add(GameDayCaption(clocks[0],zh));
            if (Flag(game,"reset_during_review") && GameClock.PreviewWindow(summary) is {} period)
            {
                string at=period.End.ToString("MM-dd HH:mm zzz",CultureInfo.InvariantCulture);
                lines.Add(zh?$"临近刷新。本机 {at} 起请重新预览。":
                    $"Reset soon. Preview again from {at} local time.");
            }
            int matches=Int(game,"matching_profiles");
            if (matches>0) lines.Add(zh ?
                $"刷新后有 {matches} 份同名配置收到同类任务回执。请核对账号和服务器，计划保持不变。" :
                $"Receipts since reset match {matches} profile {(matches==1?"name":"names")}. Check the account and server. The plan is unchanged.");
            if (Flag(game,"limited")) lines.Add(zh?"本游戏日的回执可能不全。":"Game day records may be incomplete.");
        }
        else if (summary["today"] is Obj today)
        {
            int matches=Int(today,"matching_profiles");
            if (matches>0)
                lines.Add(zh?$"今天有 {matches} 份同名配置完成过同类任务。请核对实际账号，预览保留原队列。":
                    $"Similar tasks completed today under {matches} profile {(matches==1?"name":"names")}. Check the account. The plan is unchanged.");
            if (Flag(today,"limited")) lines.Add(zh?"今日回执可能不全。":"Today's records may be incomplete.");
        }
        if (summary["timer_history"] is Obj history)
        {
            if (Str(history,"state")=="review")
                lines.Add(zh?"中断时或之后有同名配置的原生定时记录。请核对实际账号和任务，避免重复执行。":
                    "Native timer activity overlaps or follows the interruption. Check the account and tasks before repeating work.");
            if (Flag(history,"limited") || Str(history,"state") is "unknown_time" or "unavailable")
                lines.Add(zh?"中断后的定时记录可能不完整。":"Timer history since interruption may be incomplete.");
        }
        if (Flag(summary,"busy")) lines.Add(zh?"当前有任务或准备工作，暂不能开始。":"Busy. Wait for the current operation to finish.");
        if (Flag(summary,"preserve_inventory")) lines.Add(zh?"保护仓库已开启。":"Inventory protection is on.");
        if (summary["native_timers"] is Obj timers)
        {
            if (timers["first"] is Obj first)
            {
                string at=Str(first,"at").Replace('T',' ');
                string action=Str(first,"action")=="switch_profile" ? (zh?"切换到":"switch to") : (zh?"开始":"start");
                string target=Str(first,"profile_relation") switch {
                    "in_review"=>zh?$"本轮配置「{VisibleLabel(Str(first,"profile"))}」":$"selected profile {VisibleLabel(Str(first,"profile"))}",
                    "other_profile"=>zh?"另一份配置":"another profile",
                    _=>zh?"届时的活动配置":"the profile active then"
                };
                lines.Add(zh?$"MAA 定时 #{Int(first,"slot")} 最早可能在 {at} {action}{target}。":
                    $"MAA timer #{Int(first,"slot")} may {action} {target} at {at}.");
                if (Flag(first,"ambiguous")) lines.Add(zh?"这个本地时间会重复，请核对记录。":"This local time repeats. Check activity.");
                if (first["reset_window"] is Obj risk) lines.Add(ResetAdvice(risk,zh));
                if (first["profile_exists"]!=null && !Flag(first,"profile_exists"))
                    lines.Add(zh?"定时指向的配置不存在，请检查设置。":"The scheduled profile is missing. Check MAA settings.");
                lines.Add(Flag(timers,"forced")
                    ? zh?"强制定时可能中断本轮。":"Forced start can interrupt this run."
                    : zh?"本轮若仍在执行，普通定时可能跳过。":"A normal timer can be skipped while this run is busy.");
                if (Flag(summary,"preserve_inventory"))
                    lines.Add(zh?"本轮的仓库保护不适用于 MAA 定时。":"This run's inventory protection does not apply to MAA timers.");
            }
            else if (Str(timers,"state") is "unavailable" or "check_schedule")
                lines.Add(zh?"未能确定下一次定时，请查看 MAA 定时设置。":"Next timer not confirmed. Check MAA settings.");
        }
        if (scope=="all")
        {
            int count=Int(summary,"expected_count");
            lines.Add(zh ? (count>0?$"预期 {count} 个账号。":"")+"启动时才核对名单，以下限制按每个账号计算。"
                : (count>0?$"Expecting {count}. ":"")+"List checked at start. Limits apply to each account.");
        }
        string Join(IEnumerable<string> v) => string.Join(zh?"、":", ",v);
        string Labels(IEnumerable<string> v) => Join(v.Select(c=>ReviewLabel(c,zh)));
        int i=0;
        foreach (var item in items.OfType<Obj>())
        {
            var tasks=ReviewValues(item["tasks"]).ToArray();
            string name=VisibleLabel(Str(item,"profile"));
            i++;
            string title=scope=="profiles" ? $"{Int(item,"rotation_index",i)}. {name}  " : name.Length>0 ? name+"  " : "";
            if (tasks.Length>0)
                title+=string.Join(zh?" → ":" > ",tasks.Select(code=>ReviewLabel(code,zh)));
            lines.Add(title.TrimEnd());
            var day=item["game_day"] as Obj;
            if (day!=null && !shareClock) lines.Add("   "+GameDayCaption(day,zh));
            if (day==null && summary["game_day"]!=null && tasks.Length>0)
                lines.Add(zh?"   参考服未知，只能对照本机今天的回执。":"   Server unknown. Showing today's local receipts only.");
            if ((day?["sources"] ?? item["today"]) is Arr past)
                foreach (var record in past.OfType<Obj>())
                {
                    string source=Str(record,"source")=="aa_workflow" ? "AA#" : zh?"MAA 定时":"Native MAA timers";
                    int count=Int(record,"count");
                    if (count>0)
                    {
                        string tasksDone=Labels(ReviewValues(record["matching_tasks"]));
                        string last=MomentText(record,"last_match",zh);
                        int across=Int(record,"reset_crossings");
                        string label=across>0?"队列包含":"已完成过";
                        lines.Add(zh?$"   {source} · {label} {tasksDone} · {count} 份回执，最近 {last}":
                            $"   {source} · {tasksDone} · {count} matching {(count==1?"receipt":"receipts")} · Latest {last}");
                        if (across>0)
                        {
                            string affected=Labels(ReviewValues(record["crossing_tasks"]));
                            lines.Add(zh?$"   其中 {across} 份定时回执跨刷新。请查日志核对「{affected}」的执行时间。":
                                $"   {across} across reset. Check logs for the timing of {affected}.");
                        }
                    }
                    if (Int(record,"unknown")>0) lines.Add(zh?$"   {source} · 有回执缺少任务明细，请核对。":
                        $"   {source} · Some receipts have no task details.");
                }
            if (day?["sources"] is Arr gameHits && item["today"] is Arr calendar &&
                calendar.Sum(r=>Int(r,"count"))>gameHits.Sum(r=>Int(r,"count")))
                lines.Add(zh?"   本机今天另有刷新前的同类回执，未计入本游戏日。":
                    "   Earlier matches today were before reset and are excluded from this game day.");
            if (item["timer_activity"] is Obj recent)
            {
                string when=MomentText(recent,"started",zh);
                string state=NativeTimerState(Str(recent,"state"),zh);
                lines.Add(zh?$"   同名配置有 {Int(recent,"count")} 条定时记录，最近一次 {when} · {state}":
                    $"   Native timers for this profile · {Int(recent,"count")} observed · latest {when} · {state}");
                var common=ReviewValues(recent["matching_tasks"]).ToArray();
                if (common.Length>0)
                    lines.Add((zh?"   已完成过的同类任务 · ":"   Task types also completed by timers · ")+Labels(common));
            }
            foreach (var fight in item["combat"]!.AsArray().OfType<Obj>())
                lines.Add("   "+CombatText(fight,zh));
            foreach (string code in ReviewValues(item["issues"]))
            {
                string message=ReviewIssue(code,zh);
                if (code=="LOGIN_OVERLAP") message+=" · "+Join(ReviewValues(item["conflicts_with"]).Select(VisibleLabel));
                lines.Add("   "+(zh?"需处理 · ":"Blocked · ")+message);
            }
            if (item["hazards"] is Arr {Count:>0} hazards)
                lines.Add("   "+(zh?"请先关闭 · ":"Disable first · ")+Labels(ReviewValues(hazards)));
            var missing=ReviewValues(item["missing_allow"]).ToArray();
            if (missing.Length>0) lines.Add("   "+(zh?"需授权 · ":"Needs approval · ")+Labels(missing));
            var allowed=ReviewValues(item["uses"]).Except(missing).ToArray();
            if (allowed.Length>0) lines.Add("   "+(zh?"本次已允许 · ":"Allowed for this run · ")+Labels(allowed));
            if (item["effects"] is Arr {Count:>0} effects)
                lines.Add("   "+(zh?"留意 · ":"Check · ")+Labels(ReviewValues(effects)));
            if (item["skipped"] is Arr {Count:>0} skipped)
                lines.Add("   "+(zh?"本轮跳过 · ":"Skipping · ")+Labels(ReviewValues(skipped)));
        }
        if (!Flag(plan,"ok")) lines.Add(zh?"本批暂不能运行，未切号。":"This batch is blocked. No accounts were switched.");
        else if (scope=="profiles")
        {
            string origin=VisibleLabel(Str(summary,"restore_profile"));
            lines.Add(zh?$"全部完成后恢复配置「{origin}」，游戏保留在最后一个账号。"
                :$"After completion, restore profile {origin}. The game stays on the last account.");
        }
        return string.Join(Environment.NewLine,lines);
    }
}
