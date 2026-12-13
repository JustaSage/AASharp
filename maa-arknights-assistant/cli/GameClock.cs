// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // Reference clocks used by MAA v6.23.3. See references/tasks.md for the
    // source. A clock is a choice of time window, never a receipt identity.
    sealed record GameClock(string Client,ServiceDay Day)
    {
        static readonly Dictionary<string,int> Offsets=new(StringComparer.Ordinal) {
            ["Official"]=8, ["Bilibili"]=8, ["txwy"]=8, ["YoStarEN"]=-7, ["YoStarJP"]=9, ["YoStarKR"]=9
        };

        internal static IEnumerable<string> Clients=>Offsets.Keys;
        internal static int? OffsetHours(string client)=>Offsets.TryGetValue(client,out int hours) ? hours : null;

        // Only the human positional argument tolerates case differences.
        // The MCP schema and the MAA snapshots use the exact client codes.
        internal static string ClientArgument(string value)=>Clients.FirstOrDefault(
            key=>key.Equals(value,StringComparison.OrdinalIgnoreCase))??value;

        internal static GameClock? For(string client,DateTimeOffset now)=>
            OffsetHours(client) is int hours ? new(client,ServiceDay.At(now,TimeSpan.FromHours(hours),new TimeOnly(4,0))) : null;

        internal bool SpansReset(TimerRun timer)=>timer.Result=="completed" && timer.End is long end &&
            Day.CompletedAcrossReset(DateTimeOffset.FromUnixTimeMilliseconds(timer.Start),DateTimeOffset.FromUnixTimeMilliseconds(end));

        // Called only on a preview built by this process. Never read either
        // boundary from a caller's start request or an archived workflow.
        internal static ServiceDay.Interval? PreviewWindow(Obj? review)
        {
            if (review?["game_day"] is not Obj summary || summary["next_reset_at"]==null) return null;
            DateTimeOffset Read(string field)=>DateTimeOffset.ParseExact(Str(summary,field),LocalInstant,CultureInfo.InvariantCulture);
            return new(Read("latest_reset_at"),Read("next_reset_at"));
        }

        internal Obj Describe(TimeZoneInfo zone)
        {
            string Local(DateTimeOffset at)=>TimeZoneInfo.ConvertTime(at,zone).ToString(LocalInstant,CultureInfo.InvariantCulture);
            return new Obj {
                ["reference_client"]=Client,["server_offset"]=Day.Start.ToString("zzz",CultureInfo.InvariantCulture),
                ["game_date"]=Day.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                ["since"]=Local(Day.Start),["next_reset_at"]=Local(Day.Next)
            };
        }
    }

    // MAA's manual advises starting after 04:10 server time. Include the
    // boundary minute in the advisory. This is never a scheduling decision.
    static void ProjectTimerClock(Obj row,DateTime local,TimeZoneInfo zone,string client)
    {
        if (GameClock.OffsetHours(client)==null || zone.IsInvalidTime(local)) return;
        bool repeated=zone.IsAmbiguousTime(local);
        TimeSpan[] offsets=repeated ? zone.GetAmbiguousTimeOffsets(local) : [zone.GetUtcOffset(local)];
        foreach (var offset in offsets)
        {
            var instant=new DateTimeOffset(local,offset);
            var clock=GameClock.For(client,instant)!;
            var server=instant.ToOffset(clock.Day.Start.Offset);
            if (!repeated)
            {
                var info=clock.Describe(zone);
                info["server_start"]=server.ToString(ClockFormat,CultureInfo.InvariantCulture);
                row["game_day"]=info;
            }
            if (instant-clock.Day.Start>=TimeSpan.FromMinutes(11)) continue;
            var end=TimeZoneInfo.ConvertTime(clock.Day.Start.AddMinutes(10),zone);
            row["reset_window"]=new Obj { ["ambiguous"]=repeated,
                ["after_local"]=end.ToString(LocalInstant,CultureInfo.InvariantCulture) };
        }
    }

    static string ResetAdvice(Obj warning,bool zh)
    {
        var end=DateTimeOffset.ParseExact(Str(warning,"after_local"),LocalInstant,CultureInfo.InvariantCulture);
        string local=end.ToString(Flag(warning,"ambiguous") || TimeZoneInfo.Local.IsAmbiguousTime(end)
            ? "MM-dd HH:mm zzz" : "MM-dd HH:mm",CultureInfo.InvariantCulture);
        return zh ? $"定时开始可能遇到游戏闪断，建议安排在本机 {local} 之后" :
            $"A server reset may interrupt this start. Consider a time after {local} local time.";
    }

    static Obj GameDayStatus(Obj request)
    {
        bool chosen=request.ContainsKey("client");
        // A reference clock is independent of emulator selection. Never
        // interpret an invalid explicit choice as permission to use the host.
        if (request.Count!=(chosen ? 2 : 1) || Str(request,"view")!="game_day")
            return Problem("STATUS_USAGE","游戏日只接受 view=game_day 和可选的参考服 client。");
        string client=Str(request,"client");
        if (!chosen && !ReceiptHostOffline())
        {
            try { client=Str(Connected(activityOnly:true),"client"); }
            catch (Exception ex) when (DiagnosticReadError(ex) || ex is TimeoutException) { }
        }
        var now=DateTimeOffset.UtcNow;
        if (GameClock.For(client,now) is not {} clock)
        {
            var missing=Problem("GAME_CLOCK_REQUIRED","请指定用于计算刷新时间的 client，可选 "+
                string.Join("、",GameClock.Clients)+"。","status","choose_client");
            missing["clients"]=AccountStrings(GameClock.Clients);
            return missing;
        }
        var result=ReceiptView(Current(),now,TimeZoneInfo.Local,ReceiptPeriod.GameDay,clock);
        result["client_source"]=chosen ? "explicit" : "active_profile";
        return result;
    }
}
