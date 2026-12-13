// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;

namespace AASharp;

/// <summary>
/// A small, bounded set of immutable previews. IDs are references, never
/// permission to act. Recheck the target and authorization before taking one.
/// </summary>
public sealed class ReviewWindow<T> where T : class
{
    private readonly TimeSpan lifetime;
    private readonly int capacity;
    private readonly TimeProvider clock;
    private readonly List<(string Id, long Created, T Item)> entries = [];

    public ReviewWindow(TimeSpan lifetime, int capacity, TimeProvider? clock = null)
    {
        if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lifetime));
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.lifetime = lifetime;
        this.capacity = capacity;
        this.clock = clock ?? TimeProvider.System;
    }

    private long Purge()
    {
        long now = clock.GetTimestamp();
        int expired = 0;
        while (expired < entries.Count && clock.GetElapsedTime(entries[expired].Created, now) >= lifetime)
            expired++;
        if (expired > 0) entries.RemoveRange(0, expired);
        return now;
    }

    public string Add(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (entries)
        {
            long now = Purge();
            if (entries.Count == capacity) entries.RemoveAt(0);
            string id = Guid.NewGuid().ToString("N");
            entries.Add((id, now, item));
            return id;
        }
    }

    private T? Lookup(string id, bool take)
    {
        lock (entries)
        {
            Purge();
            int index = entries.FindIndex(entry => entry.Id == id);
            if (index < 0) return null;
            var item = entries[index].Item;
            if (take) entries.RemoveAt(index);
            return item;
        }
    }

    public T? Read(string id) => Lookup(id, false);
    public T? Take(string id) => Lookup(id, true);

    public void Clear()
    {
        lock (entries) entries.Clear();
    }
}
