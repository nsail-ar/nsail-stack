// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// A pin's first gate runs every browser suite for hours: two machines that both read its head as
// ungated must not both run it. It holds a fleet-wide lock of its own, as a cut holds its product's.
public sealed class PinLockTests : IDisposable
{
    const int Pr = 6552;
    const string Sha = "49270a98aaaaaaaa";

    readonly string _root = Directory.CreateTempSubdirectory("pin-lock").FullName;
    readonly FleetLocks _locks = new();
    readonly HarnessMetrics _metrics = new();
    readonly List<HarnessLoop> _loops = [];

    public void Dispose()
    {
        _metrics.Dispose();
        Directory.Delete(_root, true);
    }

    static WorkItem Ungated()
    {
        return new WorkItem(WorkKind.Gate, null, Pr, "gate", "pin to 0.1.2411, no gate at this head", Worker: "verify-pr", Suites: true);
    }

    [Fact]
    public void AnUngatedPinsGateIsLockedByItsPrAndAJudgedOnesIsNot()
    {
        Assert.Equal($"pin-{Pr}", HarnessLoop.CutOf(Ungated()));
        Assert.Null(HarnessLoop.CutOf(Ungated() with { Suites = false, Why = "pin to 0.1.2411, green: lands" }));
        Assert.Null(HarnessLoop.CutOf(new WorkItem(WorkKind.Gate, 12, 34, "gate", "no gate at this head", Suites: true)));
    }

    [Fact]
    public async Task OfTwoHarnessesOnOnePinsHeadOnlyTheFirstGatesItAndItsLockGoesWithItsEnd()
    {
        var repo = new Held();
        var (a, aLog) = Loop("box-a", repo);
        var (b, bLog) = Loop("box-b", repo);

        Assert.NotNull(await a.Start(Ungated(), CancellationToken.None));
        await repo.Asked.Task;
        Assert.Equal("box-a", _locks.Held[$"pin-{Pr}"].Machine);

        Assert.Null(await b.Start(Ungated(), CancellationToken.None));
        Assert.Contains(bLog.Written, l => l.Text.Contains($"another harness holds pin-{Pr}", StringComparison.Ordinal));
        Assert.Equal(1, repo.Reads);

        repo.Go.SetResult();
        await Until(() => _locks.Held.IsEmpty);
        Assert.Equal(1, repo.Reads);
        Assert.DoesNotContain(aLog.Written, l => l.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task ARunningPinsGateRenewsItsLock()
    {
        var locks = new JobLimitTests.Locks();
        var running = new RunningJob("job-1", Ungated(), 1, DateTimeOffset.UtcNow, "/w/job-1.log");

        var lost = await HarnessLoop.RenewLocks(locks, [running], "box-a", "aaaa", DateTimeOffset.UtcNow, NullLogger.Instance, CancellationToken.None);

        Assert.Empty(lost);
        Assert.Equal($"pin-{Pr}", Assert.Single(locks.Renewed).Lock);
    }

    (HarnessLoop Loop, DevJobRunTests.Lines Log) Loop(string machine, IRepository repo)
    {
        var root = Path.Combine(_root, machine);
        var options = new HarnessOptions
        {
            Machine = machine,
            WorkRoot = Path.Combine(root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45 } },
        };
        var workspace = new Workspace(Path.Combine(root, "ws"), "https://example.com/acme/app.git", null, 1, "Gru", "gru@example.com");
        var board = new MemoryBoard();
        var jobs = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace }, new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var log = new DevJobRunTests.Lines();
        var loop = new HarnessLoop(null!, board, _locks, workspace,
            new JobHistory(Path.Combine(root, "history")), new JobStats(null), jobs, new BuildLeases(1), null!, Options.Create(options), new Lifetime(), _metrics,
            new WatchState(null), new HarnessState(Path.Combine(root, "state")), new Logger<HarnessLoop>(log));
        _loops.Add(loop);
        return (loop, log);
    }

    static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25);
        Assert.True(done());
    }

    // The pin's PR, whose first read waits for the test: the gate holding it is still running. Once let
    // go it reads closed, so the gate ends there.
    sealed class Held() : DevJobRunTests.FileRepository("unused")
    {
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Reads;

        public override async Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Reads);
            Asked.TrySetResult();
            await Go.Task;
            return new PullRequest(number, "stack: v0.1.2411", false, "stack/v0.1.2411", Sha, false);
        }
    }

    // Named locks as the code host keeps them: one holder each, taken only when free.
    sealed class FleetLocks : IStoryLock
    {
        public ConcurrentDictionary<string, LockHolder> Held { get; } = new();

        public Task<bool> TryAcquire(int story, LockHolder holder, CancellationToken ct = default)
        {
            return Task.FromResult(true);
        }

        public Task<LockHolder?> Holder(int story, CancellationToken ct = default)
        {
            return Task.FromResult<LockHolder?>(null);
        }

        public Task<bool> Release(int story, LockHolder owner, CancellationToken ct = default)
        {
            return Task.FromResult(true);
        }

        public Task<bool> Renew(int story, LockHolder owner, CancellationToken ct = default)
        {
            return Task.FromResult(true);
        }

        public Task<IReadOnlyDictionary<int, LockHolder>> Holders(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyDictionary<int, LockHolder>>(new Dictionary<int, LockHolder>());
        }

        public Task<bool> TryAcquire(string name, LockHolder holder, CancellationToken ct = default)
        {
            return Task.FromResult(Held.TryAdd(name, holder));
        }

        public Task<bool> Release(string name, LockHolder owner, CancellationToken ct = default)
        {
            return Task.FromResult(Held.TryGetValue(name, out var h) && h.Machine == owner.Machine && h.Job == owner.Job && Held.TryRemove(name, out _));
        }

        public Task<bool> Renew(string name, LockHolder owner, CancellationToken ct = default)
        {
            return Task.FromResult(Held.TryGetValue(name, out var h) && h.Machine == owner.Machine);
        }

        public Task<IReadOnlyDictionary<string, LockHolder>> Named(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, LockHolder>>(Held.ToDictionary(p => p.Key, p => p.Value));
        }
    }
}
