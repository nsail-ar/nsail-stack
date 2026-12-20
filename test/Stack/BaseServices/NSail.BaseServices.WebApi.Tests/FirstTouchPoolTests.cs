// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSail.Background;
using NSail.Data;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>How many passes of the crowd's jobs ran to their end.</summary>
public sealed class Tally
{
    int _passes;

    public int Passes
    {
        get { return Volatile.Read(ref _passes); }
    }

    public void Add()
    {
        Interlocked.Increment(ref _passes);
    }
}

// Marks that make one job type per composed job: the runner keys a job by its type.
public sealed class Zero;

public sealed class Next<T>;

public sealed class CrowdJob<TMark> : IBackgroundJob
{
    readonly DbContext _db;
    readonly Tally _tally;

    public CrowdJob(DbContext db, Tally tally)
    {
        _db = db;
        _tally = tally;
    }

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        await _db.Set<Note>().CountAsync(cancellationToken);

        _tally.Add();
    }
}

// A deploy's appended step that takes its time, so the touches behind it pile up on the lock
// before it is let go, as they do on a server farther away than the slot's.
public sealed class SlowSeed : ITenantSeed
{
    public IReadOnlyList<TenantSeedStep> Steps { get; } =
        [new("Welcome", WelcomeSeed.Welcome), new("Slow", Slow)];

    static async Task Slow(DbContext db, Tenant tenant, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);

        db.Add(new Note { Id = Guid.NewGuid(), Text = $"slow {tenant.Slug}" });

        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>A new process over tenants already planted, with more first touches waiting at once
/// than its capped pool holds connections (<see cref="TenancyHost"/> caps it at 10): a waiter
/// holds no connection, so the touch that holds the lock gets the one its work needs.</summary>
public sealed class FirstTouchPoolTests : IAsyncLifetime
{
    const string Roster = "lumina,vision";
    const int Jobs = 20;

    TenancyHost _host = null!;
    TenancyHost? _deployed;

    public async Task InitializeAsync()
    {
        _host = await TenancyHost.Start(TenancyMode.SingleDb, bootstraps: true, tenants: Roster);

        foreach (var slug in Roster.Split(','))
        {
            using var planted = await _host.Client.SendAsync(_host.Get("/notes", slug));

            planted.EnsureSuccessStatusCode();
        }
    }

    public async Task DisposeAsync()
    {
        if (_deployed is not null)
        {
            await _deployed.DisposeAsync();
        }

        await _host.DisposeAsync();
    }

    [Fact]
    public async Task EveryFirstPassOfACrowdOfJobsSucceeds()
    {
        var tally = new Tally();
        var logs = new CapturedLogs();
        var expected = Jobs * Roster.Split(',').Length;

        _deployed = await TenancyHost.Start(
            TenancyMode.SingleDb,
            typeof(SlowSeed),
            _host.Cell,
            tenants: Roster,
            logs: logs,
            compose: services =>
            {
                services.AddSingleton(tally);

                var mark = typeof(Zero);

                for (var job = 0; job < Jobs; job++)
                {
                    typeof(NSail.Background.Setup).GetMethod(nameof(NSail.Background.Setup.AddBackgroundJob))!
                        .MakeGenericMethod(typeof(CrowdJob<>).MakeGenericType(mark))
                        .Invoke(null, [services]);

                    mark = typeof(Next<>).MakeGenericType(mark);
                }
            });

        var elapsed = Stopwatch.StartNew();

        while (tally.Passes < expected && !logs.Entries.Any(entry => entry.Level == LogLevel.Error) && elapsed.Elapsed < TimeSpan.FromSeconds(60))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        Assert.Empty(logs.Entries.Where(entry => entry.Level == LogLevel.Error).Select(entry => entry.Exception?.ToString()));
        Assert.Equal(expected, tally.Passes);
    }

    [Fact]
    public async Task EveryRequestOfACrowdAtTheFirstTouchCompletes()
    {
        _deployed = await TenancyHost.Start(TenancyMode.SingleDb, typeof(SlowSeed), _host.Cell, tenants: Roster);

        var crowd = Enumerable.Range(0, 30).Select(async _ =>
        {
            using var response = await _deployed.Client.SendAsync(_deployed.Get("/notes", "lumina"));

            return response.StatusCode;
        });

        var answers = await Task.WhenAll(crowd).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.All(answers, status => Assert.Equal(HttpStatusCode.OK, status));
    }
}
