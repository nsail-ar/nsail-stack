// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSail.Background;
using NSail.Data;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>Which job types finished a pass over a tenant.</summary>
public sealed class Crowd
{
    readonly ConcurrentDictionary<(Type Job, string Slug), bool> _passed = new();

    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);

    public int Of(string slug)
    {
        return _passed.Keys.Count(pass => pass.Slug == slug);
    }

    public void Add(Type job, string slug)
    {
        _passed[(job, slug)] = true;
    }
}

// One job type per slot: the runner runs one loop per type, so the slots are loops whose first
// passes reach the tenant's catch-up together.
public sealed class CrowdJob<TSlot> : IBackgroundJob
{
    readonly IServiceProvider _services;
    readonly Crowd _crowd;

    public CrowdJob(IServiceProvider services, Crowd crowd)
    {
        _services = services;
        _crowd = crowd;
    }

    public TimeSpan Interval => _crowd.Interval;

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        var slug = _services.GetRequiredService<TenancyProvider>().Current.Slug!;

        await _services.GetRequiredService<DbContext>().Set<Note>().CountAsync(cancellationToken);

        _crowd.Add(typeof(TSlot), slug);
    }
}

#pragma warning disable CA1812
public sealed class C01; public sealed class C02; public sealed class C03; public sealed class C04;
public sealed class C05; public sealed class C06; public sealed class C07; public sealed class C08;
public sealed class C09; public sealed class C10; public sealed class C11; public sealed class C12;
public sealed class C13; public sealed class C14; public sealed class C15; public sealed class C16;
#pragma warning restore CA1812

/// <summary>A tenant's first touch on a process that has not touched it, reached by more callers
/// at once than the host's pool holds: every per-tenant job's first pass after a deploy, or a
/// burst of first requests. The callers wait their turn holding no connection, so the one doing
/// the touch has its own to do it on. The rental timeout is short so a starved pool fails inside
/// the bound.</summary>
public sealed class FirstTouchPoolTests : IAsyncLifetime
{
    const int Jobs = 16;
    const int Rental = 3;

    const string Notes = "20260824000000_Notes";
    const string Journals = "20260824000001_Journals";

    readonly List<TenancyHost> _hosts = [];

    public Task InitializeAsync()
    {
        Assert.True(Jobs > TenancyHost.PoolSize, "the burst has to be wider than the pool.");

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync();
        }
    }

    [Fact]
    public async Task EveryJobsFirstPassOverAPlantedTenantCompletesOnAFreshProcess()
    {
        var host = await Planted();
        var crowd = new Crowd();
        var logs = new CapturedLogs();

        await DeploySingleDb(host, crowd, logs);
        await Until(crowd, logs);

        Assert.Equal(["Reminder", "Welcome"], await Applied(host));
    }

    [Fact]
    public async Task EveryJobsFirstPassOverAMigratedTenantDatabaseCompletesOnAFreshProcess()
    {
        var host = await Behind();
        var crowd = new Crowd();
        var logs = new CapturedLogs();

        await DeployMultiDb(host, crowd, logs);
        await Until(crowd, logs);

        Assert.Equal([Notes, Journals], await host.AppliedMigrations("lumina"));
    }

    [Fact]
    public async Task EveryFirstRequestToOneTenantIsServedOnAFreshProcess()
    {
        var host = await Start(TenancyMode.SingleDb, typeof(WelcomeSeed), cell: null, rental: Rental);

        var responses = await Task.WhenAll(Enumerable.Range(0, Jobs).Select(async _ =>
        {
            using var response = await host.Client.SendAsync(host.Get("/notes", "lumina"));

            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync());
        }));

        Assert.All(responses, response => Assert.True(response.StatusCode == HttpStatusCode.OK, response.Body));
        Assert.Equal(["Welcome"], await Applied(host));
    }

    // Two processes' bursts over one tenant: each process has one caller at the lock, and the
    // lock still lets one of the two run the appended step.
    [Fact]
    public async Task TwoProcessesBurstingOverOnePlantedTenantRunEachStepOnce()
    {
        var host = await Planted();
        var first = (Crowd: new Crowd { Interval = TimeSpan.FromMilliseconds(100) }, Logs: new CapturedLogs());
        var second = (Crowd: new Crowd { Interval = TimeSpan.FromMilliseconds(100) }, Logs: new CapturedLogs());

        await Task.WhenAll(DeploySingleDb(host, first.Crowd, first.Logs), DeploySingleDb(host, second.Crowd, second.Logs));
        await Task.WhenAll(Until(first.Crowd, first.Logs), Until(second.Crowd, second.Logs));

        Assert.Equal(["Reminder", "Welcome"], await Applied(host));

        using var response = await host.Client.SendAsync(host.Get("/notes", "lumina"));

        Assert.Equal(["reminder lumina", "welcome lumina"], await response.Content.ReadFromJsonAsync<List<string>>());
    }

    [Fact]
    public async Task TwoProcessesBurstingOverOneMigratedTenantApplyItsChainOnce()
    {
        var host = await Behind();
        var first = (Crowd: new Crowd { Interval = TimeSpan.FromMilliseconds(100) }, Logs: new CapturedLogs(), Trail: new EventTrail());
        var second = (Crowd: new Crowd { Interval = TimeSpan.FromMilliseconds(100) }, Logs: new CapturedLogs(), Trail: new EventTrail());

        await Task.WhenAll(
            DeployMultiDb(host, first.Crowd, new Both(first.Logs, first.Trail)),
            DeployMultiDb(host, second.Crowd, new Both(second.Logs, second.Trail)));
        await Task.WhenAll(Until(first.Crowd, first.Logs), Until(second.Crowd, second.Logs));

        Assert.Single(first.Trail.Events.Concat(second.Trail.Events), RelationalEventId.MigrationApplying);
        Assert.Equal([Notes, Journals], await host.AppliedMigrations("lumina"));
    }

    // Planted by a request to a process of its own, under the build before the deploy's.
    async Task<TenancyHost> Planted()
    {
        var host = await Start(TenancyMode.SingleDb, typeof(WelcomeSeed), cell: null, tenants: "lumina");

        using var touched = await host.Client.SendAsync(host.Get("/notes", "lumina"));

        touched.EnsureSuccessStatusCode();

        return host;
    }

    // Provisioned and migrated by a request under the build before the deploy's: its chain stops
    // one migration short.
    async Task<TenancyHost> Behind()
    {
        var host = await Start(TenancyMode.MultiDb, seed: null, cell: null);

        await host.Provision("lumina");

        await using var scope = host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>().Enter(Tenant.For("lumina", host.DatabaseOf("lumina")));

        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<TenantDbContext>>().CreateDbContextAsync();

        await db.Database.MigrateAsync(Notes);

        return host;
    }

    Task<TenancyHost> DeploySingleDb(TenancyHost host, Crowd crowd, ILoggerProvider logs)
    {
        return Start(TenancyMode.SingleDb, typeof(ReminderSeed), host.Cell, tenants: "lumina", logs: logs, crowd: crowd, rental: Rental);
    }

    Task<TenancyHost> DeployMultiDb(TenancyHost host, Crowd crowd, ILoggerProvider logs)
    {
        return Start(TenancyMode.MultiDb, seed: null, host.Cell, logs: logs, crowd: crowd, rental: Rental);
    }

    async Task<TenancyHost> Start(
        TenancyMode mode,
        Type? seed,
        string? cell,
        string? tenants = null,
        ILoggerProvider? logs = null,
        Crowd? crowd = null,
        int? rental = null)
    {
        var host = await TenancyHost.Start(
            mode,
            seed,
            cell,
            tenants: tenants,
            logs: logs,
            rental: rental,
            compose: crowd is null ? null : services => Compose(services, crowd));

        lock (_hosts)
        {
            // Disposed newest first, so the host that minted the cell drops it last.
            _hosts.Insert(0, host);
        }

        return host;
    }

    static void Compose(IServiceCollection services, Crowd crowd)
    {
        services.AddSingleton(crowd);
        services.AddBackgroundJob<CrowdJob<C01>>();
        services.AddBackgroundJob<CrowdJob<C02>>();
        services.AddBackgroundJob<CrowdJob<C03>>();
        services.AddBackgroundJob<CrowdJob<C04>>();
        services.AddBackgroundJob<CrowdJob<C05>>();
        services.AddBackgroundJob<CrowdJob<C06>>();
        services.AddBackgroundJob<CrowdJob<C07>>();
        services.AddBackgroundJob<CrowdJob<C08>>();
        services.AddBackgroundJob<CrowdJob<C09>>();
        services.AddBackgroundJob<CrowdJob<C10>>();
        services.AddBackgroundJob<CrowdJob<C11>>();
        services.AddBackgroundJob<CrowdJob<C12>>();
        services.AddBackgroundJob<CrowdJob<C13>>();
        services.AddBackgroundJob<CrowdJob<C14>>();
        services.AddBackgroundJob<CrowdJob<C15>>();
        services.AddBackgroundJob<CrowdJob<C16>>();
    }

    // Until every job type has passed lumina, bounded, with whatever failed asserted first so a
    // starved pool's red names its error.
    static async Task Until(Crowd crowd, CapturedLogs logs)
    {
        var elapsed = Stopwatch.StartNew();

        while (crowd.Of("lumina") < Jobs && elapsed.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        var errors = logs.Entries
            .Where(entry => entry.Level >= LogLevel.Error)
            .Select(entry => $"{entry.Exception?.GetType().Name} over {entry.Exception?.GetBaseException().GetType().Name}: {entry.Exception?.GetBaseException().Message}")
            .ToList();

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        Assert.Equal(Jobs, crowd.Of("lumina"));
    }

    static async Task<IReadOnlyList<string>> Applied(TenancyHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>().Enter(Tenant.For("lumina"));

        return await scope.ServiceProvider.GetRequiredService<DbContext>()
            .Set<AppliedSeedStep>()
            .Select(step => step.Step)
            .OrderBy(step => step)
            .ToListAsync();
    }

    sealed class Both(params ILoggerProvider[] providers) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)
        {
            return new Fan(providers.Select(provider => provider.CreateLogger(categoryName)).ToList());
        }

        public void Dispose()
        {
        }

        sealed class Fan(IReadOnlyList<ILogger> loggers) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return loggers.Any(logger => logger.IsEnabled(logLevel));
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                foreach (var logger in loggers)
                {
                    logger.Log(logLevel, eventId, state, exception, formatter);
                }
            }
        }
    }
}
