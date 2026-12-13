// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace AASharp;

/// <summary>Merge already verified batch receipts without equating labels with identities.</summary>
/// <remarks>Use a stable batch identifier, a one-based position and a value-comparable
/// detail. Materializes a bounded input snapshot. Supply newer batches first for ties.</remarks>
public static class ReceiptBook
{
    public readonly record struct Entry<T>(string Batch,int Position,DateTimeOffset When,T Detail);
    public sealed record Window<T>(IReadOnlyList<Entry<T>> Entries,bool Rejected,DateTimeOffset? TruncatedAt)
    {
        public bool Limited => Rejected || TruncatedAt!=null;
    }

    /// <summary>Count by the local calendar date of each receipt, including repeated hours.</summary>
    public static Window<T> Today<T>(IEnumerable<Entry<T>> source,DateTimeOffset now,TimeZoneInfo zone,int capacity)
    {
        var date=TimeZoneInfo.ConvertTime(now,zone).Date;
        return Select(source,now,t=>TimeZoneInfo.ConvertTime(t,zone).Date==date,capacity);
    }

    /// <summary>Retain a rolling interval for storage. Its lower boundary is inclusive.</summary>
    public static Window<T> Recent<T>(IEnumerable<Entry<T>> source,DateTimeOffset now,TimeSpan age,int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(age,TimeSpan.Zero);
        return Select(source,now,t=>now-t<=age,capacity);
    }

    static Window<T> Select<T>(IEnumerable<Entry<T>> source,DateTimeOffset now,
        Func<DateTimeOffset,bool> include,int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        bool rejected=false;
        var accepted=new List<Entry<T>>();
        // Reconcile before filtering by time. Two dates for one position cannot
        // turn into a valid observation on either day by filtering the other out.
        foreach (var group in source.GroupBy(r=>(r.Batch,r.Position)))
        {
            var first=group.First();
            if (first.Position<1 || string.IsNullOrWhiteSpace(first.Batch) ||
                first.When>now || group.Any(row=>row!=first))
            {
                rejected=true;
                continue;
            }
            if (include(first.When)) accepted.Add(first);
        }
        var sorted=accepted.OrderByDescending(r=>r.When).ToArray();
        return new(Array.AsReadOnly(sorted.Length<=capacity ? sorted : sorted[..capacity]),
            rejected,sorted.Length>capacity ? sorted[capacity].When : null);
    }
}
