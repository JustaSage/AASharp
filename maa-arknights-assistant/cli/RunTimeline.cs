// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;

namespace AASharp;

/// <summary>Project ordered observations into one local calendar, retaining each UTC offset.</summary>
public static class RunTimeline
{
    public readonly record struct Moment(DateTimeOffset Local, int DayOffset);

    public enum Timing { Unknown, Before, Overlap, After }

    /// <summary>Compare an observed interval to a recorded boundary. Equal
    /// timestamps overlap. An open interval that started earlier has no known
    /// end, so it cannot establish activity at or after the boundary.</summary>
    public static Timing CompareActivity(DateTimeOffset? boundary,DateTimeOffset start,
        DateTimeOffset? end,DateTimeOffset now)
    {
        if (boundary==null || boundary>now || start>now || end>now || end<start) return Timing.Unknown;
        if (start>boundary) return Timing.After;
        if (start==boundary || end>=boundary) return Timing.Overlap;
        return end==null ? Timing.Unknown : Timing.Before;
    }

    public sealed record Window(Moment First, Moment? Last, IReadOnlyList<Moment?> Checkpoints)
    {
        public bool SpansDates => Last is {} end && First.DayOffset != end.DayOffset;
        public bool OffsetChanged => Last is {} end && First.Local.Offset != end.Local.Offset;
    }

    public static Moment At(DateTimeOffset instant, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local=TimeZoneInfo.ConvertTime(instant,zone);
        var today=TimeZoneInfo.ConvertTime(now,zone);
        return new(local,DateOnly.FromDateTime(local.DateTime).DayNumber-DateOnly.FromDateTime(today.DateTime).DayNumber);
    }

    /// <summary>Compare real instants before formatting wall times. A missing checkpoint
    /// stays missing. Future or out-of-order observations invalidate only this timeline.</summary>
    public static Window? Project(DateTimeOffset first, DateTimeOffset? last,
        IReadOnlyList<DateTimeOffset?> checkpoints, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (first>now || last<first || last>now) return null;
        var values=new Moment?[checkpoints.Count];
        var previous=first;
        for (int i=0;i<checkpoints.Count;i++)
        {
            if (checkpoints[i] is not {} instant) continue;
            if (instant<previous || last==null || instant>last) return null;
            values[i]=At(instant,now,zone);
            previous=instant;
        }
        return new(At(first,now,zone),last is {} end ? At(end,now,zone) : null,Array.AsReadOnly(values));
    }
}
