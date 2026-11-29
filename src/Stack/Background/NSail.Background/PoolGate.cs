// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace NSail.Background;

// A pass holds its advisory lock on one pooled connection and asks the same pool for a second
// one for its work, so passes that all start together can fill the pool with locks and wait on
// each other. The gate admits as many passes per pool as it has pairs of connections, and the
// rest wait their turn outside the pass's budget. The cap is the host's to set and is never
// raised here.
sealed class PoolGate
{
    readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();

    // Null where the store is not Postgres: it has no pool this gate knows.
    public async Task<IAsyncDisposable?> Enter(DbContext? db, CancellationToken cancellationToken)
    {
        if (db is null || !db.Database.IsNpgsql() || db.Database.GetConnectionString() is not { } connectionString)
        {
            return null;
        }

        var gate = _gates.GetOrAdd(connectionString, static key => new SemaphoreSlim(Slots(key)));

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        return new Lease(gate);
    }

    static int Slots(string connectionString)
    {
        return Math.Max(1, new NpgsqlConnectionStringBuilder(connectionString).MaxPoolSize / 2);
    }

    // The lock first, then the slot: the next pass is admitted once this one's connections are back.
    public sealed class Together(IAsyncDisposable? first, IAsyncDisposable? second) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (first is not null)
                {
                    await first.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                if (second is not null)
                {
                    await second.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    sealed class Lease(SemaphoreSlim gate) : IAsyncDisposable
    {
        int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}
