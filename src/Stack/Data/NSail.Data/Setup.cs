// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace NSail.Data;

public static class Setup
{
    public static void AddDbContextSetup<TDbContextSetup>(this IServiceCollection services)
        where TDbContextSetup : class, IDbContextSetup
    {
        services.TryAddEnumerable(ServiceDescriptor.Transient<IDbContextSetup, TDbContextSetup>());
    }

    /// <summary>Registers what an app plants for a tenant on its first touch. Registered by
    /// every mode and asked for by one: where the rows are the install's, a tenant's first
    /// touch never happens.</summary>
    public static void AddTenantSeed<TTenantSeed>(this IServiceCollection services)
        where TTenantSeed : class, ITenantSeed
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeed, TTenantSeed>());
    }

    /// <summary>Registers a singleton that keeps a tenant's rows in memory, and tells the first
    /// touch to make it forget the tenant it has just migrated or planted.</summary>
    public static void AddTenantCache<TTenantCache>(this IServiceCollection services)
        where TTenantCache : class, ITenantCache
    {
        services.TryAddSingleton<TTenantCache>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITenantCache, TTenantCache>(provider => provider.GetRequiredService<TTenantCache>()));
    }

    /// <summary>Declares ids the install freezes and code names by constant, so the seam that
    /// answers "this row, in this scope" (<see cref="TenancyProvider.Row(Guid)"/>) translates
    /// those and nothing else. Declared where the constants live, never discovered.</summary>
    public static void AddWellKnownRows(this IServiceCollection services, IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IWellKnownRows>(new DeclaredRows(ids));
    }

    /// <summary>Declares the ids the seeded rows of an <see cref="IInstallScoped"/> entity carry,
    /// so the seam that answers a document's ids (<see cref="TenancyProvider.Owned(Guid)"/>) knows
    /// which of them name a row every scope shares. Declared where those rows are seeded, never
    /// discovered — a guid is not readable back to the table it came from.</summary>
    public static void AddInstallScopedRows(this IServiceCollection services, IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IInstallScopedRows>(new DeclaredRows(ids));
    }

    /// <summary>The tenancy seam and the product's context in one call: the host states its
    /// install connection string and, optionally, its tenancy mode, and the seam owns
    /// everything between that string and the <see cref="DbContext"/> handlers inject. The
    /// context comes from an <see cref="IDbContextFactory{TContext}"/> asked per scope, from
    /// that scope's own <see cref="TenancyProvider"/> — a resolution that varies per request
    /// needs no second shape here, and a Blazor component whose circuit outlives a request has
    /// a context of its own to open. A mode that connects per tenant additionally registers the
    /// registry, the provider a resolver fills and the first-touch migrator; who fills it is
    /// the host's half (the tenancy middleware), and a host that fills nothing keeps the
    /// refusal. A mode that scopes ROWS to the tenant needs the same resolved provider and
    /// none of the rest: the database is the install's, and the wall is the column the model
    /// puts on every entity.</summary>
    public static IServiceCollection AddDataAccess<TDbContext>(
        this IServiceCollection services,
        string connectionString,
        TenancyOptions? tenancy = null)
        where TDbContext : DbContext, ITenanted, IHasOrgScope
    {
        ArgumentNullException.ThrowIfNull(services);

        tenancy ??= new TenancyOptions();

        services.AddSingleton(tenancy);

        // The org half of what a context is scoped to, at its own default: every branch, which
        // is what a host that resolves no session organization means. Whoever knows where the
        // caller stands enters the subtree onto this scope instead (Iam), and a host that
        // composes no Iam reads the whole company, exactly as it did before the filter existed.
        services.TryAddScoped<OrgScopeProvider>();

        // Registered by every mode and consulted by one, like the seed above: the set is the
        // install's own declaration and does not vary with the wall, so the seam reading it
        // answers the same shape everywhere and the mode alone decides what it does with it.
        services.TryAddSingleton<WellKnownRows>();
        services.TryAddSingleton<InstallScopedRows>();

        if (tenancy.Connection == TenancyScope.Tenant)
        {
            // Built once here only so a cell that names its product or its cell badly is refused
            // at startup, not on the first request; the instance that serves comes from the factory.
            _ = new TenantDatabases(tenancy, connectionString, TimeProvider.System);

            // A factory so the memo's clock is the host's own.
            services.AddSingleton(provider => new TenantDatabases(tenancy, connectionString, provider.GetRequiredService<TimeProvider>()));

            // The roster of the wall that has a registry: the databases themselves, so a tenant
            // provisioned after this process started is swept without a restart.
            services.AddSingleton(provider => new TenantRoster(tenancy, provider.GetRequiredService<TenantDatabases>()));

            services.AddScoped<TenantMigrator, TenantMigrator<TDbContext>>();
        }

        if (tenancy.Rows == TenancyScope.Tenant)
        {
            // The twin of the migrator above, for the wall that has no database to migrate: a
            // tenant here is a slug and nothing else until its first request plants its rows.
            services.AddSingleton<FirstTouch>();
            services.AddScoped<TenantBootstrap, TenantBootstrap<TDbContext>>();

            // And the roster of the wall that has no registry to read: whoever the install
            // declared in Tenancy:Tenants, refused here if one of them cannot be a slug, plus
            // whoever the file it may also name holds, read again whenever it changes.
            services.AddSingleton(new TenantRoster(tenancy));

            // The setting the row policies compare against is written once per connection open
            // (TenantSession), so a tuning switch that makes a connection outlive the scope that
            // wrote it is the leak those policies exist to close, and it is refused at startup
            // rather than written down as a thing to remember: No Reset On Close returns a
            // connection to the pool without the DISCARD ALL that clears the setting. Npgsql
            // itself refuses a Multiplexing key, the other such switch.
            var npgsql = new NpgsqlConnectionStringBuilder(connectionString);

            if (npgsql.NoResetOnClose)
            {
                throw new InvalidOperationException(
                    $"Tenancy:Mode is {tenancy.Mode}, whose wall is the tenant column, and the connection string turns Npgsql's No Reset On Close on. The tenant reaches Postgres as a session setting written per connection open, so a pooled connection returned without its reset would still name one tenant when the next scope — a job or a startup pass, which write none — takes it.");
            }

            // Whether the second wall actually stands, asked once at startup. Only where the
            // column is the wall: the policies are in every mode's chain, but under the other
            // modes the connection is the wall and a role that could bypass them changes
            // nothing. Here it is the difference between a second wall and DDL.
            services.AddHostedService<TenantWall>();
        }
        else if (tenancy.RequireRowSecurity)
        {
            // And the switch is only answerable there, so a cell that turned it on without
            // moving Tenancy:Mode is refused rather than served silence: the wall it asks for
            // is the tenant column, nothing asks the role under the other modes, and the
            // install would start with neither the refusal nor the warning the switch is for.
            throw new InvalidOperationException(
                $"Tenancy:RequireRowSecurity is on and Tenancy:Mode is {tenancy.Mode}, whose wall is the connection and not the tenant column. The switch asks the Postgres role about the row policies, which only wall anything under SingleDb — state the mode beside it, or clear it.");
        }

        if (tenancy.Connection == TenancyScope.Tenant || tenancy.Rows == TenancyScope.Tenant)
        {
            services.AddScoped<ResolvedTenancyProvider>();
            services.AddScoped<TenancyProvider>(provider => provider.GetRequiredService<ResolvedTenancyProvider>());

            // What the install says about the tenant this scope is in, for the edge that refuses
            // a suspended one and the runner that does not sweep it. Registered by both walls and
            // by neither of the modes that resolve nothing: an install with one customer has no
            // state to read and nobody to refuse.
            services.AddScoped<TenantStates>();

            // What keeps that reading off every request, and the clock its window is judged by.
            // One memo for the process — it is this process's whole memory of the fleet's state —
            // and the clock is TryAdd so a host or a suite can hand over its own.
            services.TryAddSingleton<TenantStateMemo>();
            services.TryAddSingleton(TimeProvider.System);
        }

        services.TryAddScoped<TenancyProvider>();

        // Scoped, not the default singleton: the factory reads the scope's TenancyProvider, and
        // a singleton would bind the first scope's answer for the life of the process. A scoped
        // lifetime is also what makes TDbContext itself resolvable — EF registers it from this
        // factory only at this lifetime, which is why nothing here registers the context.
        services.AddDbContextFactory<TDbContext>(
            (provider, options) =>
            {
                var scoped = provider.GetRequiredService<TenancyProvider>();

                options.UseNpgsql(
                    scoped.ResolveConnection(connectionString),
                    npgsql => npgsql.MigrationsAssembly(typeof(TDbContext).Assembly.GetName().Name));

                // Every save the process makes goes through one interceptor rather than through
                // a rule each handler keeps: the tenant a row is written under is read from the
                // context, which is the same answer the query filter reads it back with. And
                // every connection it opens carries the same answer as a session setting, which
                // is what the row policies in the chain compare against — registered by every
                // mode, because the policies are in every mode's chain (TenantSession). Each of
                // those connections is opened through a server's restart (TransientOpen).
                options.AddInterceptors(new TenantStamp(), new TransientOpen(), new TenantSession(scoped));

                // EF's own report of a failed command, query, save or transaction is a copy of
                // the exception the call throws, and only where that exception ends is it known
                // to be an error: a restart's failure the unit runs again past is not one, and
                // one that reaches the caller is logged there (the error middleware, the runner).
                options.ConfigureWarnings(warnings => warnings.Log(
                    (RelationalEventId.CommandError, LogLevel.Warning),
                    (RelationalEventId.ConnectionError, LogLevel.Warning),
                    (RelationalEventId.TransactionError, LogLevel.Warning),
                    (CoreEventId.QueryIterationFailed, LogLevel.Warning),
                    (CoreEventId.SaveChangesFailed, LogLevel.Warning)));
            },
            ServiceLifetime.Scoped);

        services.SetDefaultDbContext<TDbContext>();

        return services;
    }
}
