// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A story whose open PR stands red or in conflict, that nothing holds and no worker plans, is said.
public class StuckStoryTests
{
    static readonly PlannerOptions WithGate = new(Gate: true);
    static readonly TimeSpan Old = TimeSpan.FromHours(6);

    // No round worker configured: no worker takes a red or conflicting PR.
    static Plan WithoutRounds(Fixture f)
    {
        return WorkerPlanner.Make(f.Build(), [.. SampleWorkers.Workers.Where(w => w.Name != "round")], WithGate);
    }

    [Fact]
    public void ARedConflictingPrNoWorkerPlansIsSaidStuck()
    {
        var plan = WithoutRounds(new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10, CiState.Conflict, gate: CiState.Red, sha: "5e5e5e5e5e5e"));

        Assert.Empty(plan.Items);
        var stuck = Assert.Single(plan.Stuck);
        Assert.Equal((1, "5e5e5e5e5e5e"), (stuck.Story, stuck.Sha));
        Assert.Contains(plan.Notes, n => n.StartsWith("#1: PR #10 in conflict, untouched for 360 min, and no worker plans it — stuck", StringComparison.Ordinal));
    }

    [Fact]
    public void ARedGateNoWorkerPlansIsSaidStuck()
    {
        var plan = WithoutRounds(new Fixture().Story(1, "In-Progress", quiet: Old).Pr(1, 10, gate: CiState.Red));

        Assert.Contains(plan.Notes, n => n.StartsWith("#1: PR #10 red at its gate", StringComparison.Ordinal));
    }

    [Fact]
    public void AStoryARoundTakesIsNotStuck()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10, CiState.Conflict, gate: CiState.Red).Build(), WithGate);

        Assert.Single(plan.Items);
        Assert.Empty(plan.Stuck);
    }

    // Its When does not hold this pass (a quota wall, load, a failed setup): the round waits for it.
    [Fact]
    public void AStoryARoundOutOfThePassWouldTakeWaitsAndIsNotStuck()
    {
        var plan = WorkerPlanner.Make(new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10, CiState.Conflict, gate: CiState.Red).Build(), SampleWorkers.Workers, WithGate, (w, _) => w.Name != "round");

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Stuck);
    }

    // The configuration names a round worker and this machine has it off: the PR waits for a machine that runs
    // one, and that machine, which can tell a round waiting its turn from a story nobody takes, is the one to
    // say it stuck. With no round worker in the configuration at all, nobody takes it and it is said here.
    [Fact]
    public void AMachineWithItsRoundWorkerOffSaysNoStoryStuck()
    {
        var o = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "harness-settings.json")).Build()
            .GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        var board = new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10, CiState.Conflict, gate: CiState.Red).Build();

        o.Workers["round"].Enabled = false;
        var off = WorkerPlanner.Make(board, Worker.Compile(o), HarnessLoop.PlannerOptionsOf(o));
        o.Workers.Remove("round");
        var none = WorkerPlanner.Make(board, Worker.Compile(o), HarnessLoop.PlannerOptionsOf(o));

        Assert.Empty(off.Items);
        Assert.Empty(off.Stuck);
        Assert.DoesNotContain(off.Notes, n => n.Contains("stuck", StringComparison.Ordinal));
        Assert.Single(none.Stuck);
    }

    [Fact]
    public void AStoryTouchedWithinTheStaleAgeIsNotStuckYet()
    {
        Assert.Empty(WithoutRounds(new Fixture().Story(1, "Review", quiet: TimeSpan.FromMinutes(5)).Pr(1, 10, CiState.Conflict, gate: CiState.Red)).Stuck);
    }

    [Fact]
    public void AGreenOrUngatedPrIsNotStuck()
    {
        Assert.Empty(WithoutRounds(new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10, gate: CiState.Green)).Stuck);
        Assert.Empty(WithoutRounds(new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10)).Stuck);
    }

    [Fact]
    public void ARedOnlyWhereMainsOwnCiIsRedKeepsItsOwnNote()
    {
        var plan = WithoutRounds(new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10, CiState.Red, repo: Fixture.Stack, shared: true));

        Assert.Empty(plan.Stuck);
        Assert.Contains(plan.Notes, n => n.StartsWith("#1: framework PR #10 red only where main's own CI is red", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ruling")]
    [InlineData("stalled")]
    [InlineData("blocked")]
    [InlineData("hand")]
    [InlineData("unwalkable")]
    [InlineData("claimed")]
    [InlineData("review")]
    public void AHoldOrALockIsNeitherRoundNorStuck(string label)
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Review", label, quiet: Old).Pr(1, 10, CiState.Conflict, gate: CiState.Red).Build(), WithGate);

        Assert.DoesNotContain(plan.Items, i => i.Story == 1 && i.Kind == WorkKind.Dev);
        Assert.Empty(plan.Stuck);
    }

    [Fact]
    public void ALockAnotherMachineHoldsIsNeitherPlannedNorStuck()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10, CiState.Conflict, gate: CiState.Red).HeldBy(1, "sw").Build(), WithGate);

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Stuck);
    }

    [Fact]
    public void AJobHereIsNeitherPlannedNorStuck()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Review", quiet: Old).Pr(1, 10, CiState.Conflict, gate: CiState.Red).Flying(dev: [1]).Build(), WithGate);

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Stuck);
    }

    [Fact]
    public void AStuckStoryIsLoggedOncePerHead()
    {
        var said = new HashSet<(int Story, string Sha)>();
        static StuckStory At(string sha)
        {
            return new(1, sha, "#1: stuck");
        }

        Assert.Single(HarnessLoop.Unsaid(said, [At("a1")]));
        Assert.Empty(HarnessLoop.Unsaid(said, [At("a1")]));
        Assert.Single(HarnessLoop.Unsaid(said, [At("b2")]));
        Assert.Empty(HarnessLoop.Unsaid(said, []));
        Assert.Single(HarnessLoop.Unsaid(said, [At("b2")]));
    }

    [Fact]
    public async Task AStuckStoryIsStalledForTheAnalystWithItsWake()
    {
        var board = new MemoryBoard();
        board.Add(7, stage: Stages.Review);

        var unwoken = await Wake(board, new StuckStory(7, "a1b2c3d4", "#7: PR #70 red at its gate, untouched for 400 min, and no worker plans it — stuck"));

        Assert.Empty(unwoken);

        Assert.Contains(Labels.Stalled, board.Cards[7].Labels);
        var said = Assert.Single(board.Cards[7].Comments);
        Assert.Contains("untouched for 400 min", said.Body, StringComparison.Ordinal);
        Assert.Equal(HarnessLoop.StuckCause, new Markers("reviewer").WakeOf(board.Cards[7].Comments, said.Author));
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Review", Labels.Stalled).Pr(7, 70, CiState.Red, gate: CiState.Red).Build(), WithGate);
        Assert.Contains(plan.Items, i => i is { Kind: WorkKind.Analyze, Story: 7 });
    }

    [Fact]
    public async Task AWakeTheBoardRefusesIsGivenBackAndSaidOnceWhenItIsWokenAgain()
    {
        var board = new MemoryBoard();
        board.Add(7, stage: Stages.Review);
        board.Add(8, stage: Stages.Review);
        board.NextAddLabelsThrows = new ProviderException("the board refused the label", 502);
        var seven = new StuckStory(7, "a1b2c3d4", "#7: stuck");
        var eight = new StuckStory(8, "e5f6a7b8", "#8: stuck");

        var unwoken = await Wake(board, seven, eight);

        Assert.Equal([seven], unwoken);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[7].Labels);
        Assert.Contains(Labels.Stalled, board.Cards[8].Labels);
        Assert.Empty(await Wake(board, seven));
        Assert.Contains(Labels.Stalled, board.Cards[7].Labels);
        var said = Assert.Single(board.Cards[7].Comments);
        Assert.Equal(HarnessLoop.StuckCause, new Markers("reviewer").WakeOf(board.Cards[7].Comments, said.Author));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStuckStoryLiftedSinceItsWakeIsWokenAgain(bool own)
    {
        var board = new MemoryBoard();
        board.Add(7, stage: Stages.Review);
        var seven = new StuckStory(7, "a1b2c3d4", "#7: stuck");
        await Wake(board, seven);
        await board.Lift(7, Labels.Stalled, own: own);

        await Wake(board, seven);

        Assert.Equal(2, board.Cards[7].Comments.Count(c => c.Body.Contains(Markers.Wake(HarnessLoop.StuckCause))));
        Assert.Contains(Labels.Stalled, board.Cards[7].Labels);
    }

    static Task<List<StuckStory>> Wake(MemoryBoard board, params StuckStory[] stuck)
    {
        return HarnessLoop.WakeStuck(board, new Markers("reviewer"), _ => Task.FromResult("harness"), stuck, new HarnessTexts(), NullLogger.Instance, CancellationToken.None);
    }
}
