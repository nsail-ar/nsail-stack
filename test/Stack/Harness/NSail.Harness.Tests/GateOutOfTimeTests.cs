// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A gate whose clock ran out with nothing failed is no red: it says what was green and asks for its turn again, and
// the second in a row at a head holds its story for a hand. A saturated machine's is none of the two (GateTimeoutTests).
public class GateOutOfTimeTests
{
    const string Sha = "abc1234def";
    const string Main = "0123456789";

    const string Cut = "Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n"
        + "Passed!  - Failed:     0, Passed:    52, Skipped:     0, Total:    52, Duration: 3 s - NSail.A.Tests.dll (net10.0)\n"
        + "Passed!  - Failed:     0, Passed:     9, Skipped:     0, Total:     9, Duration: 40 m - NSail.B.Tests.dll (net10.0)\n";

    sealed class Repo() : DevJobRunTests.FileRepository("")
    {
        readonly List<PrNote> _notes = [];

        public List<(string Sha, string State)> Statuses { get; } = [];

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. _notes]);
        }

        public override Task Comment(int pr, string body)
        {
            _notes.Add(new PrNote(DateTimeOffset.UtcNow, body, "harness"));
            return base.Comment(pr, body);
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, state));
            return Task.CompletedTask;
        }
    }

    static (GateJob Job, Repo Repo, MemoryBoard Board) Arrange(PressureReading? reading = null)
    {
        var options = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45 } },
        };
        var repo = new Repo();
        var board = new MemoryBoard();
        board.Add(1, stage: "Review");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace>(),
            new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1))
        {
            Pressure = new FixedPressure(reading),
        };
        return (new GateJob(new WorkItem(WorkKind.Gate, 1, 10, "gate", "no gate at this head", Worker: "verify-pr"), ctx), repo, board);
    }

    static Task<JobOutcome> Judge(GateJob job, string output, bool timedOut = true, string sha = Sha)
    {
        return job.Judge(10, sha, Main, "/w/slots/slot-1", new ShellResult(124, output, TimedOut: timedOut), new DevJobRunTests.Lines(), CancellationToken.None);
    }

    static Task<bool> Held(MemoryBoard board)
    {
        return board.HeldForHand(1, new Markers("harness:review"), "harness");
    }

    [Fact]
    public async Task ARunOutOfTimeWithNothingFailedSaysWhatWasGreenAndAsksForItsTurnAgain()
    {
        var (job, repo, board) = Arrange();

        var outcome = await Judge(job, Cut);

        var (pr, body) = Assert.Single(repo.Said);
        Assert.Equal(10, pr);
        Assert.Contains("out of time at `abc1234d`", body, StringComparison.Ordinal);
        Assert.Contains("passed the 45 min with nothing red", body, StringComparison.Ordinal);
        Assert.Contains("the build and 2 test projects green (NSail.A.Tests, NSail.B.Tests)", body, StringComparison.Ordinal);
        Assert.Contains("gated again", body, StringComparison.Ordinal);
        Assert.Null(Markers.GateAt([body], Sha));
        Assert.Equal([(Sha, "pending")], repo.Statuses);
        Assert.False(outcome.Failed);
        Assert.Equal(GateJob.OutOfTimeEvent, outcome.Event);
        Assert.Empty(JobEvents.Actions(WorkerTypes.All["Verify"].Defaults, outcome));
        Assert.Empty(board.Cards[1].Comments);
        Assert.Empty(board.Cards[1].Labels);
    }

    [Fact]
    public async Task TheSecondInARowAtAHeadHoldsTheStoryForAHandWithNoAnalysis()
    {
        var (job, repo, board) = Arrange();
        await Judge(job, Cut);

        var outcome = await Judge(job, Cut);

        Assert.Equal(GateJob.HeldEvent, outcome.Event);
        Assert.Same(JobEnding.GateOutOfTime, JobEnding.Of(outcome, WorkKind.Gate));
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.True(await Held(board));
        var said = Assert.Single(board.Cards[1].Comments).Body;
        Assert.Contains("ran out of time twice in a row at `abc1234d`", said, StringComparison.Ordinal);
        Assert.Contains("the build and 2 test projects green (NSail.A.Tests, NSail.B.Tests)", said, StringComparison.Ordinal);
        Assert.Null(Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
        Assert.DoesNotContain(repo.Statuses, s => s.State == "failure");
        Assert.Equal([Stages.Analyze], JobEvents.Actions(WorkerTypes.All["Verify"].Defaults, outcome).Select(a => a.Action.MoveTo));
    }

    // What starts the count over: a new head, a person's lift, a verdict of the gate at the head. What does not: the
    // harness's own lift, and a run a saturated machine ended.
    [Theory]
    [InlineData("head", false)]
    [InlineData("lift", false)]
    [InlineData("red", false)]
    [InlineData("own lift", true)]
    [InlineData("saturated", true)]
    public async Task TheCountOfTwoIsInARowAtOneHeadSinceAPersonsLift(string between, bool held)
    {
        var (job, repo, board) = Arrange();
        await Judge(job, Cut);
        if (between == "lift") await board.Lift(1, Labels.Stalled, by: "ana");
        if (between == "own lift") await board.Lift(1, Labels.Stalled, own: true);
        if (between == "red")
        {
            await repo.Comment(10, $"red\n{Markers.Gate(false, Sha)}");
            await repo.Comment(10, $"The analyst had it gated again.\n{Markers.GateLapsed(Sha)}");
        }
        if (between == "saturated") await repo.Comment(10, $"broke\n{Markers.GateSaturated(Sha)}");

        var outcome = await Judge(job, Cut, sha: between == "head" ? "def5678abc" : Sha);

        Assert.Equal(held ? GateJob.HeldEvent : GateJob.OutOfTimeEvent, outcome.Event);
        Assert.Equal(held, board.Cards[1].Labels.Contains(Labels.Stalled));
    }

    // A head another gate judged while this one ran keeps its verdict.
    [Fact]
    public async Task ARunOutOfTimeAtAJudgedHeadIsDropped()
    {
        var (job, repo, _) = Arrange();
        await repo.Comment(10, $"green\n{Markers.Gate(true, Sha, Main)}");

        Assert.True((await Judge(job, Cut)).Idle);
        Assert.Single(repo.Said);
    }

    [Fact]
    public async Task ARunOutOfTimeEndsOutOfTimeAndOneWithAFailedTestAsTheStorys()
    {
        var late = await Judge(Arrange().Job, Cut);
        var red = await Judge(Arrange().Job, Cut + "  Failed NSail.C.Tests.T.One [12 ms]\n");

        Assert.Same(JobEnding.GateOutOfTime, JobEnding.Of(late, WorkKind.Gate));
        Assert.Equal("ok", JobEnding.GateOutOfTime.ResultOf(late));
        Assert.Same(JobEnding.Failed, JobEnding.Of(red, WorkKind.Gate));
    }

    [Fact]
    public async Task ARunOutOfTimeWithAFailedTestIsRedAsAnyRed()
    {
        var (job, repo, board) = Arrange();

        var outcome = await Judge(job, Cut + "  Failed NSail.C.Tests.T.One [12 ms]\n");

        Assert.Equal(CiState.Red, Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Contains("build or tests red", repo.Said[^1].Body, StringComparison.Ordinal);
        Assert.Null(outcome.Event);
        Assert.True(outcome.Failed);
        Assert.Empty(board.Cards[1].Comments);
    }

    [Fact]
    public void WhatWasGreenIsReadOffTheOutput()
    {
        var texts = new HarnessTexts();

        Assert.Equal("the build green, no test project finished", GateJob.GreenOf("Build succeeded.\n", texts));
        Assert.Equal("the build had not finished", GateJob.GreenOf("  Determining projects to restore...\n", texts));
        Assert.True(GateJob.IsKeptLine("Passed!  - Failed:     0, Passed:    52, Skipped:     0, Total:    52, Duration: 3 s - NSail.A.Tests.dll (net10.0)"));
        Assert.True(GateJob.IsKeptLine("Build succeeded."));
    }

    // A head red by time that a story stalled for its analyst still carries.
    [Fact]
    public void AHeadRedByTimeGoesToTheAnalystAndNoRound()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Analyze", Labels.Stalled).Pr(1, 10, CiState.Pending, gate: CiState.Red).Build(), new PlannerOptions(Gate: true));

        var item = Assert.Single(plan.Items);
        Assert.Equal((WorkKind.Analyze, 1), (item.Kind, item.Story));
    }
}
