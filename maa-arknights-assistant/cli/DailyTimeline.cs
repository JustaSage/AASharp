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

    public sealed class Occurrence(Slot slot,DateTime start)
    {
        public Slot Slot { get; }=slot;
        public DateTime StartAt { get; }=start;
        public string ActiveAtStart { get; internal set; }="";
        public DateTime? PrepareAt { get; internal set; }
        public bool MissedPreparation { get; internal set; }
        public int? PreparationPreemptedBy { get; internal set; }
        public int? StartPreemptedBy { get; internal set; }
        public int? CompetingStart { get; internal set; }
        public bool Mismatch => Slot.Target!=null && !Slot.ProbeOnly && ActiveAtStart!=Slot.Target;
    }

    readonly record struct ActionAt(DateTime At,Occurrence Row,bool Prepare,bool NextDay=false);

    /// <summary>
    /// Assumes each winning action succeeds immediately and the selected configuration
    /// persists. A projection is not evidence that an action actually ran.
    /// </summary>
    public static IReadOnlyList<Occurrence> Project(IEnumerable<Slot> slots,DateTime localNow,
        string current,int leadMinutes)
    {
        if (leadMinutes is <=0 or >=1440) throw new ArgumentOutOfRangeException(nameof(leadMinutes));
        var now=new DateTime(localNow.Year,localNow.Month,localNow.Day,localNow.Hour,localNow.Minute,0);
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
            var winner=events[0];
            var competingStart=events.FirstOrDefault(e=>!e.Prepare).Row;
            foreach (var e in events)
            {
                var row=e.Row;
                if (e.Prepare)
                {
                    if (e.NextDay) continue;
                    row.PrepareAt=e.At;
                    row.CompetingStart=competingStart?.Slot.Number;
                    if (e!=winner) row.PreparationPreemptedBy=winner.Row.Slot.Number;
                }
                else
                {
                    row.ActiveAtStart=current;
                    if (e!=winner) row.StartPreemptedBy=winner.Row.Slot.Number;
                }
            }
            if (winner.Prepare && winner.Row.Slot is {Available:true,ProbeOnly:false,Target:{ } name})
                current=name;
        }
        return result.OrderBy(row=>row.StartAt).ThenBy(row=>row.Slot.Number).ToArray();
    }
}
