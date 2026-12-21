// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;

namespace NSail.Data;

/// <summary>Work a tenant pays for exactly once per process, on the first request that needs it
/// or the first background pass over a tenant a request already reached: applying
/// the chain to a database provisioning only created, planting the rows a shared database's
/// tenant is born with. Shared by both walls because the discipline is the same one — a lock
/// that crosses processes, and a memo that keeps the cost off every later request.</summary>
sealed class FirstTouch
{
    // What this process has already done. The lock below is what makes the answer safe across
    // processes; this only keeps the cost off every later request.
    readonly ConcurrentDictionary<string, bool> _done = new(StringComparer.Ordinal);

    // One caller per key at a time in this process, the others waiting here in memory: a caller
    // that waited on the lock itself would hold a pooled connection while it did, and a burst
    // wider than the pool would leave the one holding the lock none to do its work on.
    readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new(StringComparer.Ordinal);

    /// <summary>Whether this process has already run <paramref name="key"/>, so a caller can skip
    /// what it would build only to ask.</summary>
    public bool Has(string key)
    {
        return _done.ContainsKey(key);
    }

    /// <summary>Runs <paramref name="work"/> at most once per <paramref name="key"/>, and never
    /// twice at the same moment anywhere: the lock is a Postgres advisory lock, so it crosses
    /// processes and machines with no infrastructure behind it. Two first touches produce one
    /// run and one wait, and callers in one process wait for their turn holding no
    /// connection.</summary>
    public async Task Once(
        string connectionString,
        string key,
        Func<CancellationToken, Task> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(work);

        if (_done.ContainsKey(key))
        {
            return;
        }

        var turn = _turns.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));

        await turn.WaitAsync(cancellationToken);

        try
        {
            // The caller whose turn came before this one may have done it.
            if (_done.ContainsKey(key))
            {
                return;
            }

            await using (await AdvisoryLock.Take(connectionString, key, cancellationToken))
            {
                await work(cancellationToken);
            }

            _done[key] = true;

            _turns.TryRemove(key, out _);
        }
        finally
        {
            turn.Release();
        }
    }
}
