// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

public class GatePlannerTests
{
    static readonly PlannerOptions WithGate = new(Gate: true);

    static List<string> Lines(Fixture f)
    {
        return SampleWorkers.Plan(f.Build(), WithGate).Items.Select(i => i.ToString()).ToList();
    }

    // The merge queue: a queued head is gated on the queued heads before it, and lands after them.
    [Fact]
    public void AQueuedHeadIsGatedOnTheQueueBeforeItAndARedOneLeavesIt()
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10, word: "approved", sha: "a10", gate: CiState.Green, queued: true)
            .Story(2, "In-Progress").Pr(2, 20, sha: "a20", gate: CiState.Red, queued: true)
            .Story(3, "In-Progress").Pr(3, 30, sha: "a30", queued: true)
            .Story(4, "In-Progress").Pr(4, 40, sha: "a40");

        var plan = SampleWorkers.Plan(f.Build(), WithGate);

        Assert.Equal("10-a10", Assert.Single(plan.Items, i => i.Pr == 30).Ahead);
        Assert.Null(Assert.Single(plan.Items, i => i.Pr == 40).Ahead);
    }

    // A head's first gate stacks too: on the heads before it gated green and unread, or still under their gate.
    [Fact]
    public void AFirstGateStacksOnTheHeadsBeforeItApprovedOrNot()
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10, sha: "a10", gate: CiState.Green, queued: true)
            .Story(2, "In-Progress").Pr(2, 20, sha: "a20", queued: true)
            .Story(3, "In-Progress").Pr(3, 30, sha: "a30", queued: true);

        var plan = SampleWorkers.Plan(f.Build(), WithGate);

        Assert.Equal("10-a10", Assert.Single(plan.Items, i => i.Pr == 20).Ahead);
        Assert.Equal("10-a10,20-a20", Assert.Single(plan.Items, i => i.Pr == 30).Ahead);
    }

    // A red's fix, main's or a release suite's, holds the line behind it: it queues behind nothing, gated or landing.
    [Fact]
    public void ARedsFixQueuesBehindNothing()
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10, sha: "a10", gate: CiState.Green, queued: true)
            .Story(2, "In-Progress", title: "Regression red on main (Optical)").Pr(2, 20, sha: "a20", queued: true)
            .Story(3, "In-Progress", title: "Regression red on main (Therapy)").Pr(3, 30, word: "approved", sha: "a30", gate: CiState.Green, queued: true);

        Assert.Null(Assert.Single(SampleWorkers.Plan(f.Build(), WithGate).Items, i => i.Pr == 20).Ahead);
        Assert.Contains("review PR #30 (story #3)", Lines(f));
    }

    // A merge-back that did not land is carried by a story: it is a release red's fix, and queues behind nothing.
    [Fact]
    public void AMergeBacksStoryQueuesBehindNothing()
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10, sha: "a10", gate: CiState.Green, queued: true)
            .Story(2, "Review", "p1", title: "fix: carry release/optical/20261221's fixes to the default branch").Pr(2, 20, sha: "a20", queued: true)
            .Story(3, "Review", "p1", title: "fix: carry release/therapy/20261221's fixes to the default branch").Pr(3, 30, word: "approved", sha: "a30", gate: CiState.Green, queued: true);

        Assert.Null(Assert.Single(SampleWorkers.Plan(f.Build(), WithGate).Items, i => i.Pr == 20).Ahead);
        Assert.Contains("review PR #30 (story #3)", Lines(f));
    }

    // A story in a column no gate takes is never judged: its head would hold the line forever.
    [Theory]
    [InlineData(Stages.Backlog)]
    [InlineData(Stages.Released)]
    [InlineData(Stages.Qa)]
    public void AHeadWhoseStoryNoGateTakesHoldsNoPlaceInTheQueue(string stage)
    {
        var f = new Fixture().Story(1, stage).Pr(1, 10, sha: "a10", queued: true)
            .Story(2, "Review").Pr(2, 20, sha: "a20", queued: true);

        Assert.Null(Assert.Single(SampleWorkers.Plan(f.Build(), WithGate).Items, i => i.Pr == 20).Ahead);
    }

    // A head its read sent back changes before it lands: it holds no place, and what stacked on it is gated again.
    [Fact]
    public void AHeadItsReadSentBackLeavesTheQueue()
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10, word: "findings", sha: "a10", gate: CiState.Green, queued: true)
            .Story(2, "In-Progress").Pr(2, 20, sha: "a20", queued: true);

        Assert.Null(Assert.Single(SampleWorkers.Plan(f.Build(), WithGate).Items, i => i.Pr == 20).Ahead);
    }

    // One waiting on main's red, or whose story a hand holds, would hold the queue forever: it holds no place.
    [Fact]
    public void AHeadThatCannotLandHoldsNoPlaceInTheQueue()
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10, sha: "a10", gate: CiState.Pending, queued: true)
            .Story(2, "In-Progress", "hand").Pr(2, 20, sha: "a20", gate: CiState.Green, queued: true)
            .Story(3, "In-Progress").Pr(3, 30, word: "approved", gate: CiState.Green, queued: true);

        Assert.Contains("review PR #30 (story #3)", Lines(f));
    }

    [Fact]
    public void AnApprovedGreenHeadWaitsForTheQueueBeforeIt()
    {
        var first = new Fixture().Story(1, "In-Progress").Pr(1, 10, word: "approved", gate: CiState.Green, queued: true);
        var behind = new Fixture().Story(1, "In-Progress").Pr(1, 10, sha: "a10", gate: null, queued: true)
            .Story(2, "In-Progress").Pr(2, 20, word: "approved", gate: CiState.Green, queued: true);

        Assert.Contains("review PR #10 (story #1)", Lines(first));
        Assert.DoesNotContain("review PR #20 (story #2)", Lines(behind));
    }

    [Fact]
    public void AStoryInReviewIsGatedAndRoundedAsInProgress()
    {
        Assert.Equal(["gate PR #10 (story #1)"], Lines(new Fixture().Story(1, "Review").Pr(1, 10, CiState.Pending)));
        Assert.Equal(["review PR #10 (story #1)"], Lines(new Fixture().Story(1, "Review").Pr(1, 10, gate: CiState.Green)));
        Assert.Equal(["dev #1 (round (PR #10: gate red))"], Lines(new Fixture().Story(1, "Review").Pr(1, 10, gate: CiState.Red)));
    }

    [Fact]
    public void AHeadWithNoGateIsGatedWhateverActionsSays()
    {
        Assert.Equal(["gate PR #10 (story #1)"], Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Pending)));
        Assert.Equal(["gate PR #10 (story #1)"], Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Red)));
    }

    [Fact]
    public void AGreenGateGoesToReviewAndARedOneToARound()
    {
        Assert.Equal(["review PR #10 (story #1)"], Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Red, gate: CiState.Green)));
        Assert.Equal(["dev #1 (round (PR #10: gate red))"], Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Green, gate: CiState.Red)));
    }

    [Fact]
    public void ARedRoundCarriesTheHeadTheGateNamed()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "In-Progress").Pr(1, 10, gate: CiState.Red, sha: "3be6af53aaaa").Build(), WithGate);

        var round = Assert.Single(plan.Items);
        Assert.Equal(WorkKind.Dev, round.Kind);
        Assert.Equal(10, round.Pr);
        Assert.Equal("3be6af53aaaa", round.Sha);
    }

    [Fact]
    public void AGateRunningHoldsItsStory()
    {
        Assert.Empty(Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, gate: CiState.Pending)));
    }

    // A gate wears no label: another harness's is seen by its lock alone.
    [Fact]
    public void AStoryAnotherHarnessHoldsIsNotPlannedAndTheNextTakesItsTurn()
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10).Story(2, "In-Progress").Pr(2, 20).Story(3, "Ready").HeldBy(1, "sw").HeldBy(3, "sw");

        Assert.Equal(["gate PR #20 (story #2)"], Lines(f));
    }

    [Fact]
    public void AConflictGoesStraightToARoundWithoutAGate()
    {
        Assert.Equal(["dev #1 (round (PR #10: CI conflict))"], Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Conflict)));
    }

    [Fact]
    public void ARedGateWhoseHeadConflictsGoesToARound()
    {
        Assert.Equal(["dev #1 (round (PR #10: CI conflict))"], Lines(new Fixture().Story(1, "Review").Pr(1, 10, CiState.Conflict, gate: CiState.Red)));
    }

    [Fact]
    public void AStackPrKeepsItsOwnCi()
    {
        Assert.Equal(["dev #1 (round (framework PR #10: CI red))"],
            Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Red, repo: Fixture.Stack)));
    }

    // nsail-stack PR #240: its one failed test failed on main's newest CI too.
    static CiFailure Failing(params string[] tests)
    {
        return CiFailure.Of([("build", "Test", string.Join('\n', tests.Select(t => $"2026-11-08T07:04:01.1234567Z   Failed {t} [12 ms]")))]);
    }

    const string Bound = "NSail.Telemetry.Tests.FailureLogTests.The_bound_is_the_period_the_caller_asked_for";

    [Fact]
    public void AStackPrRedOnlyWhereMainsOwnCiIsRedWaitsForMainToMove()
    {
        var pr = Failing(Bound);
        Assert.True(pr.SharedWith(Failing(Bound, "NSail.A.T.Other")));

        var plan = SampleWorkers.Plan(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Red, repo: Fixture.Stack, shared: true).Build(), WithGate);
        Assert.Empty(plan.Items);
        Assert.Contains(plan.Notes, n => n.StartsWith("#1: framework PR #10 red only where main's own CI is red", StringComparison.Ordinal));
    }

    const string MainRed = "CI red on main: Failed NSail.A.T.One";

    // The red-main story's PR is the one that moves main: a head of it marked as waiting on main is
    // gated again, and that gate's red is its round — waiting would wait for itself.
    [Fact]
    public void TheRedMainStorysHeadThatWaitsOnMainIsGatedAgainAndItsRedIsItsRound()
    {
        Assert.Equal(["gate PR #10 (story #1)"], Lines(new Fixture().Story(1, "In-Progress", title: MainRed).Pr(1, 10, gate: CiState.Pending)));
        Assert.Equal(["dev #1 (round (PR #10: gate red))"], Lines(new Fixture().Story(1, "In-Progress", title: MainRed).Pr(1, 10, gate: CiState.Red)));
    }

    [Fact]
    public void AnyOtherStorysHeadThatWaitsOnMainStillWaits()
    {
        var f = new Fixture().Story(1, "In-Progress", title: MainRed).Pr(1, 10, gate: CiState.Pending).Story(2, "In-Progress", "p1").Pr(2, 20, gate: CiState.Pending);

        Assert.Equal(["gate PR #10 (story #1)"], Lines(f));
    }

    [Fact]
    public void TheRedMainStorysStackPrRedWhereMainsOwnCiIsRedGetsARound()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "In-Progress", title: MainRed).Pr(1, 10, CiState.Red, repo: Fixture.Stack, shared: true)
            .Story(2, "In-Progress").Pr(2, 20, CiState.Red, repo: Fixture.Stack, shared: true).Build(), WithGate);

        Assert.Equal(["dev #1 (round (framework PR #10: CI red))"], plan.Items.Select(i => i.ToString()));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("#1:", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.StartsWith("#2: framework PR #20 red only where main's own CI is red", StringComparison.Ordinal));
    }

    [Fact]
    public void AHeldStorysSharedRedSaysNothing()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "In-Progress", "stalled").Pr(1, 10, CiState.Red, repo: Fixture.Stack, shared: true).Build(), WithGate);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("red only where main's own CI is red", StringComparison.Ordinal));
    }

    [Fact]
    public void OnceMainsNewestCiNoLongerSharesTheRedTheRoundGoes()
    {
        var pr = Failing(Bound);
        Assert.False(pr.SharedWith(Failing("NSail.A.T.Other")));
        Assert.False(pr.SharedWith(null));
        Assert.False(Failing(Bound, "NSail.A.T.Mine").SharedWith(Failing(Bound)));
        // A red that names nothing (no test, no build error) is never main's.
        Assert.False(CiFailure.Of([("build", "Restore", "##[error]Process completed with exit code 1.")]).SharedWith(Failing(Bound)));

        Assert.Equal(["dev #1 (round (framework PR #10: CI red))"],
            Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Red, repo: Fixture.Stack, shared: false)));
    }

    // The pass's read of a Stack PR red at its head, its own CI failing `pr` and main's newest failing `main`.
    static async Task<IReadOnlyList<string>> PlanOfRead(string sha, string[] pr, string[]? main, string? title = null)
    {
        var open = new OpenPr(240, "app#8: the fix", "stack/app-8", sha, CiState.Red, Fixture.Stack, "now", HeadRepo: Fixture.Stack);
        var framework = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => Fixture.Stack,
            ["OpenPrs"] = _ => Task.FromResult<IReadOnlyList<OpenPr>>([open]),
            ["Failure"] = a => Task.FromResult<CiFailure?>((string)a[0]! == sha ? Failing(pr) : null),
            ["MainFailure"] = _ => Task.FromResult(main is null ? null : (CiFailure?)Failing(main)),
        });
        var home = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>> { ["get_Name"] = _ => Fixture.Repo });
        var options = SampleWorkers.Options;
        var repos = new RepositorySet(options.Repositories.Select(o => (o.Name == Fixture.Stack ? framework : home, o)).ToList());
        var read = await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadPrs(framework, "main", CancellationToken.None);
        var plan = SampleWorkers.Plan(new Fixture().Story(8, "In-Progress", title: title).Build() with { Prs = read }, WithGate);
        return [.. plan.Items.Select(i => i.ToString()), .. plan.Notes.Where(n => n.StartsWith("#8:", StringComparison.Ordinal))];
    }

    [Fact]
    public async Task TheReadComparesThePrsFailuresAgainstMainsNotTheOtherWayRound()
    {
        // PR #240 fails one test; main's newest CI fails it and another: main shares the whole red.
        Assert.Equal(["#8: framework PR #240 red only where main's own CI is red — no round until main moves"],
            await PlanOfRead("aaaa000000000001", [Bound], [Bound, "NSail.A.T.Other"]));

        // The PR fails a test main does not: its own red, a round.
        Assert.Equal(["dev #8 (round (framework PR #240: CI red))"],
            await PlanOfRead("aaaa000000000002", [Bound, "NSail.A.T.Mine"], [Bound]));

        // Main moved: its newest completed CI fails nothing, the round goes.
        Assert.Equal(["dev #8 (round (framework PR #240: CI red))"],
            await PlanOfRead("aaaa000000000003", [Bound], null));

        // The red-main story's own PR: main shares the whole red, and it is still its round.
        Assert.Equal(["dev #8 (round (framework PR #240: CI red))"],
            await PlanOfRead("aaaa000000000004", [Bound], [Bound, "NSail.A.T.Other"], MainRed));
    }

    [Fact]
    public void WithTheGateOffActionsCiDecides()
    {
        Assert.Equal(["review PR #10 (story #1)"],
            SampleWorkers.Plan(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Green).Build()).Items.Select(i => i.ToString()));
    }

    [Fact]
    public void AGateNeedsABuildSlotAndNoAgent()
    {
        var gate = new WorkItem(WorkKind.Gate, 1, 10, "gate", "x");
        var picked = Capacity.Pick([gate], new Dictionary<Resource, int> { [Resource.Agent] = 9 }, new Limits(2, 3, 1));

        Assert.Single(picked);
    }
}
