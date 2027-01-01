// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

public class CapacityTests
{
    static WorkItem Dev(int n)
    {
        return new WorkItem(WorkKind.Dev, n, null, "rest", "rest");
    }

    static WorkItem Release()
    {
        return new WorkItem(WorkKind.Release, 1, null, "release", "red fix", "release-shop.yml", "abc");
    }

    static WorkItem Qa()
    {
        return new WorkItem(WorkKind.Qa, null, null, "qa", "qa");
    }

    [Fact]
    public void NewStoriesFillTheAgentsButTheLastAndTheRestWaits()
    {
        var picked = Capacity.Pick([Dev(1), Dev(2), Dev(3)], new Dictionary<Resource, int>(), new Limits(3, 3, 1));

        Assert.Equal([1, 2], picked.Select(p => p.Story!.Value));
    }

    [Fact]
    public void TheLastAgentIsKeptForAReviewThatComesAfterTheStoriesStarted()
    {
        var review = new WorkItem(WorkKind.Review, 9, 90, "review", "green, unread");

        var picked = Capacity.Pick([review, Dev(1)], new Dictionary<Resource, int> { [Resource.Agent] = 2 }, new Limits(3, 3, 1));

        Assert.Equal([WorkKind.Review], picked.Select(p => p.Kind));
    }

    [Fact]
    public void WithTheAgentsFullAnItemThatNeedsNoneStillGoes()
    {
        var picked = Capacity.Pick([Dev(1), Release()], new Dictionary<Resource, int> { [Resource.Agent] = 5 }, new Limits(5, 3, 1));

        Assert.Equal([WorkKind.Release], picked.Select(p => p.Kind));
    }

    [Fact]
    public void AReleaseWalkNeedsNothingAndGoesWithEverythingFull()
    {
        var ship = new WorkItem(WorkKind.Ship, null, null, "release", "shop/v1.2.0 published", "release-shop.yml", Tag: "shop/v1.2.0");

        var picked = Capacity.Pick([Dev(1), ship], new Dictionary<Resource, int> { [Resource.Agent] = 5, [Resource.Build] = 3, [Resource.Browser] = 1 }, new Limits(5, 3, 1));

        Assert.Equal([WorkKind.Ship], picked.Select(p => p.Kind));
    }

    [Fact]
    public void WithTheBuildsFullTheNextAgentItemGoes()
    {
        var picked = Capacity.Pick([Release(), Dev(2)], new Dictionary<Resource, int> { [Resource.Build] = 3 }, new Limits(5, 3, 1));

        Assert.Equal([WorkKind.Dev], picked.Select(p => p.Kind));
    }

    [Fact]
    public void OneBrowserServesOneJobAtATime()
    {
        var picked = Capacity.Pick([Release(), Qa()], new Dictionary<Resource, int>(), new Limits(5, 3, 1));

        Assert.Equal([WorkKind.Release], picked.Select(p => p.Kind));
    }

    static readonly Limits OneTurn = new(5, 1, 1, Stories: 2);

    static WorkItem Story(int n, string tier, int? pr = null, bool pastLimit = false)
    {
        return new WorkItem(WorkKind.Dev, n, pr, tier, tier, PastLimit: pastLimit);
    }

    static (IReadOnlyList<WorkItem> Picked, List<WorkItem> Held) Picked(IEnumerable<WorkItem> plan, int building, Limits limits)
    {
        var held = new List<WorkItem>();
        return (Capacity.Pick(plan, new Dictionary<Resource, int> { [Resource.Agent] = building }, limits, building: building, held: held), held);
    }

    [Fact]
    public void OneTurnServesASecondStoryAndNotAThirdWhileTheOtherAgentsGo()
    {
        WorkItem[] others = [new(WorkKind.Review, 7, 70, "review", "green, unread"), new(WorkKind.Analyze, 8, null, "analyze", "analyze"), new(WorkKind.Qa, 9, null, "qa", "released")];

        var (second, none) = Picked([Dev(2)], 1, OneTurn);
        var (rest, held) = Picked([Dev(3), .. others], 2, OneTurn with { Agents = 9 });

        Assert.Equal([2], second.Select(p => p.Story!.Value));
        Assert.Empty(none);
        Assert.Equal(others, rest);
        Assert.Equal([3], held.Select(p => p.Story!.Value));
    }

    [Fact]
    public void TheStoriesAPassTakesCountTowardTheLimit()
    {
        Assert.Equal([1, 2], Picked([Dev(1), Dev(2), Dev(3)], 0, OneTurn).Picked.Select(p => p.Story!.Value));
        Assert.Equal(6, Picked(Enumerable.Range(1, 9).Select(Dev), 0, new Limits(12, 3, 1, Stories: 6)).Picked.Count);
    }

    // What the agents hold back is not the limit's to say.
    [Fact]
    public void WithinItsAgentsThreeTurnsStartFewerThanSixAndTheLimitHoldsNone()
    {
        var (picked, held) = Picked(Enumerable.Range(1, 9).Select(Dev), 0, new Limits(5, 3, 1, Stories: 6));

        Assert.Equal(4, picked.Count);
        Assert.Empty(held);
    }

    [Fact]
    public void ABugIsHeldAsAnyNewStory()
    {
        var (picked, held) = Picked([Story(3, "bug")], 2, OneTurn);

        Assert.Empty(picked);
        Assert.Equal(3, Assert.Single(held).Story);
    }

    [Theory]
    [InlineData("round", 30, false)]
    [InlineData("bug", 30, false)]
    [InlineData("andon", null, false)]
    [InlineData("red", null, false)]
    [InlineData("bug", null, true)]
    public void ARoundTheAndonsStoryAndARedsFixStartPastTheLimitAndCountTowardIt(string tier, int? pr, bool pastLimit)
    {
        var (past, _) = Picked([Story(3, tier, pr, pastLimit)], 2, OneTurn);
        var (counted, held) = Picked([Story(3, tier, pr, pastLimit), Dev(4)], 1, OneTurn);

        Assert.Equal([3], past.Select(p => p.Story!.Value));
        Assert.Equal([3], counted.Select(p => p.Story!.Value));
        Assert.Equal([4], held.Select(p => p.Story!.Value));
    }

    // The planner alone knows a red's story that wears `bug`, and a fix its line holds that waits to be carried.
    [Theory]
    [InlineData("CI red on main", "bug", false, true)]
    [InlineData("a story", "", true, true)]
    [InlineData("a story", "bug", false, false)]
    [InlineData("a story", "p1", false, false)]
    public void ThePlanSaysWhichStoriesAreNoNewWork(string title, string labels, bool owed, bool past)
    {
        var board = new Fixture().Story(3, "Ready", labels, title: title);
        if (owed) board.OwesMain(3, "release/shop/1.3");

        var item = Assert.Single(SampleWorkers.Plan(board.Build(), new PlannerOptions(Gate: true)).Items, i => i is { Kind: WorkKind.Dev, Story: 3 });

        Assert.Equal(past, item.PastLimit);
        Assert.Equal(past ? 1 : 0, Picked([item], 2, OneTurn).Picked.Count);
    }
}
