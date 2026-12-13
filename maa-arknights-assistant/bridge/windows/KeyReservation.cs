// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.Linq;

namespace AASharp;

/// <summary>
/// Temporarily add keys to a shared deduplication set. Only keys newly
/// acquired by this instance are owned. An existing key is always skipped.
/// All users must lock the same set and release only their own keys.
/// </summary>
public sealed class KeyReservation<T> : IDisposable where T : notnull
{
    readonly HashSet<T> shared;
    readonly List<T> acquired;
    bool disposed;

    public int Count => acquired.Count;

    public KeyReservation(HashSet<T> shared,IEnumerable<T> keys)
    {
        ArgumentNullException.ThrowIfNull(shared);
        ArgumentNullException.ThrowIfNull(keys);
        this.shared=shared;
        // User iteration can fail or block. Finish it before entering the
        // critical section so no other caller observes a partial batch.
        var batch=keys.ToArray();
        acquired=new List<T>(batch.Length);
        lock (shared)
        {
            try
            {
                foreach (var item in batch)
                    if (shared.Add(item)) acquired.Add(item);
            }
            catch { Dispose(); throw; }
        }
    }

    public void Dispose()
    {
        lock (shared)
        {
            if (disposed) return;
            disposed=true;
            foreach (var item in acquired) shared.Remove(item);
        }
    }
}
