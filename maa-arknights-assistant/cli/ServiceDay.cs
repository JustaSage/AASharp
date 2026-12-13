// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;

namespace AASharp;

/// <summary>A daily interval on a service using a fixed UTC offset.
/// Local clock changes on a viewer's computer do not move its boundaries.</summary>
public sealed class ServiceDay
{
    /// <summary>The service's calendar date at the last reset.</summary>
    public DateOnly Date => DateOnly.FromDateTime(Start.DateTime);
    public DateTimeOffset Start { get; }
    public DateTimeOffset Next { get; }

    ServiceDay(DateTimeOffset start)
    {
        Start=start;
        Next=start.AddDays(1);
    }

    /// <summary>Both boundaries must be representable as DateTimeOffset.
    /// Use only for a fixed offset, not a region observing daylight saving time.</summary>
    public static ServiceDay At(DateTimeOffset instant,TimeSpan offset,TimeOnly reset)
    {
        var clock=instant.ToOffset(offset).DateTime;
        var date=DateOnly.FromDateTime(clock);
        if (TimeOnly.FromDateTime(clock)<reset) date=date.AddDays(-1);
        return new(new DateTimeOffset(date.ToDateTime(reset),offset));
    }

    /// <summary>Includes the opening instant, excludes the next reset.
    /// For history, also check that the observation is not in the future.</summary>
    public bool Contains(DateTimeOffset instant) => Start<=instant && instant<Next;

    /// <summary>Did an operation already in progress at the opening boundary
    /// finish in this interval? A start exactly at the boundary belongs here.</summary>
    public bool CompletedAcrossReset(DateTimeOffset started,DateTimeOffset finished) =>
        started<Start && Contains(finished);

    /// <summary>Time during which every input service is still on its observed date.</summary>
    public sealed record Interval(DateTimeOffset Start,DateTimeOffset End)
    {
        public bool Contains(DateTimeOffset instant) => Start<=instant && instant<End;
    }

    /// <summary>Intersect daily intervals from different clocks. An empty
    /// input or disjoint intervals have no common window.</summary>
    public static Interval? CommonWindow(IEnumerable<ServiceDay> days)
    {
        ArgumentNullException.ThrowIfNull(days);
        using var rows=days.GetEnumerator();
        if (!rows.MoveNext()) return null;
        var start=rows.Current.Start;
        var end=rows.Current.Next;
        while (rows.MoveNext())
        {
            if (rows.Current.Start>start) start=rows.Current.Start;
            if (rows.Current.Next<end) end=rows.Current.Next;
            if (start>=end) return null;
        }
        return new(start,end);
    }
}
