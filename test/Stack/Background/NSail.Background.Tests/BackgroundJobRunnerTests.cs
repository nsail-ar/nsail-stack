// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Npgsql;
using NSail.Data;

namespace NSail.Background.Tests;

sealed class CountingJob : IBackgroundJob
{
    readonly Signal _signal;

    public CountingJob(Signal signal)
    {
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromMilliseconds(20);

    public TenancyScope Tenancy => TenancyScope.Install;

    public Task Run(CancellationToken cancellationToken)
    {
        _signal.Record();

        return Task.CompletedTask;
    }
}

sealed class ThrowingJob : IBackgroundJob
{
    readonly Signal _signal;

    public ThrowingJob(Signal signal)
    {
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromMilliseconds(20);

    public TenancyScope Tenancy => TenancyScope.Install;

    public Task Run(CancellationToken cancellationToken)
    {
        if (_signal.Record() == 1)
            throw new InvalidOperationException("the first tick fails");

        return Task.CompletedTask;
    }
}

// Interval is deliberately far outside the harness's 10-second bound, mirroring
// BnaRateJob's hour and HorizonJob's six hours: the only way this job's signal can be
// reached before the bound times out is a first tick that runs before the PeriodicTimer
// is ever awaited.
sealed class SlowCadenceJob : IBackgroundJob
{
    readonly Signal _signal;

    public SlowCadenceJob(Signal signal)
    {
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Install;

    public Task Run(CancellationToken cancellationToken)
    {
        _signal.Record();

        return Task.CompletedTask;
    }
}

sealed class ProbingJob : IBackgroundJob
{
    readonly Signal _signal;
    readonly Seen _seen;
    readonly Scoped _scoped;

    public ProbingJob(Signal signal, Seen seen, Scoped scoped)
    {
        _signal = signal;
        _seen = seen;
        _scoped = scoped;
    }

    public TimeSpan Interval => TimeSpan.FromMilliseconds(20);

    public TenancyScope Tenancy => TenancyScope.Install;

    public Task Run(CancellationToken cancellationToken)
    {
        _seen.Add(_scoped.Id);
        _signal.Record();

        return Task.CompletedTask;
    }
}

sealed class UnreachableJob : IBackgroundJob
{
    readonly Signal _signal;

    public UnreachableJob(Signal signal)
    {
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public Task Run(CancellationToken cancellationToken)
    {
        _signal.Record();

        return Task.CompletedTask;
    }
}

// One of many install-wide jobs a host composes, each touching the store, so a boot runs them
// all together against one pool. Generic so a test can register more of them than a pool holds.
sealed class PoolJob<TSlot> : IBackgroundJob
{
    readonly DbContext _db;
    readonly Signal _signal;

    public PoolJob(DbContext db, Signal signal)
    {
        _db = db;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Install;

    public async Task Run(CancellationToken cancellationToken)
    {
        await _db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);

        _signal.Record();
    }
}

// Holds its pass open until the gate is released, like LockedJob, one of many.
sealed class HeldPoolJob<TSlot> : IBackgroundJob
{
    readonly Gate _gate;
    readonly Signal _signal;

    public HeldPoolJob(Gate gate, Signal signal)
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

public sealed class BackgroundJobRunnerTests
{
    // Twenty distinct jobs, one per slot type.
    static readonly Type[] _slots =
    [
        typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
        typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float),
        typeof(double), typeof(decimal), typeof(char), typeof(string), typeof(object),
        typeof(Guid), typeof(DateTime), typeof(TimeSpan), typeof(DateTimeOffset), typeof(Uri),
    ];

    [Fact]
    public async Task A_job_runs_again_on_its_next_tick()
    {
        var signal = new Signal { Target = 2 };

        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(signal);
            services.AddBackgroundJob<CountingJob>();
        });

        await Harness.Run(provider, signal.Reached);

        Assert.True(signal.Count >= 2, $"the job ran {signal.Count} time(s): the cadence produced no second tick.");
    }

    [Fact]
    public async Task A_job_s_first_execution_happens_promptly_not_after_a_full_interval()
    {
        var signal = new Signal();

        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(signal);
            services.AddBackgroundJob<SlowCadenceJob>();
        });

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(1, signal.Count);
    }

    [Fact]
    public async Task A_job_that_throws_does_not_take_the_runner_with_it()
    {
        var signal = new Signal { Target = 2 };

        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(signal);
            services.AddBackgroundJob<ThrowingJob>();
        });

        await Harness.Run(provider, signal.Reached);

        Assert.True(signal.Count >= 2, "the tick after the failing one never happened: the loop died with the job.");
    }

    [Fact]
    public async Task A_job_that_throws_is_logged_at_error_with_its_exception()
    {
        var signal = new Signal { Target = 2 };
        var logs = new LogRecorder();

        await using var provider = Harness.Build(
            services =>
            {
                services.AddSingleton(signal);
                services.AddBackgroundJob<ThrowingJob>();
            },
            logs);

        await Harness.Run(provider, signal.Reached);

        var error = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Error);

        Assert.Contains(nameof(ThrowingJob), error.Message);
        Assert.Equal("the first tick fails", Assert.IsType<InvalidOperationException>(error.Exception).Message);
    }

    [Fact]
    public async Task Each_tick_resolves_the_job_from_a_scope_of_its_own()
    {
        var signal = new Signal { Target = 2 };
        var seen = new Seen();

        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(signal);
            services.AddSingleton(seen);
            services.AddScoped<Scoped>();
            services.AddBackgroundJob<ProbingJob>();
        });

        await Harness.Run(provider, signal.Reached);

        Assert.True(seen.Ids.Count >= 2, $"only {seen.Ids.Count} run(s) were observed.");
        Assert.Equal(seen.Ids.Count, seen.Ids.Distinct().Count());
    }

    // The lock asks again only of a session the server ended: a database that is not there is
    // the server's answer, so the pass fails once, at Error, and the job never runs.
    [Fact]
    public async Task A_pass_whose_database_does_not_exist_fails_once_at_error()
    {
        using var meters = new Meters();
        var signal = new Signal();
        var logs = new LogRecorder();
        var options = new DbContextOptionsBuilder<StateDbContext>()
            .UseNpgsql(ConnectionStrings.Complete("Host=localhost;Username=postgres;Database=nsail4429_" + Guid.NewGuid().ToString("N")[..12]))
            .Options;

        await using var provider = Harness.Build(
            services =>
            {
                var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa" };

                services.AddSingleton(tenancy);
                services.AddSingleton(new TenantRoster(tenancy));
                services.AddScoped<ResolvedTenancyProvider>();
                services.AddScoped<TenancyProvider>(provider => provider.GetRequiredService<ResolvedTenancyProvider>());
                services.AddScoped<DbContext>(_ => new StateDbContext(options));
                services.AddSingleton(signal);
                services.AddBackgroundJob<UnreachableJob>();
            },
            logs);

        await Harness.Run(provider, logs.Awaits(entry => entry.Level == LogLevel.Error));

        meters.Poll();

        var error = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Error);

        Assert.Equal(PostgresErrorCodes.InvalidCatalogName, Assert.IsType<PostgresException>(error.Exception).SqlState);
        Assert.Equal(1, meters.Passes(nameof(UnreachableJob), BackgroundJobMetrics.Failed));
        Assert.Equal(0, signal.Count);
    }

    // More jobs than the pool holds, all passing at boot: the locks they hold must not take the
    // connections their own work waits for.
    [Fact]
    public async Task More_jobs_than_the_pool_holds_all_pass_at_boot()
    {
        await using var database = await Database.Create("nsail4562_");

        var signal = new Signal { Target = _slots.Length };
        var logs = new LogRecorder();
        var options = new DbContextOptionsBuilder<StateDbContext>().UseNpgsql(database.Capped).Options;

        await using var provider = Harness.Build(
            services =>
            {
                services.AddScoped<DbContext>(_ => new StateDbContext(options));
                services.AddSingleton(signal);

                foreach (var slot in _slots)
                {
                    Register(services, typeof(PoolJob<>).MakeGenericType(slot));
                }
            },
            logs);

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(_slots.Length, signal.Count);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    // Two runners over one capped pool, each with more jobs than it holds: every pass the first
    // holds is yielded by the second, and neither runs out of connections doing it.
    [Fact]
    public async Task Two_runners_over_one_capped_pool_never_run_one_pass_together()
    {
        await using var database = await Database.Create("nsail4562_");

        var gate = new Gate();
        var first = new Signal { Target = _slots.Length };
        var second = new Signal();
        var logs = new LogRecorder();
        var refusals = 0;
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new DbContextOptionsBuilder<StateDbContext>().UseNpgsql(database.Capped).Options;

        ServiceProvider Build(Signal signal, LogRecorder? recorder = null)
        {
            return Harness.Build(
                services =>
                {
                    services.AddScoped<DbContext>(_ => new StateDbContext(options));
                    services.AddSingleton(gate);
                    services.AddSingleton(signal);

                    foreach (var slot in _slots)
                    {
                        Register(services, typeof(HeldPoolJob<>).MakeGenericType(slot));
                    }
                },
                recorder);
        }

        await using var one = Build(first);
        await using var two = Build(second, logs);

        var runnerOne = Harness.Runner(one);
        var runnerTwo = Harness.Runner(two);

        try
        {
            await runnerOne.StartAsync(CancellationToken.None);
            await first.Reached.WaitAsync(TimeSpan.FromSeconds(10));

            await runnerTwo.StartAsync(CancellationToken.None);

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);

            while ((refusals = logs.Entries.Count(entry => entry.Message.Contains("another runner holds its lock", StringComparison.Ordinal))) < _slots.Length
                && DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20));
            }

            Assert.Equal(_slots.Length, refusals);
            Assert.Equal(_slots.Length, first.Count);
            Assert.Equal(0, second.Count);
            Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
        }
        finally
        {
            gate.Open.TrySetResult();

            await runnerOne.StopAsync(CancellationToken.None);
            await runnerTwo.StopAsync(CancellationToken.None);
        }
    }

    static void Register(IServiceCollection services, Type job)
    {
        typeof(Setup).GetMethod(nameof(Setup.AddBackgroundJob))!.MakeGenericMethod(job).Invoke(null, [services]);
    }

    // A throwaway database and a connection string to it whose pool is capped below the jobs.
    sealed class Database : IAsyncDisposable
    {
        readonly string _name;

        Database(string name)
        {
            _name = name;
            Capped = ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={name};Maximum Pool Size=5;Timeout=2");
        }

        public string Capped { get; }

        public static async Task<Database> Create(string prefix)
        {
            var database = new Database(prefix + Guid.NewGuid().ToString("N")[..12]);

            await Harness.Execute("postgres", $"CREATE DATABASE \"{database._name}\"");

            return database;
        }

        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(Capped));

            await Harness.Execute("postgres", $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
        }
    }
}
