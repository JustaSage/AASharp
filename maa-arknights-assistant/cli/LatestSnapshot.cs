// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;

namespace AASharp;

/// <summary>Show only the latest requested snapshot. Run all state transitions
/// on one dispatcher. The caller owns the actual reads and any cancellation.</summary>
public sealed class LatestSnapshot<TKey,TInput> where TKey:notnull
{
    public sealed class Request
    {
        internal Request(TKey key,TInput input) { Key=key; Input=input; }
        public TKey Key { get; }
        public TInput Input { get; }
    }

    Request? active,waiting;
    TKey? latest;
    bool hasKey;

    /// <summary>Start the returned request, if any. During an active read only
    /// the newest pending input is kept. Use immutable keys and stable inputs.</summary>
    public Request? Offer(TKey key,TInput input,bool force=false)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!force && hasKey && EqualityComparer<TKey>.Default.Equals(latest,key)) return null;
        latest=key;
        hasKey=true;
        var request=new Request(key,input);
        if (active==null) return active=request;
        waiting=request;
        return null;
    }

    /// <summary>Finish both successful and failed reads. Publish the result
    /// only when true. Always start next when it is non-null.</summary>
    public bool Finish(Request request,out Request? next)
    {
        next=null;
        if (request==null || !ReferenceEquals(request,active)) return false;
        next=active=waiting;
        waiting=null;
        return next==null;
    }

    /// <summary>Detach an old view. A late result cannot update a new one,
    /// even if both views requested the exact same key.</summary>
    public void Reset()
    {
        active=waiting=null;
        latest=default;
        hasKey=false;
    }
}
