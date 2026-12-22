// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;

namespace NSail.Data;

/// <summary>First touch migrates: a tenant database carries no schema until the first request
/// that reaches it, and that request pays for the chain. Abstract so nothing outside the seam
/// has to name the app's <c>DbContext</c> to ask for it.</summary>
public abstract class TenantMigrator
{
    /// <summary>Brings this scope's own tenant database up to the chain, once per database and
    /// under a lock that crosses processes. The tenant is the scope's rather than a parameter
    /// because the context this migrates is the scope's: a database named from outside would
    /// migrate one thing and serve another. A scope with no tenant resolved does nothing. The
    /// token is the host's, never the triggering request's, as the bootstrap's is.</summary>
    public abstract Task MigrateCurrent(CancellationToken cancellationToken = default);

    /// <summary>The same, for a database whose chain was already applied once: one a deploy has
    /// moved ahead of is brought up to it, and one no request has migrated yet is left as it is.
    /// The caller is work with no request behind it — a background pass provisions
    /// nothing.</summary>
    public abstract Task CatchUpCurrent(CancellationToken cancellationToken = default);
}

sealed class TenantMigrator<TDbContext> : TenantMigrator
    where TDbContext : DbContext
{
    readonly TenancyProvider _tenancy;
    readonly TenantDatabases _databases;
    readonly IDbContextFactory<TDbContext> _contexts;
    readonly IEnumerable<ITenantCache> _caches;

    public TenantMigrator(
        TenancyProvider tenancy,
        TenantDatabases databases,
        IDbContextFactory<TDbContext> contexts,
        IEnumerable<ITenantCache> caches)
    {
        ArgumentNullException.ThrowIfNull(tenancy);
        ArgumentNullException.ThrowIfNull(databases);
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(caches);

        _tenancy = tenancy;
        _databases = databases;
        _contexts = contexts;
        _caches = caches;
    }

    public override Task MigrateCurrent(CancellationToken cancellationToken = default)
    {
        if (_tenancy.Current is not { IsResolved: true, Database: { } database } tenant)
        {
            return Task.CompletedTask;
        }

        return _databases.FirstTouch(database, token => Apply(tenant, token), cancellationToken);
    }

    public override async Task CatchUpCurrent(CancellationToken cancellationToken = default)
    {
        if (_tenancy.Current is not { IsResolved: true, Database: { } database } tenant || _databases.Touched(database))
        {
            return;
        }

        string connection;

        // Asked outside the lock: a touch racing this one is waited for by the lock below once
        // the history shows, and a database with none is not this caller's to start.
        await using (var context = await _contexts.CreateDbContextAsync(cancellationToken))
        {
            if (!(await context.Database.GetAppliedMigrationsAsync(cancellationToken)).Any())
            {
                return;
            }

            connection = context.Database.GetConnectionString()!;
        }

        // On the scope's own string, so a background pass's lock session is one its pass empties.
        await _databases.FirstTouch(database, connection, token => Apply(tenant, token), cancellationToken);
    }

    async Task Apply(Tenant tenant, CancellationToken cancellationToken)
    {
        await using var context = await _contexts.CreateDbContextAsync(cancellationToken);

        await context.Database.MigrateAsync(cancellationToken);

        // A seed migration's rows land beside every cache, which a job may have filled from this
        // database before any request reached it.
        foreach (var cache in _caches)
        {
            cache.Forget(tenant);
        }
    }
}
