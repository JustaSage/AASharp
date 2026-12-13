// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace AASharp;

/// <summary>Project the next occurrence of each local daily slot. No scheduler, clock access or I/O.</summary>
public static class DailyTimeline
{
    /// <param name="Number">Lower numbers win when two actions share a minute.</param>
    /// <param name="Start">Wall-clock time, rounded down to a minute.</param>
    /// <param name="Target">Optional configuration to select before the start.</param>
    /// <param name="Available">Whether the named configuration exists.</param>
    /// <param name="ProbeOnly">Reserve the preparation minute without changing configurations.</param>
    /// <param name="Repeats">Whether the next day's preparation can affect the end of this window.</param>
    public readonly record struct Slot(int Number, TimeOnly Start, string? Target=null,
        bool Available=true, bool ProbeOnly=false, bool Repeats=true);

    public enum ClockState { Open, Visited, Behind, Missing, Ambiguous }

    // All inputs are wall-clock readings in the supplied zone. Neither a
    // scheduler visit nor a possible clock reading proves an action ran.
    static DateTime Minute(DateTime value) => new(value.Year,value.Month,value.Day,value.Hour,value.Minute,0);
    public static ClockState CheckClock(DateTime at,DateTime localNow,DateTime? lastVisited,TimeZoneInfo? zone)
    {
        var time=Minute(at);
        if (zone?.IsInvalidTime(time)==true) return ClockState.Missing;
        if (lastVisited is DateTime previous && time>=Minute(localNow) && time<=Minute(previous))
            return Minute(previous)>Minute(localNow) ? ClockState.Behind : ClockState.Visited;
        return zone?.IsAmbiguousTime(time)==true ? ClockState.Ambiguous : ClockState.Open;
    }

    public static bool CanMatch(ClockState state) => state is ClockState.Open or ClockState.Ambiguous;

    public sealed class Occurrence(Slot slot,DateTime start)
    {
        public Slot Slot { get; }=slot;
        public DateTime StartAt { get; }=start;
        public ClockState StartClock { get; internal set; }
        public string ActiveAtStart { get; internal set; }="";
        public DateTime? PrepareAt { get; internal set; }
        public ClockState PrepareClock { get; internal set; }
        public bool MissedPreparation { get; internal set; }
        public int? PreparationPreemptedBy { get; internal set; }
        public int? StartPreemptedBy { get; internal set; }
        public int? CompetingStart { get; internal set; }
        public bool Mismatch => CanMatch(StartClock) && Slot.Target!=null && !Slot.ProbeOnly && ActiveAtStart!=Slot.Target;
    }

    readonly record struct ActionAt(DateTime At,Occurrence Row,bool Prepare,bool NextDay=false);

    /// <summary>The first winning change or start, even when its start falls just beyond the window.</summary>
    public readonly record struct PendingAction(Slot Slot,DateTime At,DateTime StartAt,bool Prepare,ClockState Clock);

    /// <summary>
    /// Assumes each winning action succeeds immediately and the selected configuration
    /// persists. A projection is not evidence that an action actually ran.
    /// </summary>
    public static IReadOnlyList<Occurrence> Project(IEnumerable<Slot> slots,DateTime localNow,
        string current,int leadMinutes) => Project(slots,localNow,current,leadMinutes,null,null);

    /// <summary>
    /// Project one local day for a scheduler that skips previously visited minutes.
    /// An invalid or already visited minute cannot win a collision or change a
    /// configuration. A repeated minute remains a single uncertain opportunity.
    /// </summary>
    public static IReadOnlyList<Occurrence> Project(IEnumerable<Slot> slots,DateTime localNow,
        string current,int leadMinutes,DateTime? lastVisited,TimeZoneInfo? zone)
        => Project(slots,localNow,current,leadMinutes,lastVisited,zone,out _);

    public static IReadOnlyList<Occurrence> Project(IEnumerable<Slot> slots,DateTime localNow,
        string current,int leadMinutes,DateTime? lastVisited,TimeZoneInfo? zone,out PendingAction? first)
    {
        if (leadMinutes is <=0 or >=1440) throw new ArgumentOutOfRangeException(nameof(leadMinutes));
        first=null;
        var now=Minute(localNow);
        var index=new HashSet<int>();
        var result=new List<Occurrence>();
        var actions=new List<ActionAt>();
        foreach (var slot in slots)
        {
            if (slot.Number<=0 || !index.Add(slot.Number))
                throw new ArgumentException("Use unique positive slot numbers.",nameof(slots));
            var start=now.Date.AddMinutes(slot.Start.Hour*60+slot.Start.Minute);
            if (start<now) start=start.AddDays(1);
            var row=new Occurrence(slot,start);
            result.Add(row);
            actions.Add(new(start,row,false));
            if (slot.Target==null && !slot.ProbeOnly) continue;
            var prep=start.AddMinutes(-leadMinutes);
            if (prep>=now) actions.Add(new(prep,row,true));
            else
            {
                if (!slot.ProbeOnly && slot.Target!=current)
                {
                    row.PrepareAt=prep;
                    row.MissedPreparation=true;
                    row.PrepareClock=CheckClock(prep,now,lastVisited,zone);
                }
                // Tomorrow's start is outside the window, but its preparation
                // can still take priority over an evening start today.
                if (slot.Repeats) actions.Add(new(prep.AddDays(1),row,true,true));
            }
        }
        foreach (var minute in actions.GroupBy(e=>e.At).OrderBy(g=>g.Key))
        {
            var events=minute.Where(e=>!e.Prepare || e.Row.Slot.ProbeOnly || e.Row.Slot.Target!=current)
                .OrderBy(e=>e.Row.Slot.Number).ToArray();
            if (events.Length==0) continue;
            var clock=CheckClock(minute.Key,now,lastVisited,zone);
            var winner=events[0];
            if (first==null && CanMatch(clock) && !(winner.Prepare && winner.Row.Slot.ProbeOnly))
                first=new PendingAction(winner.Row.Slot,minute.Key,
                    winner.NextDay ? winner.Row.StartAt.AddDays(1) : winner.Row.StartAt,winner.Prepare,clock);
            var competingStart=events.FirstOrDefault(e=>!e.Prepare).Row;
            foreach (var e in events)
            {
                var row=e.Row;
                if (e.Prepare)
                {
                    if (e.NextDay) continue;
                    row.PrepareAt=e.At;
                    row.PrepareClock=clock;
                    if (!CanMatch(clock)) continue;
                    row.CompetingStart=competingStart?.Slot.Number;
                    if (e!=winner) row.PreparationPreemptedBy=winner.Row.Slot.Number;
                }
                else
                {
                    row.ActiveAtStart=current;
                    row.StartClock=clock;
                    if (!CanMatch(clock)) continue;
                    if (e!=winner) row.StartPreemptedBy=winner.Row.Slot.Number;
                }
            }
            if (CanMatch(clock) && winner.Prepare && winner.Row.Slot is {Available:true,ProbeOnly:false,Target:{ } name})
                current=name;
        }
        return result.OrderBy(row=>row.StartAt).ThenBy(row=>row.Slot.Number).ToArray();
    }
}
