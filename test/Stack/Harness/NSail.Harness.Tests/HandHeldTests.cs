// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A `stalled` story from the board's thread to the plan: the hold for a hand is a mark on the thread, not the label.
public class HandHeldTests
{
    static readonly DateTimeOffset Start = DateTimeOffset.UtcNow.AddHours(-3);

    readonly MemoryBoard _board = new() { Clock = Start };
    readonly SnapshotReader _reader;

    public HandHeldTests()
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = Fixture.Repo }] };
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => Fixture.Repo,
            ["get_DefaultBranch"] = _ => "main",
            ["RunningWorkflows"] = _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()),
            ["Head"] = _ => Task.FromResult("1111111111111111111111111111111111111111"),
            ["OpenPrs"] = _ => Task.FromResult<IReadOnlyList<OpenPr>>([]),
            ["Login"] = _ => Task.FromResult("harness"),
            ["Releases"] = _ => Task.FromResult<IReadOnlyList<Release>>([]),
            ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
            ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
        });
        var locks = Stub<IStoryLock>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Holders"] = _ => Task.FromResult<IReadOnlyDictionary<int, LockHolder>>(new Dictionary<int, LockHolder>()),
        });
        _reader = new SnapshotReader(_board, new RepositorySet([(repo, options.Repositories[0])]), locks, options);
        _board.Add(1, stage: Stages.Analyze);
    }

    async Task<Plan> Pass()
    {
        return SampleWorkers.Plan(await _reader.Read(Flight.Empty));
    }

    async Task Stall(int minute)
    {
        _board.Clock = Start.AddMinutes(minute);
        await _board.AddLabels(1, Labels.Stalled);
    }

    async Task Hold(int minute)
    {
        _board.Clock = Start.AddMinutes(minute);
        await _board.Comment(1, $"For a hand: a label.\n{Markers.HandHeld}");
    }

    static void Held(Plan plan)
    {
        Assert.Empty(plan.Items);
        Assert.Empty(plan.Chores);
        Assert.Equal("#1: held for a hand, until one lifts `stalled`", Assert.Single(plan.Notes));
    }

    static void Planned(Plan plan, string line)
    {
        Assert.Equal([line], plan.Items.Select(i => i.ToString()));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("held for a hand", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AHeldStoryStartsNothingUntilAHandLiftsTheLabel()
    {
        await Stall(0);
        await Hold(1);

        Held(await Pass());

        await _board.Lift(1, Labels.Stalled, Start.AddMinutes(10), "ana");

        Planned(await Pass(), "analyze #1 (analyze)");
    }

    [Fact]
    public async Task AStalledStoryWithNoHoldIsPlanned()
    {
        await Stall(0);

        Planned(await Pass(), "analyze #1 (stalled)");
    }

    [Fact]
    public async Task AHoldSaidByAPersonHoldsNothing()
    {
        await Stall(0);
        _board.Actor = "a-stranger";
        await Hold(1);

        Planned(await Pass(), "analyze #1 (stalled)");
    }

    [Fact]
    public async Task AHoldSaidBeforeTheLabelWasLastPutOnHoldsNothing()
    {
        await Hold(0);
        await Stall(1);

        Planned(await Pass(), "analyze #1 (stalled)");
    }

    // The label stays on: what the hand lifted is another hold.
    [Fact]
    public async Task AHoldSaidBeforeAHandLastLiftedOneHoldsNothing()
    {
        await Stall(0);
        await Hold(1);
        await _board.Lift(1, Labels.Ruling, Start.AddMinutes(10), "ana");

        Planned(await Pass(), "analyze #1 (stalled)");
    }

    [Fact]
    public async Task AHeldStoryIsAskedAgainOnlyOnceSomethingTouchesIt()
    {
        await Stall(0);
        await Hold(1);
        _board.Cards[1].TouchedAt = Start.AddMinutes(1);
        Held(await Pass());
        _board.ThreadReads.Clear();

        Held(await Pass());
        Assert.Empty(_board.ThreadReads);

        await _board.Lift(1, Labels.Stalled, Start.AddMinutes(10), "ana");
        await Stall(11);
        _board.Cards[1].TouchedAt = Start.AddMinutes(11);

        Planned(await Pass(), "analyze #1 (stalled)");
    }
}
