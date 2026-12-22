// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Data;

namespace NSail.Background.Tests;

// What reached a tenant, in order: a catch-up and a pass are told apart by their prefix, so one
// list says which came first.
sealed class Reached
{
    readonly List<string> _events = [];

    public IReadOnlyList<string> Events
    {
        get
        {
            lock (_events)
            {
                return _events.ToList();
            }
        }
    }

    public void Add(string what)
    {
        lock (_events)
        {
            _events.Add(what);
        }
    }
}

// Both seams the runner asks, standing in for what AddDataAccess registers: the subject here is
// that the pass asks them and what it does with their failure, and that they apply only to a
// tenant already touched is proved on Postgres (NSail.BaseServices.WebApi.Tests, TenantCatchUpTests).
sealed class RecordingMigrator : TenantMigrator
{
    readonly TenancyProvider _tenancy;
    readonly Reached _reached;
    readonly Fails _fails;

    public RecordingMigrator(TenancyProvider tenancy, Reached reached, Fails fails)
    {
        _tenancy = tenancy;
        _reached = reached;
        _fails = fails;
    }

    public override Task MigrateCurrent(CancellationToken cancellationToken = default)
    {
        throw new InvalidOperationException("a job runs no first touch");
    }

    public override Task CatchUpCurrent(CancellationToken cancellationToken = default)
    {
        var slug = _tenancy.Current.Slug;

        if (slug == _fails.Tenant)
        {
            throw new InvalidOperationException($"tenant {slug} cannot be migrated");
        }

        _reached.Add($"migrate {slug}");

        return Task.CompletedTask;
    }
}

sealed class RecordingBootstrap : TenantBootstrap
{
    readonly TenancyProvider _tenancy;
    readonly Reached _reached;

    public RecordingBootstrap(TenancyProvider tenancy, Reached reached)
    {
        _tenancy = tenancy;
        _reached = reached;
    }

    public override Task TouchCurrent(CancellationToken cancellationToken = default)
    {
        throw new InvalidOperationException("a job runs no first touch");
    }

    public override Task CatchUpCurrent(CancellationToken cancellationToken = default)
    {
        _reached.Add($"seed {_tenancy.Current.Slug}");

        return Task.CompletedTask;
    }
}

sealed class CaughtUpJob : IBackgroundJob
{
    readonly TenancyProvider _tenancy;
    readonly Reached _reached;
    readonly Signal _signal;

    public CaughtUpJob(TenancyProvider tenancy, Reached reached, Signal signal)
    {
        _tenancy = tenancy;
        _reached = reached;
        _signal = signal;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public Task Run(CancellationToken cancellationToken)
    {
        _reached.Add($"run {_tenancy.Current.Slug}");
        _signal.Record();

        return Task.CompletedTask;
    }
}

/// <summary>A per-tenant pass runs on the tenant's chain as the deploy left it: the runner asks
/// the request edge's two touches to catch the tenant up before the job is resolved, and a
/// catch-up that throws costs that tenant's pass and no other.</summary>
public sealed class TenantCatchUpTests
{
    [Fact]
    public async Task The_tenant_is_caught_up_before_its_pass_runs()
    {
        var reached = new Reached();
        var signal = new Signal { Target = 2 };

        await using var provider = Build(reached, signal, new Fails());

        await Harness.Run(provider, signal.Reached);

        // Per tenant: the sweep runs two tenants' passes at once, so only each one's order is its own.
        Assert.Equal(["migrate alfa", "seed alfa", "run alfa"], reached.Events.Where(entry => entry.EndsWith(" alfa", StringComparison.Ordinal)));
        Assert.Equal(["migrate beta", "seed beta", "run beta"], reached.Events.Where(entry => entry.EndsWith(" beta", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_catch_up_that_throws_fails_its_tenants_pass_and_the_sweep_goes_on()
    {
        using var meters = new Meters();
        var reached = new Reached();
        var logs = new LogRecorder();

        await using var provider = Build(reached, new Signal(), new Fails { Tenant = "alfa" }, logs);

        await Harness.Run(provider, meters, nameof(CaughtUpJob), passes: 2);

        Assert.Equal(["migrate beta", "seed beta", "run beta"], reached.Events);
        Assert.Equal(1, meters.Passes(nameof(CaughtUpJob), BackgroundJobMetrics.Failed));
        Assert.Equal(1, meters.Passes(nameof(CaughtUpJob), BackgroundJobMetrics.Succeeded));

        var error = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Error);

        Assert.Contains(nameof(CaughtUpJob), error.Message);
        Assert.Contains("alfa", error.Message);
        Assert.Equal("tenant alfa cannot be migrated", Assert.IsType<InvalidOperationException>(error.Exception).Message);
    }

    static ServiceProvider Build(Reached reached, Signal signal, Fails fails, LogRecorder? logs = null)
    {
        return Harness.Build(
            services =>
            {
                var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "alfa,beta" };

                services.AddSingleton(tenancy);
                services.AddSingleton(new TenantRoster(tenancy));
                services.AddScoped<ResolvedTenancyProvider>();
                services.AddScoped<TenancyProvider>(provider => provider.GetRequiredService<ResolvedTenancyProvider>());
                services.AddScoped<TenantMigrator, RecordingMigrator>();
                services.AddScoped<TenantBootstrap, RecordingBootstrap>();

                services.AddSingleton(reached);
                services.AddSingleton(signal);
                services.AddSingleton(fails);
                services.AddBackgroundJob<CaughtUpJob>();
            },
            logs);
    }
}
