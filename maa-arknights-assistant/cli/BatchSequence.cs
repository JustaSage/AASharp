// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;

namespace AASharp;

/// <summary>Reconstruct an ordered batch when each continuation runs only
/// the untouched suffix. Supply verified segment links and stable item keys.
/// No display labels, dates or elapsed times are used to infer links.</summary>
public static class BatchSequence
{
    public readonly record struct Segment(string Batch,int Total,int Completed);
    public readonly record struct Receipt<T>(string Batch,int Position,T Key);
    public sealed record Sequence<T>(int Total,IReadOnlyList<Receipt<T>> Earlier);

    /// <summary>History is oldest first. Each segment must have completed a
    /// nonempty proper prefix of its selection. Positions are one-based within
    /// each segment. Unrelated batches are ignored. Return null on gaps,
    /// repeated items, ambiguous receipts or incomplete links.</summary>
    public static Sequence<T>? Join<T>(string current,string parent,IReadOnlyList<T> selection,
        IReadOnlyList<Segment> history,IEnumerable<Receipt<T>> receipts,int maxEarlier,
        IEqualityComparer<T>? comparer=null) where T:notnull
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxEarlier);
        if (string.IsNullOrWhiteSpace(current) || selection.Count==0 || history.Count==0 ||
            history.Count>maxEarlier || history[^1].Batch!=parent) return null;
        var ranges=new Dictionary<string,(int Offset,int Count)>(StringComparer.Ordinal);
        int total=history[0].Total, remaining=total;
        if (total<=selection.Count || total-selection.Count>maxEarlier) return null;
        foreach (var part in history)
        {
            if (string.IsNullOrWhiteSpace(part.Batch) || part.Batch==current || part.Total!=remaining ||
                part.Completed<1 || part.Completed>=remaining ||
                !ranges.TryAdd(part.Batch,(total-remaining,part.Completed))) return null;
            remaining-=part.Completed;
        }
        if (remaining!=selection.Count) return null;

        var keys=new HashSet<T>(comparer);
        foreach (var key in selection)
            if (key==null || !keys.Add(key)) return null;
        var earlier=new Receipt<T>[total-remaining];
        int count=0;
        foreach (var row in receipts)
        {
            if (row.Batch==null || !ranges.TryGetValue(row.Batch,out var range)) continue;
            if (row.Position<1 || row.Position>range.Count || row.Key==null || !keys.Add(row.Key)) return null;
            int index=range.Offset+row.Position-1;
            if (earlier[index].Position!=0) return null;
            earlier[index]=row;
            count++;
        }
        return count==earlier.Length ? new(total,Array.AsReadOnly(earlier)) : null;
    }
}
