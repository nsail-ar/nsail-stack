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

    // One touch per key in this process at a time, and its waiters wait here, on no connection:
    // a waiter that held one would take it from the pool its holder's work draws from, and a
    // crowd larger than the pool would leave the holder none.
    readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    // Every key this process holds shares one session per connection string, so the locks cost
    // one connection however many tenants are touched at once. The session holds its locks
    // reentrantly, which is why the gates above fence this process and the session only others.
    readonly AdvisoryLocks _locks = new();

    /// <summary>Whether this process has already run <paramref name="key"/>, so a caller can skip
    /// what it would build only to ask.</summary>
    public bool Has(string key)
    {
        return _done.ContainsKey(key);
    }

    /// <summary>Runs <paramref name="work"/> at most once per <paramref name="key"/>, and never
    /// twice at the same moment anywhere: the lock is a Postgres advisory lock, so it crosses
    /// processes and machines with no infrastructure behind it. Two first touches produce one
    /// run and one wait, and a wait holds no connection.</summary>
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

        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));

        await gate.WaitAsync(cancellationToken);

        try
        {
            if (_done.ContainsKey(key))
            {
                return;
            }

            await using (await Take(connectionString, key, cancellationToken))
            {
                await work(cancellationToken);
            }

            _done[key] = true;
        }
        finally
        {
            gate.Release();
        }
    }

    // Another process's touch is waited out by asking again rather than in pg_advisory_lock, which
    // would hold the shared session, and with it every other key's, until that touch ends.
    async Task<IAsyncDisposable> Take(string connectionString, string key, CancellationToken cancellationToken)
    {
        var pause = TimeSpan.FromMilliseconds(50);

        while (true)
        {
            if (await _locks.TryTake(connectionString, key, cancellationToken) is { } held)
            {
                return held;
            }

            await Task.Delay(pause, cancellationToken);

            pause = TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, TimeSpan.FromSeconds(1).Ticks));
        }
    }
}
