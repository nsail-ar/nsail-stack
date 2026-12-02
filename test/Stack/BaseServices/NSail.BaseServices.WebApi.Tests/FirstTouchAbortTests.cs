// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSail.Data;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>A first touch is the tenant's work, whoever's request happened to trigger it: a
/// caller that leaves mid-touch — a reload, a closed tab, a proxy that gives up — leaves the
/// touch to run to its end. Only the host stopping ends it. Through the real pipeline, with a
/// step or a migration held open while the caller goes.</summary>
public sealed class FirstTouchAbortTests
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task ASingleDbFirstTouchWhoseCallerLeavesRunsToItsEnd()
    {
        var logs = new EventTrail();

        await using var host = await TenancyHost.Start(TenancyMode.SingleDb, typeof(GatedSeed), cell: null, logs: logs);

        var gate = GatedSeed.Arm("lyra");

        await Abandon(host, host.Get("/notes", "lyra"), gate.Entered.Task, gate.Release);

        var deadline = DateTime.UtcNow + Patience;

        while ((await Applied(host, "lyra")).Count < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.Equal(["After", "Gate", "Welcome"], await Applied(host, "lyra"));
        Assert.DoesNotContain(RelationalEventId.TransactionError, logs.Events);

        var planted = await Notes(host, "lyra");

        Assert.Equal(["after lyra", "gate lyra", "welcome lyra"], planted);
        Assert.Equal(["After", "Gate", "Welcome"], await Applied(host, "lyra"));
        Assert.Equal(1, gate.Runs);
    }

    [Fact]
    public async Task APerTenantFirstMigrationWhoseCallerLeavesAppliesTheWholeChain()
    {
        await using var host = await TenancyHost.Start(TenancyMode.MultiDb);

        await host.Provision("orion");

        var gate = ChainGate.Arm(host.DatabaseOf("orion"));

        await Abandon(host, host.Get("/where", "orion"), gate.Entered.Task, gate.Release);

        string[] chain = ["20260824000000_Notes", "20260824000001_Journals"];

        var deadline = DateTime.UtcNow + Patience;

        while ((await host.AppliedMigrations("orion")).Count < chain.Length && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.Equal(chain, await host.AppliedMigrations("orion"));

        using var next = await host.Client.SendAsync(host.Get("/where", "orion"));

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(chain, await host.AppliedMigrations("orion"));
    }

    // The one thing that may end a touch midway: a host that is going away does not wait on a
    // tenant's seed, and the step's own transaction is what makes leaving it safe — the next
    // process runs it again.
    [Fact]
    public async Task AHostThatStopsDoesNotWaitOnAFirstTouch()
    {
        await using var host = await TenancyHost.Start(TenancyMode.SingleDb, typeof(GatedSeed), cell: null);

        var gate = GatedSeed.Arm("vega");

        try
        {
            var touch = host.Client.SendAsync(host.Get("/notes", "vega"));

            await gate.Entered.Task.WaitAsync(Patience);

            host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

            Assert.IsNotType<TimeoutException>(await Record.ExceptionAsync(() => touch.WaitAsync(Patience)));
            Assert.DoesNotContain("Gate", await Applied(host, "vega"));
        }
        finally
        {
            gate.Release.TrySetResult();
        }
    }

    // The caller sends, waits until the touch is inside the step it holds, leaves, and only then
    // lets the step go on: what the touch does after that, it does on a request already aborted.
    // The test server hands the abandoned send back only once the pipeline returns, so it is
    // awaited after the release, whatever it ends in.
    static async Task Abandon(TenancyHost host, HttpRequestMessage request, Task entered, TaskCompletionSource release)
    {
        using var caller = new CancellationTokenSource();

        var sent = host.Client.SendAsync(request, caller.Token);

        await entered.WaitAsync(Patience);

        await caller.CancelAsync();

        release.TrySetResult();

        Assert.IsNotType<TimeoutException>(await Record.ExceptionAsync(() => sent.WaitAsync(Patience)));
    }

    static async Task<IReadOnlyList<string>> Applied(TenancyHost host, string tenant)
    {
        await using var scope = host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>().Enter(Tenant.For(tenant));

        return await scope.ServiceProvider.GetRequiredService<DbContext>()
            .Set<AppliedSeedStep>()
            .Select(step => step.Step)
            .OrderBy(step => step)
            .ToListAsync();
    }

    static async Task<IReadOnlyList<string>> Notes(TenancyHost host, string tenant)
    {
        using var response = await host.Client.SendAsync(host.Get("/notes", tenant));

        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<List<string>>())!;
    }
}

/// <summary>Where a test holds a first touch open: it signals once the touch is inside and waits
/// to be let go.</summary>
public sealed class TouchGate
{
    int _runs;

    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Runs
    {
        get { return _runs; }
    }

    internal void Ran()
    {
        Interlocked.Increment(ref _runs);
    }
}

// A seed whose middle step waits for the test — a step as long as Optical's, held open on purpose.
// Keyed by slug, so suites running beside each other never let go of each other's.
public sealed class GatedSeed : ITenantSeed
{
    static readonly ConcurrentDictionary<string, TouchGate> Gates = new(StringComparer.Ordinal);

    public IReadOnlyList<TenantSeedStep> Steps { get; } =
        [new("Welcome", WelcomeSeed.Welcome), new("Gate", Gate), new("After", After)];

    public static TouchGate Arm(string slug)
    {
        return Gates[slug] = new TouchGate();
    }

    static async Task Gate(DbContext db, Tenant tenant, CancellationToken cancellationToken)
    {
        var gate = Gates[tenant.Slug!];

        gate.Ran();

        db.Add(new Note { Id = Guid.NewGuid(), Text = $"gate {tenant.Slug}" });

        gate.Entered.TrySetResult();

        await gate.Release.Task.WaitAsync(cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
    }

    static async Task After(DbContext db, Tenant tenant, CancellationToken cancellationToken)
    {
        db.Add(new Note { Id = Guid.NewGuid(), Text = $"after {tenant.Slug}" });

        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Holds a database's chain open just before its second migration creates its table:
/// the first is committed, the second has begun. Inert for every database not armed.</summary>
public sealed class ChainGate : DbCommandInterceptor
{
    public static readonly ChainGate Instance = new();

    static readonly ConcurrentDictionary<string, TouchGate> Gates = new(StringComparer.Ordinal);

    public static TouchGate Arm(string database)
    {
        return Gates[database] = new TouchGate();
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Connection?.Database is { } database
            && Gates.TryGetValue(database, out var gate)
            && command.CommandText.Contains("CREATE TABLE \"Journals\"", StringComparison.Ordinal))
        {
            gate.Ran();
            gate.Entered.TrySetResult();

            await gate.Release.Task;
        }

        return result;
    }
}

/// <summary>Every event id the install logged, whatever its level.</summary>
sealed class EventTrail : ILoggerProvider
{
    readonly ConcurrentQueue<EventId> _events = new();

    public IReadOnlyList<EventId> Events
    {
        get { return _events.ToList(); }
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new Pen(this);
    }

    public void Dispose()
    {
    }

    sealed class Pen(EventTrail trail) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            trail._events.Enqueue(eventId);
        }
    }
}
