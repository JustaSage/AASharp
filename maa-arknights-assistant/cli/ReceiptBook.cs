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

    public sealed record Overlap<T>(IReadOnlyList<T> Common,int Matches,DateTimeOffset? LastMatch,int MissingDetails);

    /// <summary>Keep one copy of each consistent observation in a bounded snapshot.
    /// Discard the entire key on conflicting evidence. Use a source-qualified key
    /// when combining producers with independent numbering.</summary>
    public static IReadOnlyList<T> ConsistentBy<T,TKey>(IEnumerable<T> snapshot,Func<T,TKey> key,
        Func<T,T,bool> equivalent,out bool rejected) where TKey:notnull
    {
        ArgumentNullException.ThrowIfNull(equivalent);
        var result=new List<T>();
        rejected=false;
        foreach (var group in snapshot.GroupBy(key))
        {
            var first=group.First();
            if (group.Skip(1).All(row=>equivalent(first,row))) result.Add(first);
            else rejected=true;
        }
        return result.AsReadOnly();
    }

    /// <summary>Compare one plan to independently verified receipts in the selected window.
    /// Each matching receipt counts once. Its operation types are returned in plan order.
    /// Pass null for missing detail, an empty sequence for a known empty result.</summary>
    public static Overlap<T> Compare<T>(IEnumerable<T> planned,
        IEnumerable<(DateTimeOffset When,IEnumerable<T>? Operations)> receipts,IEqualityComparer<T>? comparer=null)
        where T:notnull
    {
        var order=planned.Distinct(comparer).ToArray();
        var selected=new HashSet<T>(order,comparer);
        var common=new HashSet<T>(comparer);
        int count=0,missing=0;
        DateTimeOffset? latest=null;
        foreach (var (at,operations) in receipts)
        {
            if (operations==null) { missing++; continue; }
            bool match=false;
            foreach (var kind in operations)
                if (selected.Contains(kind)) { common.Add(kind); match=true; }
            if (!match) continue;
            count++;
            if (!latest.HasValue || at>latest) latest=at;
        }
        return new(Array.AsReadOnly(order.Where(common.Contains).ToArray()),count,latest,missing);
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
        var accepted=new List<Entry<T>>();
        // Reconcile before filtering by time. Two dates for one position cannot
        // turn into a valid observation on either day by filtering the other out.
        var distinct=ConsistentBy(source,r=>(r.Batch,r.Position),(a,b)=>a==b,out bool rejected);
        foreach (var first in distinct)
        {
            if (first.Position<1 || string.IsNullOrWhiteSpace(first.Batch) || first.When>now)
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
