// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSail.Data;

namespace NSail.Background.Tests;

sealed class A;

sealed class B;

sealed class C;

sealed class D;

sealed class E;

// A per-tenant pass that runs a query after its lock; one closed type per tag, so each is a job.
sealed class PoolJob<TTag> : IBackgroundJob
{
    readonly DbContext _db;
    readonly Signal _signal;

    public PoolJob(DbContext db, Signal signal)
    {
        _db = db;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        await _db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);

        _signal.Record();
    }
}

/// <summary>More jobs than the tenant's pool has slots, all ticking at once: each pass holds its
/// lock connection and then asks the same pool for a second one. Over a real Postgres, because
/// the pool is Npgsql's.</summary>
public sealed class PoolStarvationTests : IAsyncLifetime
{
    readonly string _database = "nsail4576_" + Guid.NewGuid().ToString("N")[..12];

    DbContextOptions<StateDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        await Harness.Execute("postgres", $"CREATE DATABASE \"{_database}\"");

        // Timeout is how long a rent waits for the pool: short, so a starved pass fails inside the test's bound.
        _options = new DbContextOptionsBuilder<StateDbContext>()
            .UseNpgsql(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database};Maximum Pool Size=3;Timeout=3"))
            .Options;
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();

        await Harness.Execute("postgres", $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Fact]
    public async Task Every_pass_completes_with_more_jobs_than_pool_slots()
    {
        var signal = new Signal { Target = 5 };
        var logs = new LogRecorder();

        await using var provider = Harness.Build(
            services =>
            {
                var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa" };

                services.AddSingleton(tenancy);
                services.AddSingleton(new TenantRoster(tenancy));
                services.AddScoped<ResolvedTenancyProvider>();
                services.AddScoped<TenancyProvider>(p => p.GetRequiredService<ResolvedTenancyProvider>());
                services.AddScoped<DbContext>(_ => new StateDbContext(_options));
                services.AddSingleton(signal);
                services.AddBackgroundJob<PoolJob<A>>();
                services.AddBackgroundJob<PoolJob<B>>();
                services.AddBackgroundJob<PoolJob<C>>();
                services.AddBackgroundJob<PoolJob<D>>();
                services.AddBackgroundJob<PoolJob<E>>();
            },
            logs);

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(5, signal.Count);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }
}
