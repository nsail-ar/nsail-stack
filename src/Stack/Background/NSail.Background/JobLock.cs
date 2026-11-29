// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSail.Data;

namespace NSail.Background;

// The advisory lock a pass holds, on the job's store. The job shares its scope's DbContext and
// its transactions, so the lock rides a connection of its own (AdvisoryLock).
static class JobLock
{
    // The passes that may hold a lock on one pool at once: half its Maximum Pool Size, so each
    // holder has a connection left for its work beside its lock's. With no bound, the lock
    // connections of passes that start together take the whole pool and every pass waits out a
    // rental for its first query. Static because the pool is the process's, whichever runner
    // rents from it; null where the string does not pool.
    static readonly ConcurrentDictionary<string, SemaphoreSlim?> _holders = new();

    // Null where the lock is held elsewhere. A store that is not Postgres has no such lock to
    // take and is answered as a single instance, which is all it can be. The key names the job
    // by its full name: two kits' jobs of one simple name are not siblings.
    public static async Task<IAsyncDisposable?> TryTake(DbContext? db, Type job, string tenant, CancellationToken cancellationToken)
    {
        if (db is null || !db.Database.IsNpgsql() || db.Database.GetConnectionString() is not { } connectionString)
        {
            return NoLock.Instance;
        }

        return await Take(connectionString, Name(job) + "\n" + tenant, cancellationToken).ConfigureAwait(false);
    }

    // Install-wide work under a per-tenant connection: the DbContext cannot be asked for, so the
    // lock sits on the maintenance database the roster is read from. That database is the
    // cluster's, so the key carries the cell's prefix and the job's full name.
    public static async Task<IAsyncDisposable?> TryTakeOnCluster(TenantDatabases? databases, Type job, CancellationToken cancellationToken)
    {
        if (databases is null)
        {
            return NoLock.Instance;
        }

        return await Take(databases.MaintenanceConnection, databases.CellPrefix + Name(job), cancellationToken).ConfigureAwait(false);
    }

    static async Task<IAsyncDisposable?> Take(string connectionString, string key, CancellationToken cancellationToken)
    {
        var holders = _holders.GetOrAdd(connectionString, Holders);

        if (holders is null)
        {
            return await AdvisoryLock.TryTake(connectionString, key, cancellationToken).ConfigureAwait(false);
        }

        await holders.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (await AdvisoryLock.TryTake(connectionString, key, cancellationToken).ConfigureAwait(false) is { } held)
            {
                return new Held(held, holders);
            }
        }
        catch
        {
            holders.Release();

            throw;
        }

        holders.Release();

        return null;
    }

    static SemaphoreSlim? Holders(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);

        return builder.Pooling ? new SemaphoreSlim(Math.Max(1, builder.MaxPoolSize / 2)) : null;
    }

    static string Name(Type job)
    {
        return job.FullName ?? job.Name;
    }

    sealed class Held : IAsyncDisposable
    {
        readonly AdvisoryLock _lock;
        readonly SemaphoreSlim _holders;

        public Held(AdvisoryLock held, SemaphoreSlim holders)
        {
            _lock = held;
            _holders = holders;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _lock.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _holders.Release();
            }
        }
    }

    public sealed class NoLock : IAsyncDisposable
    {
        public static NoLock Instance { get; } = new();

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
