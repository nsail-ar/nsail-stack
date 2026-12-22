// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NSail.Background;
using NSail.Data;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>What each pass of <see cref="KeepingJob"/> saw, per tenant: whether it ran to its
/// end, and the notes the tenant held when it started.</summary>
public sealed class Kept
{
    readonly ConcurrentQueue<(string Slug, bool Ran, IReadOnlyList<string> Notes)> _passes = new();

    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(1);

    public IReadOnlyList<(bool Ran, IReadOnlyList<string> Notes)> Of(string slug)
    {
        return _passes.Where(pass => pass.Slug == slug).Select(pass => (pass.Ran, pass.Notes)).ToList();
    }

    public void Add(string slug, bool ran, IReadOnlyList<string> notes)
    {
        _passes.Enqueue((slug, ran, notes));
    }

    /// <summary>Until <paramref name="slug"/> has had <paramref name="passes"/> passes, bounded:
    /// a delay long enough to "probably" have swept proves nothing about a sweep.</summary>
    public async Task Until(string slug, int passes = 1)
    {
        var elapsed = Stopwatch.StartNew();

        while (Of(slug).Count < passes)
        {
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(20), $"{slug} had {Of(slug).Count} of {passes} passes within 20 seconds.");

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }
}

// What a queue drain or a scheduled send does to a tenant, in one row: it reads what the tenant
// holds and writes into the table release N's chain adds. A pass on the schema before it fails
// on the write, as a drained command's handler does.
public sealed class KeepingJob : IBackgroundJob
{
    readonly IServiceProvider _services;
    readonly Kept _kept;

    public KeepingJob(IServiceProvider services, Kept kept)
    {
        _services = services;
        _kept = kept;
    }

    public TimeSpan Interval => _kept.Interval;

    public TenancyScope Tenancy => TenancyScope.Tenant;

    public async Task Run(CancellationToken cancellationToken)
    {
        var slug = _services.GetRequiredService<TenancyProvider>().Current.Slug!;
        IReadOnlyList<string> notes = [];

        try
        {
            var db = _services.GetRequiredService<DbContext>();

            notes = await db.Set<Note>().Select(note => note.Text).OrderBy(text => text).ToListAsync(cancellationToken);

            db.Add(new Journal { Id = Guid.NewGuid(), Text = $"kept {slug}" });

            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            _kept.Add(slug, ran: false, notes);

            throw;
        }

        _kept.Add(slug, ran: true, notes);
    }
}

/// <summary>A deploy under <c>MultiDb</c>: the cell's new process runs its jobs on every tenant at
/// once, and a tenant a request already migrated is brought up to the new chain before its pass,
/// while one no request ever reached is provisioned by nobody. The deploy is the second host over
/// the same cell, as <see cref="TenancyHost.Redeploy"/> has it.</summary>
public sealed class TenantCatchUpTests : IAsyncLifetime
{
    const string Notes = "20260824000000_Notes";
    const string Journals = "20260824000001_Journals";

    readonly List<TenancyHost> _deployed = [];

    TenancyHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await TenancyHost.Start(TenancyMode.MultiDb);
    }

    public async Task DisposeAsync()
    {
        foreach (var deployed in _deployed)
        {
            await deployed.DisposeAsync();
        }

        await _host.DisposeAsync();
    }

    [Fact]
    public async Task ATenantOneMigrationBehindIsBroughtUpBeforeItsPass()
    {
        await Behind("lumina");

        var kept = new Kept();

        await Deploy(kept);
        await kept.Until("lumina");

        Assert.Equal([true], kept.Of("lumina").Select(pass => pass.Ran));
        Assert.Equal([Notes, Journals], await _host.AppliedMigrations("lumina"));
    }

    // The catch-up's lock is a session of its own on the tenant's database: it rides the pass's
    // pool, so the deploy's first sweep leaves that database no idle session either.
    [Fact]
    public async Task ACatchUpLeavesNoIdleConnectionOnTheTenantsDatabase()
    {
        await Behind("lumina");

        // What the old build's touch left in its own pool is not the deploy's.
        NpgsqlConnection.ClearAllPools();

        var kept = new Kept();

        await Deploy(kept);
        await kept.Until("lumina");

        Assert.Equal(0L, await Sessions(_host.DatabaseOf("lumina")));
        Assert.Equal([Notes, Journals], await _host.AppliedMigrations("lumina"));
    }

    // A database with no schema fails before the job is resolved — the suspension read is the
    // first thing a pass asks of it — and the touched tenant after it in the sweep is the proof
    // its turn came.
    [Fact]
    public async Task ADatabaseNoRequestMigratedFailsItsPassAndGetsNoChain()
    {
        await _host.Provision("aurora");
        await Behind("lumina");

        var kept = new Kept();
        var logs = new CapturedLogs();

        await Deploy(kept, logs);
        await kept.Until("lumina");

        Assert.Empty(kept.Of("aurora"));
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Error && entry.Exception is PostgresException { SqlState: PostgresErrorCodes.UndefinedTable });
        Assert.Empty(await _host.AppliedMigrations("aurora"));
    }

    // Every pass after the first finds the tenant in the memo: the chain is read and applied
    // once in this process, whatever the cadence.
    [Fact]
    public async Task LaterPassesInOneProcessDoNotApplyTheChainAgain()
    {
        await Behind("lumina");

        var kept = new Kept { Interval = TimeSpan.FromMilliseconds(100) };
        var trail = new EventTrail();

        await Deploy(kept, trail);
        await kept.Until("lumina", passes: 3);

        Assert.All(kept.Of("lumina"), pass => Assert.True(pass.Ran));
        Assert.Single(trail.Events, RelationalEventId.MigrationApplying);
        Assert.Equal([Notes, Journals], await _host.AppliedMigrations("lumina"));
    }

    // Two replicas of the deploy pass the same tenant at once: one applies the chain, the other
    // waits on the tenant database's own lock and finds it applied. The job's own lock makes the
    // replica that overlaps skip its pass, so the cadence is short enough for each to run one.
    [Fact]
    public async Task TwoProcessesPassingOneTenantApplyItsChainOnce()
    {
        await Behind("lumina");

        var first = (Kept: new Kept { Interval = TimeSpan.FromMilliseconds(100) }, Trail: new EventTrail());
        var second = (Kept: new Kept { Interval = TimeSpan.FromMilliseconds(100) }, Trail: new EventTrail());

        await Task.WhenAll(Deploy(first.Kept, first.Trail), Deploy(second.Kept, second.Trail));
        await Task.WhenAll(first.Kept.Until("lumina"), second.Kept.Until("lumina"));

        Assert.All(first.Kept.Of("lumina").Concat(second.Kept.Of("lumina")), pass => Assert.True(pass.Ran));
        Assert.Single(first.Trail.Events.Concat(second.Trail.Events), RelationalEventId.MigrationApplying);
        Assert.Equal([Notes, Journals], await _host.AppliedMigrations("lumina"));
    }

    // The sweep takes the databases in name order, so the active tenant's pass is the proof that
    // the suspended one's turn has come and gone.
    [Fact]
    public async Task ASuspendedTenantIsNeitherPassedNorBroughtUp()
    {
        await Behind("lumina", suspended: true);
        await Behind("vision");

        var kept = new Kept();

        await Deploy(kept);
        await kept.Until("vision");

        Assert.Empty(kept.Of("lumina"));
        Assert.Equal([Notes], await _host.AppliedMigrations("lumina"));
    }

    // Provisioned and touched by a request under the build before this one: its chain stops one
    // migration short of the deploy's.
    async Task Behind(string slug, bool suspended = false)
    {
        await _host.Provision(slug);

        await using var scope = _host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>().Enter(Tenant.For(slug, _host.DatabaseOf(slug)));

        var contexts = scope.ServiceProvider.GetRequiredService<IDbContextFactory<TenantDbContext>>();

        await using var db = await contexts.CreateDbContextAsync();

        await db.Database.MigrateAsync(Notes);

        if (suspended)
        {
            var key = scope.ServiceProvider.GetRequiredService<TenancyProvider>().RowKey!.Value;

            db.Add(new TenantState { TenantId = key, Status = TenantState.Suspended });

            await db.SaveChangesAsync();
        }
    }

    // The sessions the server lists on the database, once the pass's release has had its moment;
    // a pooled one never leaves.
    static async Task<long> Sessions(string database)
    {
        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using var count = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = @database", admin);

        count.Parameters.AddWithValue("database", database);

        var sessions = 0L;

        for (var wait = Stopwatch.StartNew(); wait.Elapsed < TimeSpan.FromSeconds(3); await Task.Delay(TimeSpan.FromMilliseconds(50)))
        {
            sessions = (long)(await count.ExecuteScalarAsync())!;

            if (sessions == 0)
            {
                break;
            }
        }

        return sessions;
    }

    async Task Deploy(Kept kept, ILoggerProvider? logs = null)
    {
        var deployed = await TenancyHost.Start(
            TenancyMode.MultiDb,
            seed: null,
            _host.Cell,
            logs: logs,
            compose: services =>
            {
                services.AddSingleton(kept);
                services.AddBackgroundJob<KeepingJob>();
            });

        lock (_deployed)
        {
            _deployed.Add(deployed);
        }
    }
}

/// <summary>The same deploy under <c>SingleDb</c>, where the chain a tenant is behind on is its
/// seed: a slug already planted runs the step the deploy appended before its pass, and a slug no
/// request ever touched is planted by nobody — its first touch reads the request that births
/// it.</summary>
public sealed class SingleDbCatchUpTests : IAsyncLifetime
{
    const string Roster = "lumina,vision";

    TenancyHost _host = null!;
    TenancyHost? _deployed;

    public async Task InitializeAsync()
    {
        _host = await TenancyHost.Start(TenancyMode.SingleDb, bootstraps: true, tenants: Roster);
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
    public async Task APlantedTenantRunsTheAppendedStepBeforeItsPass()
    {
        using (var touched = await _host.Client.SendAsync(_host.Get("/notes", "lumina")))
        {
            touched.EnsureSuccessStatusCode();
        }

        var kept = await Deploy();

        await kept.Until("lumina");

        var pass = Assert.Single(kept.Of("lumina"));

        Assert.True(pass.Ran);
        Assert.Equal(["reminder lumina", "welcome lumina"], pass.Notes);
        Assert.Equal(["Reminder", "Welcome"], await Applied("lumina"));
    }

    [Fact]
    public async Task ASlugNoRequestTouchedIsPlantedByNobody()
    {
        var kept = await Deploy();

        await kept.Until("vision");

        Assert.Empty(Assert.Single(kept.Of("vision")).Notes);
        Assert.Empty(await Applied("vision"));
    }

    async Task<Kept> Deploy()
    {
        var kept = new Kept();

        _deployed = await TenancyHost.Start(
            TenancyMode.SingleDb,
            typeof(ReminderSeed),
            _host.Cell,
            tenants: Roster,
            compose: services =>
            {
                services.AddSingleton(kept);
                services.AddBackgroundJob<KeepingJob>();
            });

        return kept;
    }

    async Task<IReadOnlyList<string>> Applied(string tenant)
    {
        await using var scope = _host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>().Enter(Tenant.For(tenant));

        return await scope.ServiceProvider.GetRequiredService<DbContext>()
            .Set<AppliedSeedStep>()
            .Select(step => step.Step)
            .OrderBy(step => step)
            .ToListAsync();
    }
}
