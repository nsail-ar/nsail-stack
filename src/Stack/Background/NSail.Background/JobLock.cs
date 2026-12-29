// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using NSail.Data;

namespace NSail.Background;

// The advisory lock a pass holds, on the job's store. The job shares its scope's DbContext and
// its transactions, so the lock rides a connection apart from it, and one the runner's passes
// share (AdvisoryLocks): a connection held per pass would let the runner alone exhaust a capped
// pool, every lock holding the connection its own job waits for.
static class JobLock
{
    // Null where the lock is held elsewhere. A store that is not Postgres has no such lock to
    // take and is answered as a single instance, which is all it can be. The key names the job
    // by its full name: two kits' jobs of one simple name are not siblings.
    public static async Task<IAsyncDisposable?> TryTake(AdvisoryLocks locks, DbContext? db, Type job, string tenant, CancellationToken cancellationToken)
    {
        if (db is null || !db.Database.IsNpgsql() || db.Database.GetConnectionString() is not { } connectionString)
        {
            return NoLock.Instance;
        }

        return await locks.TryTake(connectionString, Name(job) + "\n" + tenant, cancellationToken).ConfigureAwait(false);
    }

    // Work under a per-tenant connection: the lock sits on the maintenance database the roster
    // is read from, never on the tenant's own, so a pass leaves no lock session open on a tenant
    // database and the replica's lock sessions do not grow with the roster. That database is the
    // cluster's, so the key carries the cell's prefix and the job's full name, and the tenant for
    // a tenant's pass.
    public static async Task<IAsyncDisposable?> TryTakeOnCluster(AdvisoryLocks locks, TenantDatabases? databases, Type job, string tenant, CancellationToken cancellationToken)
    {
        if (databases is null)
        {
            return NoLock.Instance;
        }

        var key = databases.CellPrefix + Name(job) + (tenant.Length == 0 ? string.Empty : "\n" + tenant);

        return await locks.TryTake(databases.MaintenanceConnection, key, cancellationToken).ConfigureAwait(false);
    }

    static string Name(Type job)
    {
        return job.FullName ?? job.Name;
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
