// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSail.Data;

namespace NSail.Background.Tests;

sealed class Burst
{
    public Signal Done { get; } = new() { Target = JobPoolTests.Jobs };
}

// One job type per slot: the runner runs one loop per type, so sixteen types are sixteen loops
// whose first passes start together.
sealed class BurstJob<TSlot> : IBackgroundJob
{
    readonly DbContext _db;
    readonly Burst _burst;

    public BurstJob(DbContext db, Burst burst)
    {
        _db = db;
        _burst = burst;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        // Long enough for every loop's first pass to have asked for its lock before any of them
        // asks for a connection of its own.
        await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);

        await _db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);

        _burst.Done.Record();
    }
}

#pragma warning disable CA1812
sealed class S01; sealed class S02; sealed class S03; sealed class S04;
sealed class S05; sealed class S06; sealed class S07; sealed class S08;
sealed class S09; sealed class S10; sealed class S11; sealed class S12;
sealed class S13; sealed class S14; sealed class S15; sealed class S16;
#pragma warning restore CA1812

/// <summary>More jobs than the pool has connections, every first pass at once: each pass gets
/// its lock and its work's connection from the host's own pool, and none waits out a rental.
/// Over a real Postgres, because the pool and the lock are Npgsql's and Postgres's.</summary>
public sealed class JobPoolTests : IAsyncLifetime
{
    public const int Jobs = 16;

    const int Cap = 15;

    // Sixteen jobs of one simple name, so each is counted under its full name.
    static readonly string[] _names = new[]
    {
        typeof(S01), typeof(S02), typeof(S03), typeof(S04), typeof(S05), typeof(S06), typeof(S07), typeof(S08),
        typeof(S09), typeof(S10), typeof(S11), typeof(S12), typeof(S13), typeof(S14), typeof(S15), typeof(S16),
    }.Select(slot => typeof(BurstJob<>).MakeGenericType(slot).ToString()).ToArray();

    readonly string _database = "nsail4577_" + Guid.NewGuid().ToString("N")[..12];

    DbContextOptions<StateDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        await Harness.Execute("postgres", $"CREATE DATABASE \"{_database}\"");

        // A short rental timeout, so a starved pool fails inside the harness's bound.
        _options = new DbContextOptionsBuilder<StateDbContext>()
            .UseNpgsql(ConnectionStrings.Complete($"Host=localhost;Database={_database};Maximum Pool Size={Cap};Timeout=3"))
            .Options;
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();

        await Harness.Execute("postgres", $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Fact]
    public async Task More_jobs_than_the_pool_holds_all_complete_their_first_pass_inside_the_cap()
    {
        using var meters = new Meters();
        var logs = new LogRecorder();
        var burst = new Burst();

        await using var provider = Harness.Build(services =>
        {
            var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa" };

            services.AddSingleton(tenancy);
            services.AddSingleton(new TenantRoster(tenancy));
            services.AddScoped<ResolvedTenancyProvider>();
            services.AddScoped<TenancyProvider>(provider => provider.GetRequiredService<ResolvedTenancyProvider>());
            services.AddScoped<DbContext>(_ => new StateDbContext(_options));
            services.AddSingleton(burst);
            services.AddBackgroundJob<BurstJob<S01>>();
            services.AddBackgroundJob<BurstJob<S02>>();
            services.AddBackgroundJob<BurstJob<S03>>();
            services.AddBackgroundJob<BurstJob<S04>>();
            services.AddBackgroundJob<BurstJob<S05>>();
            services.AddBackgroundJob<BurstJob<S06>>();
            services.AddBackgroundJob<BurstJob<S07>>();
            services.AddBackgroundJob<BurstJob<S08>>();
            services.AddBackgroundJob<BurstJob<S09>>();
            services.AddBackgroundJob<BurstJob<S10>>();
            services.AddBackgroundJob<BurstJob<S11>>();
            services.AddBackgroundJob<BurstJob<S12>>();
            services.AddBackgroundJob<BurstJob<S13>>();
            services.AddBackgroundJob<BurstJob<S14>>();
            services.AddBackgroundJob<BurstJob<S15>>();
            services.AddBackgroundJob<BurstJob<S16>>();
        }, logs);

        using var watch = new CancellationTokenSource();
        var peak = Peak(watch.Token);

        bool counted;

        try
        {
            // A miss is asserted below the logs, so a starved pool's red prints its error.
            counted = await Harness.Until(provider, () => _names.Sum(name => meters.Passes(name, BackgroundJobMetrics.Succeeded) + meters.Passes(name, BackgroundJobMetrics.Failed)) >= Jobs);
        }
        finally
        {
            await watch.CancelAsync();
        }

        var errors = logs.Entries
            .Where(entry => entry.Level >= LogLevel.Error)
            .Select(entry => $"{entry.Message} {entry.Exception?.GetType().Name} over {entry.Exception?.GetBaseException().GetType().Name}: {entry.Exception?.GetBaseException().Message}")
            .ToList();

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        Assert.Equal(Jobs, burst.Done.Count);
        Assert.InRange(await peak, 1, Cap);
        Assert.True(counted, $"the {Jobs} passes were not counted within the harness's bound.");

        meters.Poll();

        Assert.Equal(Jobs, _names.Sum(name => meters.Passes(name, BackgroundJobMetrics.Succeeded)));
    }

    // The most sessions the server listed on the test database while the runner ran, read on a
    // connection outside the pool under test.
    async Task<long> Peak(CancellationToken cancellationToken)
    {
        await using var admin = new NpgsqlConnection(
            ConnectionStrings.Complete("Host=localhost;Database=postgres;Pooling=false"));

        await admin.OpenAsync(CancellationToken.None);

        await using var count = new NpgsqlCommand($"SELECT count(*) FROM pg_stat_activity WHERE datname = '{_database}'", admin);

        var peak = 0L;

        while (!cancellationToken.IsCancellationRequested)
        {
            peak = Math.Max(peak, (long)(await count.ExecuteScalarAsync(CancellationToken.None))!);

            await Task.Delay(TimeSpan.FromMilliseconds(10), CancellationToken.None);
        }

        return peak;
    }
}
