// SPDX-License-Identifier: CC0-1.0
using System;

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
}
