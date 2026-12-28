// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// A lit andon that stood still says so on its red story, where a person looks: once, not while the
// product's cut runs on the code host, and never while its red is in someone's hands.
public sealed class AndonStillTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("andon-still").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    static readonly DateTimeOffset At = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    static readonly IReadOnlySet<string> Nowhere = new HashSet<string>();
    static readonly Plan Lit = new([], [], []) { Andon = [new Andon("Shop", 1, null, "the cut: the fix of #1 merged")] };

    // A harness that releases Shop, whose red story is #1.
    (HarnessLoop, MemoryBoard, HarnessOptions) Rig()
    {
        var o = new HarnessOptions { Machine = "box", Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        o.Workers["release-shop"] = new WorkerOptions
        {
            Type = "Release",
            Enabled = true,
            Product = "Shop",
            Workflow = "release-shop.yml",
            Paths = "shop.paths",
            When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 2 * * *" } },
        };
        var board = new MemoryBoard();
        board.Add(1, title: "Regression red on main (Shop)", stage: Stages.Merged);
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/app",
            ["Login"] = _ => Task.FromResult("harness"),
        });
        var repos = new RepositorySet([(repo, o.Repositories[0])]);
        var leases = new BuildLeases(1);
        var jobs = new JobContext(board, repos, new Dictionary<string, Workspace>(), new NoAgent(), o, [], NullLoggerFactory.Instance, leases);
        var loop = new HarnessLoop(new SnapshotReader(board, repos, null!, o), board, null!, null!, new JobHistory(Path.Combine(_root, "history")),
            new JobStats(null), jobs, leases, null!, Options.Create(o), null!, new HarnessMetrics(), new WatchState(null), new HarnessState(Path.Combine(_root, "state")),
            NullLogger<HarnessLoop>.Instance);
        return (loop, board, o);
    }

    [Fact]
    public async Task AStandingAndonIsSaidOnceOnItsStoryAndNotWhileItsCutRuns()
    {
        var (loop, board, o) = Rig();
        var plan = Lit;
        var idle = new Fixture().Build();
        var cutting = idle with { Flight = Flight.Empty with { ReleaseWorkflows = new HashSet<string> { "release-shop.yml" } } };

        await loop.SayStill(plan, cutting, o, CancellationToken.None);
        Assert.Empty(board.Cards[1].Comments);

        await loop.SayStill(plan, idle, o, CancellationToken.None);
        await loop.SayStill(plan, idle, o, CancellationToken.None);

        var said = Assert.Single(board.Cards[1].Comments);
        Assert.Contains("it waits for the cut: the fix of #1 merged", said.Body);
        Assert.Contains("The line runs behind it", said.Body);
        Assert.EndsWith(Markers.AndonStill, said.Body);
    }

    [Fact]
    public void TheMachineRunningTheProductsReleaseJobReadsNoStandStill()
    {
        var (loop, _, _) = Rig();
        var cut = new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.DaysCut, "release-shop.yml", Worker: "release-shop", ProductName: "Shop");
        var idle = new Fixture().Build();

        Assert.Empty(loop.NoteStill(Lit, idle, [cut], Nowhere, At));
        Assert.Empty(loop.NoteStill(Lit, idle, [cut], Nowhere, At + HarnessLoop.AndonStill));
        Assert.Null(loop.AndonStillSince);
    }

    [Fact]
    public void AnotherMachineReadsNoStandStillWhileTheRedsLockIsHeld()
    {
        var (loop, _, _) = Rig();
        var held = new Fixture().HeldBy(1, "other").Build();

        Assert.Empty(loop.NoteStill(Lit, held, [], Nowhere, At));
        Assert.Empty(loop.NoteStill(Lit, held, [], Nowhere, At + HarnessLoop.AndonStill));
        Assert.Null(loop.AndonStillSince);
    }

    [Fact]
    public void AnotherMachineReadsNoStandStillWhileAReleaseJobOfTheProductHoldsItsCutOnTheFleet()
    {
        var (loop, _, o) = Rig();
        var workers = Workers.Worker.Compile(o);
        var none = new Dictionary<string, IReadOnlyList<StatusMark>>();
        StatusMark Claim(bool letGo, int minutesAgo)
        {
            return new("abcdef1234567890", Markers.HeldContext("shop"), letGo, At.AddMinutes(-minutesAgo));
        }
        var idle = new Fixture().Build();

        var cutting = HarnessLoop.Cutting(workers, [Claim(false, 5)], none, At);

        Assert.Equal(["shop"], cutting);
        Assert.Empty(HarnessLoop.Cutting(workers, [Claim(false, 20), Claim(true, 5)], none, At));
        Assert.Empty(HarnessLoop.Cutting(workers, [Claim(false, 40)], none, At));
        Assert.Empty(loop.NoteStill(Lit, idle, [], cutting, At));
        Assert.Empty(loop.NoteStill(Lit, idle, [], cutting, At + HarnessLoop.AndonStill));
        Assert.Null(loop.AndonStillSince);
    }

    [Fact]
    public async Task WithTheLockGoneAndNothingPlannedTheStandStillIsSaidOnceAfterItsWait()
    {
        var (loop, board, o) = Rig();
        var held = new Fixture().HeldBy(1, "other").Build();
        var free = new Fixture().Build();
        var gone = At.AddMinutes(30);

        Assert.Empty(loop.NoteStill(Lit, held, [], Nowhere, At));
        Assert.Empty(loop.NoteStill(Lit, free, [], Nowhere, gone));
        Assert.Equal(gone, loop.AndonStillSince);
        var stood = loop.NoteStill(Lit, free, [], Nowhere, gone + HarnessLoop.AndonStill);
        await loop.SayStill(Lit with { Andon = stood }, free, o, CancellationToken.None);

        Assert.Equal(1, Assert.Single(stood).Story);
        Assert.Empty(loop.NoteStill(Lit, free, [], Nowhere, gone.AddHours(1)));
        Assert.Contains("nothing of it running since 12:30 UTC: it waits for the cut", Assert.Single(board.Cards[1].Comments).Body);
    }

    [Fact]
    public async Task OfTwoAndonsTheStandStillIsSaidOnlyOnTheOneNobodyWorks()
    {
        var (loop, board, o) = Rig();
        board.Add(2, title: "Regression red on main (Books)", stage: Stages.Ready);
        var plan = Lit with { Andon = [.. Lit.Andon, new Andon("Books", 2, null, "a hand: #2 wears `hand`")] };
        var read = new Fixture().HeldBy(1, "other").Build();

        Assert.Empty(loop.NoteStill(plan, read, [], Nowhere, At));
        var stood = loop.NoteStill(plan, read, [], Nowhere, At + HarnessLoop.AndonStill);
        await loop.SayStill(plan with { Andon = stood }, read, o, CancellationToken.None);

        Assert.Equal(2, Assert.Single(stood).Story);
        Assert.Equal(At, loop.AndonStillSince);
        Assert.Equal([new StandingAndon("Books", 2, At)], loop.AndonsStill);
        Assert.Equal("other", loop.AndonHands[1].Machine);
        Assert.Empty(board.Cards[1].Comments);
        Assert.Contains("The release andon (Books)", Assert.Single(board.Cards[2].Comments).Body);
    }

    [Fact]
    public void AnAndonItsHandsLeaveStandsStillSinceThenWhileAnotherAlreadySaidStandsOn()
    {
        var (loop, _, _) = Rig();
        var plan = Lit with { Andon = [.. Lit.Andon, new Andon("Books", 2, null, "a hand: #2 wears `hand`")] };
        var held = new Fixture().HeldBy(1, "other").Build();
        var free = new Fixture().Build();
        var left = At.AddHours(1);

        loop.NoteStill(plan, held, [], Nowhere, At);
        loop.NoteStill(plan, held, [], Nowhere, At + HarnessLoop.AndonStill);

        Assert.Empty(loop.NoteStill(plan, free, [], Nowhere, left));
        Assert.Equal(1, Assert.Single(loop.NoteStill(plan, free, [], Nowhere, left + HarnessLoop.AndonStill)).Story);
        Assert.Equal(At, loop.AndonStillSince);
    }
}
