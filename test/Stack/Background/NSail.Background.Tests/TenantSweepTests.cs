// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;
using NSail.Data;

namespace NSail.Background.Tests;

// The tenants a job ran under, in the order the sweep took them — a null entry is a pass that
// entered none, which is the whole of what an install without tenants does.
sealed class Swept
{
    readonly List<string?> _slugs = [];

    public IReadOnlyList<string?> Slugs
    {
        get
        {
            lock (_slugs)
            {
                return _slugs.ToList();
            }
        }
    }

    public void Add(string? slug)
    {
        lock (_slugs)
        {
            _slugs.Add(slug);
        }
    }
}

sealed class Cadence
{
    // An hour is far outside the harness's bound, so what these tests observe is one tick and
    // nothing else: a count of passes is only readable while no second tick can add to it.
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);
}

sealed class Fails
{
    public string? Tenant { get; init; }
}

// Reads the tenant off the scope's own provider rather than the ambient one: what the contract
// promises a job is that the scope it was resolved from has the tenant entered.
sealed class SweepingJob : IBackgroundJob
{
    readonly TenancyProvider _tenancy;
    readonly Cadence _cadence;
    readonly Fails _fails;
    readonly Swept _swept;
    readonly Signal _signal;

    public SweepingJob(TenancyProvider tenancy, Cadence cadence, Fails fails, Swept swept, Signal signal)
    {
        _tenancy = tenancy;
        _cadence = cadence;
        _fails = fails;
        _swept = swept;
        _signal = signal;
    }

    public TimeSpan Interval => _cadence.Interval;

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public Task Run(CancellationToken cancellationToken)
    {
        var slug = _tenancy.Current.Slug;

        if (slug is not null && slug == _fails.Tenant)
        {
            throw new InvalidOperationException($"tenant {slug} cannot be swept");
        }

        _swept.Add(slug);
        _signal.Record();

        return Task.CompletedTask;
    }
}

sealed class InstallWideJob : IBackgroundJob
{
    readonly TenancyProvider _tenancy;
    readonly Swept _swept;
    readonly Signal _signal;

    public InstallWideJob(TenancyProvider tenancy, Swept swept, Signal signal)
    {
        _tenancy = tenancy;
        _swept = swept;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Install;

    public Task Run(CancellationToken cancellationToken)
    {
        _swept.Add(_tenancy.Current.Slug);
        _signal.Record();

        return Task.CompletedTask;
    }
}

// The first tenant's pass is in flight when the host goes: it ends once the provider is disposed.
sealed class TornDownJob : IBackgroundJob
{
    readonly TenancyProvider _tenancy;
    readonly Teardown _teardown;
    readonly Swept _swept;
    readonly Signal _signal;

    public TornDownJob(TenancyProvider tenancy, Teardown teardown, Swept swept, Signal signal)
    {
        _tenancy = tenancy;
        _teardown = teardown;
        _swept = swept;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        _swept.Add(_tenancy.Current.Slug);
        _signal.Record();

        await _teardown.Disposing.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
    }
}

// alfa's pass holds its seat until the gate opens or a minute passes; every other tenant's ends
// at once.
sealed class SlowFirstJob : IBackgroundJob
{
    readonly TenancyProvider _tenancy;
    readonly Gate _gate;
    readonly Swept _swept;
    readonly Signal _signal;

    public SlowFirstJob(TenancyProvider tenancy, Gate gate, Swept swept, Signal signal)
    {
        _tenancy = tenancy;
        _gate = gate;
        _swept = swept;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        var slug = _tenancy.Current.Slug;

        if (slug == "alfa")
        {
            await _gate.Open.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);
        }

        _swept.Add(slug);
        _signal.Record();
    }
}

// How many passes of the sweep are inside Run at once, at most.
sealed class Seats
{
    int _now;
    int _most;

    public int Most => Volatile.Read(ref _most);

    public void Take()
    {
        var now = Interlocked.Increment(ref _now);
        int most;

        while (now > (most = Volatile.Read(ref _most)) && Interlocked.CompareExchange(ref _most, now, most) != most)
        {
        }
    }

    public void Leave()
    {
        Interlocked.Decrement(ref _now);
    }
}

sealed class SeatedJob : IBackgroundJob
{
    readonly Seats _seats;
    readonly Signal _signal;

    public SeatedJob(Seats seats, Signal signal)
    {
        _seats = seats;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        _seats.Take();

        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
        finally
        {
            _seats.Leave();
        }

        _signal.Record();
    }
}

/// <summary>What one tick is worth once a job says whose work it is: a pass per tenant on the
/// roster for the job that touches a tenant's rows, one pass for the job that does not, and the
/// same single pass either way on an install that resolves no tenant at all.</summary>
public sealed class TenantSweepTests
{
    [Fact]
    public async Task A_per_tenant_job_runs_once_for_every_tenant_on_the_roster()
    {
        var swept = new Swept();
        var signal = new Signal { Target = 2 };

        await using var provider = Harness.Build(services =>
        {
            Tenants(services, "alfa,beta");
            Job<SweepingJob>(services, swept, signal);
        });

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(["alfa", "beta"], swept.Slugs.Order());
    }

    // The sweep is one job's tick, not one job per tenant: a tenant whose pass throws costs its
    // own pass and the log line that says so, and every tenant after it still runs.
    [Fact]
    public async Task A_tenant_that_fails_does_not_take_the_rest_of_the_sweep_with_it()
    {
        var swept = new Swept();
        var signal = new Signal();
        var logs = new LogRecorder();

        await using var provider = Harness.Build(
            services =>
            {
                Tenants(services, "alfa,beta");
                Job<SweepingJob>(services, swept, signal, new Fails { Tenant = "alfa" });
            },
            logs);

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(["beta"], swept.Slugs);

        var error = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Error);

        Assert.Contains(nameof(SweepingJob), error.Message);
        Assert.Contains("alfa", error.Message);
        Assert.Equal("tenant alfa cannot be swept", Assert.IsType<InvalidOperationException>(error.Exception).Message);
    }

    // A runner that outlives its host has no tenant left to fail for: the passes it did not run
    // are neither logged nor counted as failures, and its loop ends as a stop does.
    [Fact]
    public async Task A_host_disposed_mid_sweep_fails_no_pass_for_the_tenants_after_it()
    {
        using var meters = new Meters();
        var swept = new Swept();
        var signal = new Signal();
        var logs = new LogRecorder();
        var teardown = new Teardown();

        await using var provider = Harness.Build(
            services =>
            {
                Tenants(services, "acme,beta,gamma");
                services.AddSingleton(_ => teardown);

                // One seat, so the tenants after acme are the ones a gone host must not fail.
                Harness.Settings(services, ("Background:SweepParallelism", "1"));
                Job<TornDownJob>(services, swept, signal);
            },
            logs);

        var runner = (BackgroundService)Harness.Runner(provider);

        await runner.StartAsync(CancellationToken.None);

        teardown.Runner = runner.ExecuteTask;

        await signal.Reached.WaitAsync(TimeSpan.FromSeconds(10));

        await provider.DisposeAsync();

        Assert.Equal(["acme"], swept.Slugs);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
        Assert.Equal(0, meters.Passes(nameof(TornDownJob), BackgroundJobMetrics.Failed));
        Assert.Equal(1, meters.Passes(nameof(TornDownJob), BackgroundJobMetrics.Succeeded));
        Assert.True(runner.ExecuteTask!.IsCompletedSuccessfully);
    }

    // The bound's point: a tenant whose pass is slow holds one seat, and the tenants after it on
    // the roster are swept on the others, not after it.
    [Fact]
    public async Task A_slow_tenant_holds_one_seat_and_the_tenants_after_it_are_swept_meanwhile()
    {
        var gate = new Gate();
        var swept = new Swept();
        var signal = new Signal { Target = 3 };

        await using var provider = Harness.Build(services =>
        {
            Tenants(services, "alfa,beta,gamma,delta");
            services.AddSingleton(gate);
            Job<SlowFirstJob>(services, swept, signal);
        });

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(["beta", "delta", "gamma"], swept.Slugs.Order());
    }

    // No tenant always waits last: each tick starts one tenant further along the roster.
    [Fact]
    public async Task Each_tick_starts_one_tenant_further_along_the_roster()
    {
        var swept = new Swept();
        var signal = new Signal { Target = 8 };

        await using var provider = Harness.Build(services =>
        {
            Tenants(services, "alfa,beta,gamma,delta");
            Harness.Settings(services, ("Background:SweepParallelism", "1"));
            Job<SweepingJob>(services, swept, signal, cadence: new Cadence { Interval = TimeSpan.FromMilliseconds(30) });
        });

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(["alfa", "beta", "gamma", "delta", "beta", "gamma", "delta", "alfa"], swept.Slugs.Take(8));
    }

    // The bound is a ceiling the sweep reaches and never passes; one seat is a sweep in turn.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task A_sweep_runs_as_many_tenant_passes_at_once_as_its_setting_and_no_more(int degree)
    {
        var seats = new Seats();
        var signal = new Signal { Target = 6 };

        await using var provider = Harness.Build(services =>
        {
            Tenants(services, "t1,t2,t3,t4,t5,t6");
            Harness.Settings(services, ("Background:SweepParallelism", degree.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            services.AddSingleton(seats);
            services.AddSingleton(signal);
            services.AddBackgroundJob<SeatedJob>();
        });

        await Harness.Run(provider, signal.Reached);

        Assert.Equal(degree, seats.Most);
    }

    // The invariant the contract must not break: an install with no tenants runs exactly what it
    // ran before any job answered this question — one pass, under nobody.
    [Fact]
    public async Task An_install_that_resolves_no_tenant_runs_a_per_tenant_job_once_with_none_entered()
    {
        var swept = new Swept();
        var signal = new Signal();

        await using var provider = Harness.Build(services =>
        {
            services.AddSingleton(new TenancyOptions());
            services.AddScoped<TenancyProvider>();
            Job<SweepingJob>(services, swept, signal);
        });

        await Harness.Run(provider, signal.Reached);

        Assert.Equal([null], swept.Slugs);
    }

    [Fact]
    public async Task An_install_wide_job_runs_once_however_many_tenants_the_install_holds()
    {
        var swept = new Swept();
        var signal = new Signal();

        await using var provider = Harness.Build(services =>
        {
            Tenants(services, "alfa,beta");
            Job<InstallWideJob>(services, swept, signal);
        });

        await Harness.Run(provider, signal.Reached);

        Assert.Equal([null], swept.Slugs);
    }

    // A mode that scopes work to tenants and holds none of them is a standing misconfiguration:
    // every per-tenant job runs for nobody, and nothing else in the log would say so. The
    // companion job's ticks are what make the count meaningful — the loops share a cadence, so
    // by the third of them the sweep has been asked several times and still said it once.
    [Fact]
    public async Task An_empty_roster_is_said_once_at_warning()
    {
        var swept = new Swept();
        var ticks = new Signal { Target = 3 };
        var logs = new LogRecorder();

        await using var provider = Harness.Build(
            services =>
            {
                Tenants(services, roster: null);
                Job<SweepingJob>(services, swept, ticks, cadence: new Cadence { Interval = TimeSpan.FromMilliseconds(20) });
                services.AddBackgroundJob<CountingJob>();
            },
            logs);

        await Harness.Run(provider, ticks.Reached);

        Assert.Empty(swept.Slugs);

        var warning = Assert.Single(logs.Entries, entry => entry.Level >= LogLevel.Warning);

        Assert.Contains(nameof(SweepingJob), warning.Message);
        Assert.Contains("Tenancy:Tenants", warning.Message);
    }

    // Exactly what AddDataAccess registers for the wall that scopes rows: the roster the install
    // declared, and the provider a resolver — here the runner — fills.
    static void Tenants(IServiceCollection services, string? roster)
    {
        var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = roster };

        services.AddSingleton(tenancy);
        services.AddSingleton(new TenantRoster(tenancy));
        services.AddScoped<ResolvedTenancyProvider>();
        services.AddScoped<TenancyProvider>(provider => provider.GetRequiredService<ResolvedTenancyProvider>());
    }

    static void Job<TJob>(IServiceCollection services, Swept swept, Signal signal, Fails? fails = null, Cadence? cadence = null)
        where TJob : class, IBackgroundJob
    {
        services.AddSingleton(swept);
        services.AddSingleton(signal);
        services.AddSingleton(fails ?? new Fails());
        services.AddSingleton(cadence ?? new Cadence());
        services.AddBackgroundJob<TJob>();
    }
}
