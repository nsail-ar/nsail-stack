// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSail.Data;

namespace NSail.Background.Tests;

sealed class Gate
{
    public TaskCompletionSource Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

// Holds its pass open until the gate is released, so a second runner ticks while the first is
// mid-pass.
sealed class LockedJob : IBackgroundJob
{
    readonly Gate _gate;
    readonly Signal _signal;

    public LockedJob(Gate gate, Signal signal)
    {
        _gate = gate;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Install;

    public async Task Run(CancellationToken cancellationToken)
    {
        _signal.Record();

        await _gate.Open.Task.WaitAsync(cancellationToken);
    }
}

// A per-tenant pass that does work of its own on the store, so a pass that ends ok ran both its
// lock and its rows on a live connection.
sealed class StoreJob : IBackgroundJob
{
    readonly DbContext _db;
    readonly Signal _signal;

    public StoreJob(DbContext db, Signal signal)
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

// Install-wide, on a short cadence, and held open until the gate is released: a second runner
// ticks again and again while the first holds the pass.
sealed class YieldingJob : IBackgroundJob
{
    readonly Gate _gate;
    readonly Signal _signal;

    public YieldingJob(Gate gate, Signal signal)
    {
        _gate = gate;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromMilliseconds(50);

    public TenancyScope Tenancy => TenancyScope.Install;

    public async Task Run(CancellationToken cancellationToken)
    {
        _signal.Record();

        await _gate.Open.Task.WaitAsync(cancellationToken);
    }
}

// StoreJob as a job under a per-tenant connection is written: the context is asked for inside
// the pass, from the scope the runner entered the tenant on.
sealed class TenantStoreJob : IBackgroundJob
{
    readonly IServiceProvider _services;
    readonly Signal _signal;

    public TenantStoreJob(IServiceProvider services, Signal signal)
    {
        _services = services;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        await _services.GetRequiredService<DbContext>().Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);

        _signal.Record();
    }
}

// LockedJob's per-tenant twin.
sealed class HeldTenantJob : IBackgroundJob
{
    readonly Gate _gate;
    readonly Signal _signal;

    public HeldTenantJob(Gate gate, Signal signal)
    {
        _gate = gate;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        _signal.Record();

        await _gate.Open.Task.WaitAsync(cancellationToken);
    }
}

/// <summary>Two replicas over one database: the pass one holds is not run by the other, and the
/// lock is free again once the pass ends. Over a real Postgres, because the advisory lock is
/// Postgres's own.</summary>
public sealed class JobLockTests : IAsyncLifetime
{
    readonly string _database = "nsail3410_" + Guid.NewGuid().ToString("N")[..12];

    // The cluster lock lives on the shared maintenance database, so each run names its own product.
    readonly string _product = "nsail3410-" + Guid.NewGuid().ToString("N")[..12];

    // The tenant databases a test provisioned for its cell, dropped with it.
    readonly List<string> _tenants = [];

    DbContextOptions<StateDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        await Harness.Execute("postgres", $"CREATE DATABASE \"{_database}\"");

        _options = new DbContextOptionsBuilder<StateDbContext>()
            .UseNpgsql(ConnectionStrings.Complete($"Host=localhost;Database={_database}"))
            .Options;
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();

        await Harness.Execute("postgres", $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");

        foreach (var tenant in _tenants)
        {
            await Harness.Execute("postgres", $"DROP DATABASE IF EXISTS \"{tenant}\" WITH (FORCE)");
        }
    }

    [Fact]
    public async Task A_second_runner_skips_the_pass_the_first_holds()
    {
        using var meters = new Meters();
        var gate = new Gate();
        var first = new Signal();
        var second = new Signal();

        await using var one = Build(gate, first);
        var logs = new LogRecorder();

        await using var two = Build(gate, second, logs);

        var runnerOne = Harness.Runner(one);
        var runnerTwo = Harness.Runner(two);

        try
        {
            await runnerOne.StartAsync(CancellationToken.None);
            await first.Reached.WaitAsync(TimeSpan.FromSeconds(10));

            // The second runner's refusal is the signal, so the count is read after it tried.
            var refused = logs.Awaits(entry => entry.Message.Contains("another runner holds its lock", StringComparison.Ordinal));

            await runnerTwo.StartAsync(CancellationToken.None);
            await refused.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(1, first.Count);
            Assert.Equal(0, second.Count);

            meters.Poll();

            Assert.Equal(1, meters.Passes(nameof(LockedJob), BackgroundJobMetrics.Skipped));
            Assert.Equal(0, meters.Passes(nameof(LockedJob), BackgroundJobMetrics.Failed));
        }
        finally
        {
            gate.Open.TrySetResult();

            await runnerOne.StopAsync(CancellationToken.None);
            await runnerTwo.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task The_lock_is_free_once_the_pass_ends()
    {
        var gate = new Gate();
        gate.Open.SetResult();

        var first = new Signal();
        var second = new Signal();

        await using var one = Build(gate, first);

        await Harness.Run(one, first.Reached);

        await using var two = Build(gate, second);

        await Harness.Run(two, second.Reached);

        Assert.Equal(1, second.Count);
    }

    // A yielded pass cannot tell a sibling's pass from a sibling's hang, so a runner whose every
    // pass is yielded keeps its overdue clock running and counts none of them failed.
    [Fact]
    public async Task A_runner_whose_every_pass_a_sibling_holds_stays_overdue()
    {
        using var meters = new Meters();
        var gate = new Gate();
        var first = new Signal();

        await using var one = Build<YieldingJob>(gate, first);
        await using var two = Build<YieldingJob>(gate, new Signal());

        var runnerOne = Harness.Runner(one);

        try
        {
            await runnerOne.StartAsync(CancellationToken.None);
            await first.Reached.WaitAsync(TimeSpan.FromSeconds(10));

            await Harness.Run(two, () =>
            {
                meters.Poll();

                return meters.Passes(nameof(YieldingJob), BackgroundJobMetrics.Skipped) >= 8;
            });

            // A listener of its own, so the readings are this one poll's.
            using var last = new Meters();

            last.Poll();

            Assert.Equal(0, meters.Passes(nameof(YieldingJob), BackgroundJobMetrics.Failed));
            Assert.All(last.Readings(BackgroundJobMetrics.Overdue, nameof(YieldingJob)), overdue => Assert.True(overdue > 3d, $"overdue read {overdue}"));
        }
        finally
        {
            gate.Open.TrySetResult();

            await runnerOne.StopAsync(CancellationToken.None);
        }
    }

    // Under a per-tenant connection a tenant's pass locks on the cluster's maintenance database,
    // under the cell's prefix, the job's full name and the tenant: the replica holds no lock
    // session on any tenant database, and a sibling of the cell still yields.
    [Fact]
    public async Task A_tenant_pass_under_a_per_tenant_connection_locks_on_the_maintenance_database()
    {
        using var meters = new Meters();
        var gate = new Gate();
        var first = new Signal();
        var second = new Signal();
        var logs = new LogRecorder();
        var tenancy = await Cell("eu1", "alfa");

        await using var one = BuildCell<HeldTenantJob>(tenancy, gate, first);
        await using var two = BuildCell<HeldTenantJob>(tenancy, gate, second, logs);

        var runnerOne = Harness.Runner(one);
        var runnerTwo = Harness.Runner(two);

        try
        {
            await runnerOne.StartAsync(CancellationToken.None);
            await first.Reached.WaitAsync(TimeSpan.FromSeconds(10));

            var databases = one.GetRequiredService<TenantDatabases>();
            var probe = new AdvisoryLocks();

            Assert.Null(await probe.TryTake(databases.MaintenanceConnection, databases.CellPrefix + typeof(HeldTenantJob).FullName + "\nalfa"));

            var refused = logs.Awaits(entry => entry.Message.Contains("another runner holds its lock", StringComparison.Ordinal));

            await runnerTwo.StartAsync(CancellationToken.None);
            await refused.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, second.Count);
        }
        finally
        {
            gate.Open.TrySetResult();

            await runnerOne.StopAsync(CancellationToken.None);
            await runnerTwo.StopAsync(CancellationToken.None);
        }
    }

    // What background work holds on the tenant databases once its sweep ended does not grow with
    // them: none, over two as over eight.
    [Fact]
    public async Task A_sweep_leaves_no_idle_connection_on_its_tenant_databases_however_many_there_are()
    {
        var left = new List<long>();

        foreach (var (cell, count) in new[] { ("two", 2), ("eight", 8) })
        {
            using var meters = new Meters();
            var logs = new LogRecorder();
            var tenancy = await Cell(cell, Enumerable.Range(1, count).Select(n => $"t{n}").ToArray());

            await using (var provider = BuildCell<TenantStoreJob>(tenancy, new Gate(), new Signal(), logs))
            {
                var counted = await Harness.Until(provider, meters, nameof(TenantStoreJob), count);

                Assert.True(
                    counted,
                    string.Join(Environment.NewLine, logs.Entries.Where(entry => entry.Level >= LogLevel.Warning).Select(entry => $"{entry.Message} {entry.Exception}")));
            }

            left.Add(await Idle($"{_product}_{cell}_"));
        }

        Assert.Equal([0L, 0L], left);
    }

    // Under a mode that connects per tenant the DbContext's factory throws with no tenant entered,
    // so install-wide work must not be asked for one to lock on.
    [Fact]
    public async Task An_install_job_under_a_per_tenant_connection_with_no_cluster_known_runs_without_a_lock()
    {
        var signal = new Signal();
        var gate = new Gate();
        gate.Open.SetResult();

        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(new TenancyOptions { Mode = TenancyMode.MultiDb });
            services.AddScoped<DbContext>(_ => throw new InvalidOperationException("nothing resolves a tenant"));
            services.AddSingleton(gate);
            services.AddSingleton(signal);
            services.AddBackgroundJob<LockedJob>();
        });

        await Harness.Run(provider, signal.Reached);
    }

    // Two kits' jobs of one simple name over one database are two jobs: each holds its own pass.
    [Fact]
    public async Task Two_jobs_of_one_simple_name_both_run_and_neither_is_skipped()
    {
        using var meters = new Meters();
        var gate = new Gate();
        var twins = new Twins();

        await using var provider = Harness.Build(services =>
        {
            services.AddScoped<DbContext>(_ => new StateDbContext(_options));
            services.AddSingleton(gate);
            services.AddSingleton(twins);
            services.AddBackgroundJob<KitOne.CleanupJob>();
            services.AddBackgroundJob<KitTwo.CleanupJob>();
        });

        var runner = Harness.Runner(provider);

        try
        {
            await runner.StartAsync(CancellationToken.None);

            // Each pass is held open by the gate, so both reaching it means both held a lock at once.
            await twins.One.Reached.WaitAsync(TimeSpan.FromSeconds(10));
            await twins.Two.Reached.WaitAsync(TimeSpan.FromSeconds(10));

            meters.Poll();

            Assert.Equal(0, meters.Passes(nameof(KitOne.CleanupJob), BackgroundJobMetrics.Skipped));
        }
        finally
        {
            gate.Open.TrySetResult();

            await runner.StopAsync(CancellationToken.None);
        }
    }

    // The maintenance database is the cluster's: a sibling of the same cell yields, a neighbouring
    // cell's pass of the same job is not its sibling.
    [Fact]
    public async Task An_install_job_under_a_per_tenant_connection_locks_on_the_cluster_per_cell()
    {
        using var meters = new Meters();
        var gate = new Gate();
        var first = new Signal();
        var sameCell = new Signal();
        var otherCell = new Signal();
        var logs = new LogRecorder();

        await using var one = BuildPerTenant("eu1", gate, first);
        await using var twin = BuildPerTenant("eu1", gate, sameCell, logs);
        await using var neighbour = BuildPerTenant("us1", gate, otherCell);

        var runnerOne = Harness.Runner(one);
        var runnerTwin = Harness.Runner(twin);
        var runnerNeighbour = Harness.Runner(neighbour);

        try
        {
            await runnerOne.StartAsync(CancellationToken.None);
            await first.Reached.WaitAsync(TimeSpan.FromSeconds(10));

            await runnerNeighbour.StartAsync(CancellationToken.None);
            await otherCell.Reached.WaitAsync(TimeSpan.FromSeconds(10));

            // The twin's refusal is the signal, so the count is read after it tried.
            var refused = logs.Awaits(entry => entry.Message.Contains("another runner holds its lock", StringComparison.Ordinal));

            await runnerTwin.StartAsync(CancellationToken.None);
            await refused.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(1, first.Count);
            Assert.Equal(1, otherCell.Count);
            Assert.Equal(0, sameCell.Count);

            meters.Poll();

            Assert.Equal(1, meters.Passes(nameof(LockedJob), BackgroundJobMetrics.Skipped));
        }
        finally
        {
            gate.Open.TrySetResult();

            await runnerOne.StopAsync(CancellationToken.None);
            await runnerTwin.StopAsync(CancellationToken.None);
            await runnerNeighbour.StopAsync(CancellationToken.None);
        }
    }

    // A restart, or an administrator's terminate: the server ends every session the pool holds
    // idle, and the pool hands one out before it learns they are gone.
    [Fact]
    public async Task A_pass_after_the_server_ended_the_pooled_sessions_runs_on_a_live_connection()
    {
        using var meters = new Meters();

        await using (var warm = BuildStore(new Signal()))
        {
            await Harness.Run(warm, meters, nameof(StoreJob), passes: 1);
        }

        await Harness.Terminate(_database);

        var logs = new LogRecorder();
        var signal = new Signal();

        await using var provider = BuildStore(signal, logs);

        await Harness.Run(provider, meters, nameof(StoreJob), passes: 2);

        meters.Poll();

        Assert.Equal(2, meters.Passes(nameof(StoreJob), BackgroundJobMetrics.Succeeded));
        Assert.Equal(0, meters.Passes(nameof(StoreJob), BackgroundJobMetrics.Failed));
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    ServiceProvider BuildStore(Signal signal, LogRecorder? logs = null)
    {
        return Harness.Build(services =>
        {
            var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa" };

            services.AddSingleton(tenancy);
            services.AddSingleton(new TenantRoster(tenancy));
            services.AddScoped<ResolvedTenancyProvider>();
            services.AddScoped<TenancyProvider>(provider => provider.GetRequiredService<ResolvedTenancyProvider>());
            services.AddScoped<DbContext>(_ => new StateDbContext(_options));
            services.AddSingleton(signal);
            services.AddBackgroundJob<StoreJob>();
        }, logs);
    }

    ServiceProvider BuildPerTenant(string cell, Gate gate, Signal signal, LogRecorder? logs = null)
    {
        var tenancy = new TenancyOptions { Mode = TenancyMode.MultiDb, Product = _product, Cell = cell };

        return Harness.Build(services =>
        {
            services.AddSingleton(tenancy);
            services.AddSingleton(new TenantDatabases(tenancy, "Host=localhost;Database=postgres", TimeProvider.System));
            services.AddScoped<DbContext>(_ => throw new InvalidOperationException("nothing resolves a tenant"));
            services.AddSingleton(gate);
            services.AddSingleton(signal);
            services.AddBackgroundJob<LockedJob>();
        }, logs);
    }

    ServiceProvider Build(Gate gate, Signal signal, LogRecorder? logs = null)
    {
        return Build<LockedJob>(gate, signal, logs);
    }

    ServiceProvider Build<TJob>(Gate gate, Signal signal, LogRecorder? logs = null)
        where TJob : class, IBackgroundJob
    {
        return Harness.Build(services =>
        {
            services.AddScoped<DbContext>(_ => new StateDbContext(_options));
            services.AddSingleton(gate);
            services.AddSingleton(signal);
            services.AddBackgroundJob<TJob>();
        }, logs);
    }

    // A cell that connects per tenant, wired as AddDataAccess wires it: the roster is the
    // provisioned databases and the scope's context connects to the tenant it entered.
    ServiceProvider BuildCell<TJob>(TenancyOptions tenancy, Gate gate, Signal signal, LogRecorder? logs = null)
        where TJob : class, IBackgroundJob
    {
        const string install = "Host=localhost;Database=postgres";

        return Harness.Build(services =>
        {
            var databases = new TenantDatabases(tenancy, install, TimeProvider.System);

            services.AddSingleton(tenancy);
            services.AddSingleton(databases);
            services.AddSingleton(new TenantRoster(tenancy, databases));
            services.AddScoped<ResolvedTenancyProvider>();
            services.AddScoped<TenancyProvider>(provider => provider.GetRequiredService<ResolvedTenancyProvider>());
            services.AddScoped<DbContext>(provider => new StateDbContext(new DbContextOptionsBuilder<StateDbContext>()
                .UseNpgsql(provider.GetRequiredService<TenancyProvider>().ResolveConnection(install))
                .Options));
            services.AddSingleton(gate);
            services.AddSingleton(signal);
            services.AddBackgroundJob<TJob>();
        }, logs);
    }

    async Task<TenancyOptions> Cell(string cell, params string[] slugs)
    {
        var tenancy = new TenancyOptions { Mode = TenancyMode.MultiDb, Product = _product, Cell = cell };

        foreach (var slug in slugs)
        {
            var database = $"{_product}_{cell}_{slug}";

            _tenants.Add(database);

            await Harness.Execute("postgres", $"CREATE DATABASE \"{database}\"");
        }

        return tenancy;
    }

    // The sessions the server lists on the cell's databases, once a closed connection's session
    // has had its moment to leave; a pooled one never does.
    static async Task<long> Idle(string prefix)
    {
        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using var count = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE starts_with(datname, @prefix)", admin);

        count.Parameters.AddWithValue("prefix", prefix);

        var sessions = 0L;

        for (var wait = System.Diagnostics.Stopwatch.StartNew(); wait.Elapsed < TimeSpan.FromSeconds(3); await Task.Delay(TimeSpan.FromMilliseconds(50)))
        {
            sessions = (long)(await count.ExecuteScalarAsync())!;

            if (sessions == 0)
            {
                break;
            }
        }

        return sessions;
    }
}
