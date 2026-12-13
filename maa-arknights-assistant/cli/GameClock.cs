// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // Reference clocks used by MAA v6.23.3. See references/tasks.md for the
    // source. A clock is a choice of time window, never a receipt identity.
    sealed record GameClock(string Client,ServiceDay Day)
    {
        internal static int? OffsetHours(string client)=>client switch {
            "Official" or "Bilibili" or "txwy"=>8,
            "YoStarJP" or "YoStarKR"=>9,
            "YoStarEN"=>-7,
            _=>null
        };

        internal static GameClock? For(string client,DateTimeOffset now)=>
            OffsetHours(client) is int hours ? new(client,ServiceDay.At(now,TimeSpan.FromHours(hours),new TimeOnly(4,0))) : null;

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

    static Obj GameDayStatus(Obj request)
    {
        Options(request,"view","client");
        bool chosen=request.ContainsKey("client");
        string client=Str(request,"client");
        if (!chosen)
        {
            try { client=Str(Connected(activityOnly:true),"client"); }
            catch (Exception ex) when (DiagnosticReadError(ex) || ex is TimeoutException) { }
        }
        var now=DateTimeOffset.UtcNow;
        if (GameClock.For(client,now) is not {} clock)
            return Problem("GAME_CLOCK_REQUIRED","请指定用于计算刷新时间的 client，可选 Official、Bilibili、txwy、YoStarEN、YoStarJP 或 YoStarKR。");
        var result=ReceiptView(Current(),now,TimeZoneInfo.Local,ReceiptPeriod.GameDay,clock);
        result["client_source"]=chosen ? "explicit" : "active_profile";
        return result;
    }
}
