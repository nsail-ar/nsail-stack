// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A head is judged once, whichever harness gates it: a gate that finds a verdict at its head when it
// starts stands down, and one whose run ends after another harness judged the head drops its word.
public class GateOnceTests
{
    const int Pr = 4324;
    const string Sha = "78369e06aaaaaaaa";
    const string Main = "42055080bbbbbbbb";

    static readonly ShellResult TimedOut = new(-1, "Build succeeded.\n", TimedOut: true);

    // The PR's one thread, shared by every harness that reads it, and the statuses set on its head.
    sealed class OneThread() : DevJobRunTests.FileRepository("unused")
    {
        public List<(string Sha, string State)> Statuses { get; } = [];

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, "story", true, "story/nsail-4237", Sha, false));
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Said.Where(s => s.Pr == pr).Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "harness"))]);
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, state));
            return Task.CompletedTask;
        }
    }

    // One harness's gate job on the shared thread. Its machine has no workspace: a job that builds throws.
    static (GateJob Job, DevJobRunTests.Lines Log) Gate(OneThread repo, string machine, string title = "a story", MemoryBoard? board = null)
    {
        var (ctx, log) = Context(repo, machine, title, board);
        return (new GateJob(new WorkItem(WorkKind.Gate, 4237, Pr, "gate", "no gate at this head", Worker: "verify-pr"), ctx), log);
    }

    static (JobContext Ctx, DevJobRunTests.Lines Log) Context(OneThread repo, string machine, string title = "a story", MemoryBoard? board = null)
    {
        var options = new HarnessOptions
        {
            Machine = machine,
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45 } },
        };
        var log = new DevJobRunTests.Lines();
        board ??= new MemoryBoard();
        board.Add(4237, title, stage: "In Progress");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace>(),
            new NoAgent(), options, [], log, new BuildLeases(1))
        {
            Pressure = new FixedPressure(null),
        };
        return (ctx, log);
    }

    // A main no process of this test run has gated: its red is known only from what a gate wrote.
    static string UngatedMain()
    {
        return Guid.NewGuid().ToString("N")[..16];
    }

    // The open red-main story as main's gate on another harness left it: its report carries main's red at `main`.
    static MemoryBoard RedOnTheBoard(string main, string author = "harness", params string[] failed)
    {
        var board = new MemoryBoard();
        var card = board.Add(9001, "CI red on main: NSail.A.T.One", stage: Stages.Ready);
        card.Author = author;
        card.Comments.Add(new Board.StoryComment(DateTimeOffset.UtcNow, $"`main`'s gate went red\n{Markers.MainRed(main, failed.ToHashSet())}\n\n— harness", author));
        return board;
    }

    // Main's red is read off the red-main story by a gate on a box that did not gate main, or that restarted
    // since: a PR red only with those failures waits, with a pending status and no round.
    [Fact]
    public async Task ARedOnlyWhereMainIsRedWaitsOnABoxThatDidNotGateMain()
    {
        var main = UngatedMain();
        var red = new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false);
        var repo = new OneThread();
        var (job, log) = Gate(repo, "emma-i9", board: RedOnTheBoard(main, failed: ["Failed NSail.A.T.One", "Failed NSail.A.T.Two"]));

        var outcome = await job.Judge(Pr, Sha, main, "/w/slots/slot-1", red, log, CancellationToken.None);

        Assert.True(outcome.Idle);
        Assert.False(outcome.Failed);
        var said = Assert.Single(repo.Said).Body;
        Assert.Contains(Markers.GateWaits(Sha, main), said);
        Assert.Contains(HarnessTexts.Fill(new HarnessTexts().GateWaits, ("main", main[..8])), said);
        Assert.Equal((Sha, "pending"), Assert.Single(repo.Statuses));
        Assert.Equal(CiState.Pending, Markers.GateAt([said], Sha, main));
        Assert.Null(Markers.GateAt([said], Sha, UngatedMain()));
        Assert.Null(Markers.VerdictAt([said], Sha));
    }

    // A failure main's gate did not find at that main is the PR's own: red, with what failed and the main
    // it merged for the round's end to read; so is a red read off a report nobody of the fleet wrote.
    [Fact]
    public async Task ARedWithAFailureMainsReportDoesNotNameIsTheRounds()
    {
        var main = UngatedMain();
        var red = new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n  Failed NSail.A.T.Mine [3 ms]\n", TimedOut: false);
        var repo = new OneThread();
        var (job, log) = Gate(repo, "emma-i9", board: RedOnTheBoard(main, failed: ["Failed NSail.A.T.One"]));

        var outcome = await job.Judge(Pr, Sha, main, "/w/slots/slot-1", red, log, CancellationToken.None);

        Assert.True(outcome.Failed);
        var said = Assert.Single(repo.Said).Body;
        Assert.Contains(Markers.Gate(false, Sha), said);
        var failed = Markers.FailedAt([said], Sha);
        Assert.Equal(main, failed?.Main);
        Assert.Equal(["Failed NSail.A.T.Mine", "Failed NSail.A.T.One"], failed!.Value.Failed.Order());
        Assert.Equal((Sha, "failure"), Assert.Single(repo.Statuses));

        var unsigned = UngatedMain();
        var (other, otherLog) = Gate(new OneThread(), "emma-i9", board: RedOnTheBoard(unsigned, author: "someone", failed: ["Failed NSail.A.T.One"]));
        var judged = await other.Judge(Pr, Sha, unsigned, "/w/slots/slot-1", new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false), otherLog, CancellationToken.None);

        Assert.True(judged.Failed);
    }

    // What main's gate reports on the red-main story is what a gate on another box reads back.
    [Fact]
    public async Task MainsReportIsTheRedEveryHarnessReads()
    {
        var main = UngatedMain() + "cccccccccccccccccccccccc";
        var board = new MemoryBoard();
        var (ctx, _) = Context(new OneThread(), "dev1", board: board);
        var found = GateJob.FailureSet("  Failed NSail.A.T.One [57 ms]\n/w/slots/slot-2/A.cs(1,1): error CS0001: x\n", "/w/slots/slot-2");
        await new MainGateJob(new WorkItem(WorkKind.Main, null, null, "main", "main moved", Sha: main), ctx)
            .ReportRed(main, "/w/slots/slot-2", null, "red", "  Failed NSail.A.T.One", found, "gate.log", CancellationToken.None);

        var (elsewhere, _) = Context(new OneThread(), "emma-i9", board: board);
        var read = await MainGateJob.RedAt(elsewhere, main, CancellationToken.None);

        Assert.Equal(found.Order(), read!.Order());
        Assert.Null(await MainGateJob.RedAt(elsewhere, UngatedMain(), CancellationToken.None));
    }

    static Task<JobOutcome> Judge(GateJob job, ShellResult result, DevJobRunTests.Lines log)
    {
        return job.Judge(Pr, Sha, Main, "/w/slots/slot-1", result, log, CancellationToken.None);
    }

    // A red that is all main's own waits for main to move — but main moves by its red story's PR: that
    // one's red is its round, or it would wait for itself while main holds a red it does not carry yet.
    [Fact]
    public async Task ARedOnlyWhereMainIsRedWaitsUnlessThePrIsTheFixOfThatRed()
    {
        const string main = "5ad5ad5ad5ad5ad5";
        var red = new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false);
        MainGateJob.FoundRed(main, GateJob.FailureSet(red.Output, "/w/slots/slot-1"));

        var other = new OneThread();
        var (waits, waitsLog) = Gate(other, "box-b");
        var waited = await waits.Judge(Pr, Sha, main, "/w/slots/slot-1", red, waitsLog, CancellationToken.None);

        Assert.True(waited.Idle);
        Assert.Contains(Markers.GateWaits(Sha, main), Assert.Single(other.Said).Body);
        Assert.Equal((Sha, "pending"), Assert.Single(other.Statuses));

        var fix = new OneThread();
        var (own, ownLog) = Gate(fix, "box-b", "CI red on main: NSail.A.T.Two");
        var judged = await own.Judge(Pr, Sha, main, "/w/slots/slot-1", red, ownLog, CancellationToken.None);

        Assert.True(judged.Failed);
        Assert.Contains(Markers.Gate(false, Sha), Assert.Single(fix.Said).Body);
        Assert.Equal((Sha, "failure"), Assert.Single(fix.Statuses));

        var shared = UngatedMain();
        var read = new OneThread();
        var (fromBoard, boardLog) = Gate(read, "box-c", "CI red on main: NSail.A.T.Two", RedOnTheBoard(shared, failed: ["Failed NSail.A.T.One"]));
        var redOnBoard = await fromBoard.Judge(Pr, Sha, shared, "/w/slots/slot-1", red, boardLog, CancellationToken.None);

        Assert.True(redOnBoard.Failed);
        Assert.Contains(Markers.Gate(false, Sha), Assert.Single(read.Said).Body);
    }

    [Fact]
    public async Task AGateThatFindsAVerdictAtItsHeadBuildsNothingAndSaysNothing()
    {
        foreach (var green in new[] { true, false })
        {
            var repo = new OneThread();
            await repo.Comment(Pr, $"**Gate** at `78369e06`\n{Markers.Gate(green, Sha)}");
            var (job, _) = Gate(repo, "box-b");

            var outcome = await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

            Assert.True(outcome.Idle);
            Assert.Empty(JobEvents.Fired(outcome));
            Assert.Single(repo.Said);
            Assert.Empty(repo.Statuses);
        }
    }

    // A hand's stop cancels the job's token: the failure that follows is the stop's, not the head's, so no
    // verdict, no comment and no status are written at it — where the same failure on a live token says so.
    [Fact]
    public async Task AGateStoppedByAHandWritesNothingAtItsHead()
    {
        var live = new OneThread();
        var (broken, _) = Gate(live, "box-b");
        await Assert.ThrowsAnyAsync<Exception>(() => broken.Run(1, Path.GetTempFileName(), CancellationToken.None));
        Assert.Single(live.Said);

        var repo = new OneThread();
        var (job, _) = Gate(repo, "box-b");
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => job.Run(1, Path.GetTempFileName(), stopped.Token));

        Assert.Empty(repo.Said);
        Assert.Empty(repo.Statuses);
    }

    // Two boxes planned the same head before either judged it: the one that starts after the other's
    // green stands down; the one already building when the green lands drops its run out of time.
    [Fact]
    public async Task OfTwoHarnessesOnOneHeadOnlyTheFirstVerdictIsWritten()
    {
        var repo = new OneThread();
        var (first, firstLog) = Gate(repo, "emma-i9");
        var (late, _) = Gate(repo, "box-b");
        var (building, buildingLog) = Gate(repo, "box-c");

        var judged = await Judge(first, new ShellResult(0, "Build succeeded.\n", TimedOut: false), firstLog);
        var stood = await late.Run(1, Path.GetTempFileName(), CancellationToken.None);
        var dropped = await Judge(building, TimedOut, buildingLog);

        Assert.Equal("green", judged.Summary);
        Assert.True(stood.Idle);
        Assert.True(dropped.Idle);
        Assert.Single(repo.Said);
        Assert.Equal([(Sha, "success")], repo.Statuses);
        Assert.Equal(CiState.Green, Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
    }

    // nsail PR #4324: green at 78369e06, then another box's 45-minute time-out at the same head.
    [Fact]
    public async Task ARunOutOfTimeAtAGreenHeadIsDroppedAndCallsNoHand()
    {
        var repo = new OneThread();
        await repo.Comment(Pr, $"**Gate** green at `78369e06`\n{Markers.Gate(true, Sha)}");
        var (job, log) = Gate(repo, "box-b");

        var outcome = await Judge(job, TimedOut, log);

        Assert.Single(repo.Said);
        Assert.Empty(repo.Statuses);
        Assert.True(outcome.Idle);
        Assert.Null(outcome.Event);
        Assert.Empty(JobEvents.Actions(WorkerTypes.All["Verify"].Defaults, outcome));
        Assert.Equal(CiState.Green, Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Contains(log.Written, l => l.Text.Contains("a run out of time at 78369e06 dropped", StringComparison.Ordinal));
    }

    // Every verdict the job writes reads the thread first: a red run at a head another harness judged says nothing.
    [Fact]
    public async Task ARedRunAtAHeadAnotherHarnessJudgedIsDropped()
    {
        foreach (var green in new[] { true, false })
        {
            var repo = new OneThread();
            await repo.Comment(Pr, $"**Gate** at `78369e06`\n{Markers.Gate(green, Sha)}");
            var (job, log) = Gate(repo, "box-c");

            var outcome = await Judge(job, new ShellResult(1, "  Failed NSail.C.Tests.T.One [12 ms]\n", TimedOut: false), log);

            Assert.True(outcome.Idle);
            Assert.Null(outcome.Event);
            Assert.Single(repo.Said);
            Assert.Empty(repo.Statuses);
            Assert.Contains(log.Written, l => l.Text.Contains("red at 78369e06 dropped", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AGreenAtAHeadOutlastsALaterRedAtIt()
    {
        string[] bodies = [Markers.Gate(true, Sha), Markers.Gate(false, Sha), Markers.Gate(false, Main)];

        Assert.Equal(CiState.Green, Markers.GateAt(bodies, Sha));
        Assert.Equal(CiState.Green, Markers.VerdictAt(bodies, Sha));
        Assert.Equal(CiState.Red, Markers.GateAt(bodies, Main));
    }

    // Waiting on main is no verdict: the head is gated again once main moves.
    [Fact]
    public void AHeadWaitingOnMainCarriesNoVerdict()
    {
        string[] bodies = [Markers.GateWaits(Sha, Main), $"x\n{Markers.GateSaturated(Sha)}"];

        Assert.Null(Markers.VerdictAt(bodies, Sha));
        Assert.Equal(CiState.Pending, Markers.GateAt(bodies, Sha));
    }

    // A push after a verdict is a new head: the old head's verdict is not its.
    [Fact]
    public void ANewHeadCarriesNoneOfTheOldHeadsVerdict()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Pending, gate: null).Build(), new PlannerOptions(Gate: true));

        Assert.Null(Markers.VerdictAt([Markers.Gate(true, Main)], Sha));
        Assert.Contains(plan.Items, i => i.Kind == WorkKind.Gate && i.Why == "no gate at this head");
    }
}
