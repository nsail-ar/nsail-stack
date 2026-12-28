// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// A story whose ancestor is blocked is not built yet: by a blocker linked to the ancestor, or — under a
// release — by an earlier line of the same product whose cut has not started. Its analysis goes on.
public partial class ReleaseIssueTests
{
    static bool Built(Plan plan, int story)
    {
        return plan.Items.Any(i => i.Story == story && i.Kind == WorkKind.Dev);
    }

    [Theory]
    [InlineData("Ready", false)]
    [InlineData("Merged", true)]
    public void AStoryUnderAnEpicWithAnOpenBlockerIsNotBuiltUntilTheBlockerLands(string blocker, bool built)
    {
        var plan = Plan(new Fixture().Story(2, blocker).Story(5, "Backlog", subs: 1, blockers: [2]).Story(6, "Ready", parent: 5));

        Assert.Equal(built, Built(plan, 6));
        Assert.Equal(!built, plan.Notes.Contains("#6 waits: its epic #5 is blocked by #2"));
    }

    [Fact]
    public void AStoryTwoLevelsUnderABlockedEpicIsHeldToo()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(5, "Backlog", subs: 1, blockers: [2]).Story(51, "Backlog", subs: 1, parent: 5).Story(52, "Ready", parent: 51));

        Assert.False(Built(plan, 52));
        Assert.Contains("#52 waits: its epic #5 is blocked by #2", plan.Notes);
    }

    // A blocker that hangs from the blocked epic is part of it: held by itself, the tree would never move.
    [Fact]
    public void ABlockerThatHangsFromTheBlockedOneHoldsNoStoryOfItsTree()
    {
        var plan = Plan(new Fixture().Story(8, "Backlog", Release, subs: 3, blockers: [41, 43]).Story(41, "Ready", parent: 8).Story(42, "Ready", parent: 8)
            .Story(4, "Backlog", subs: 1, parent: 8).Story(43, "Ready", parent: 4));

        Assert.True(Built(plan, 41));
        Assert.True(Built(plan, 42));
        Assert.True(Built(plan, 43));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("is blocked by", StringComparison.Ordinal));
    }

    // A fix its line already holds started before the blocker held: its carry to main goes on.
    [Fact]
    public void TheCarryOfAFixItsLineHoldsGoesOnUnderABlockedEpic()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(5, "Backlog", subs: 2, blockers: [2]).Story(6, "Ready", parent: 5).Story(9, "Ready", parent: 5).OwesMain(6, "release/shop/1.3"));

        Assert.True(Built(plan, 6));
        Assert.False(Built(plan, 9));
        Assert.Equal(["#9 waits: its epic #5 is blocked by #2"], plan.Notes.Where(n => n.Contains("is blocked by", StringComparison.Ordinal)));
    }

    // A PR already open finishes: only a story's start waits for the blocker.
    [Fact]
    public void ARoundOnAnOpenPrGoesOnUnderABlockedEpic()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(5, "Backlog", subs: 2, blockers: [2]).Story(6, "In-Progress", parent: 5).Pr(6, 60, CiState.Red).Story(9, "Ready", parent: 5));

        Assert.True(Built(plan, 6));
        Assert.False(Built(plan, 9));
        Assert.Equal(["#9 waits: its epic #5 is blocked by #2"], plan.Notes.Where(n => n.Contains("is blocked by", StringComparison.Ordinal)));
    }

    // The red a release's cut filed hangs from it, and so do the parts its fix was split into.
    [Fact]
    public void TheFixOfAReleasesRedIsNeverHeld()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(8, "In-Progress", Release, subs: 1, blockers: [2])
            .Story(5, "Backlog", title: "Regression red on main (Shop)", subs: 1, parent: 8).Story(51, "Ready", parent: 5));

        Assert.True(Built(plan, 51));
    }

    // An epic wears `blocked` while it waits for its own children: only a link holds them.
    [Fact]
    public void TheBlockedLabelAloneOnAnEpicHoldsNothing()
    {
        var plan = Plan(new Fixture().Story(5, "Backlog", "blocked", subs: 1).Story(6, "Ready", parent: 5));

        Assert.True(Built(plan, 6));
    }

    [Fact]
    public void TheAnalysisTakesAStoryUnderABlockedEpic()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(5, "Backlog", subs: 1, blockers: [2]).Story(6, "Analyze", parent: 5));

        Assert.Contains(plan.Items, i => i.Story == 6 && i.Kind == WorkKind.Analyze);
    }

    [Fact]
    public void ABugAndAStoryUnderNothingAreNeverHeldByIt()
    {
        var plan = Plan(new Fixture().Story(1, "Ready").Story(2, "Ready").Story(5, "Backlog", subs: 1, blockers: [2]).Story(6, "Ready", "bug", parent: 5));

        Assert.True(Built(plan, 1));
        Assert.True(Built(plan, 6));
    }

    [Fact]
    public void WithNoReleaseLabelABlockedEpicHoldsNothing()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(2, "Ready").Story(5, "Backlog", subs: 1, blockers: [2]).Story(6, "Ready", parent: 5)
            .Story(7, "Backlog", "area:shop", subs: 1).Version(7, "1.3").Story(8, "Backlog", "area:shop", subs: 1).Version(8, "2.0").Story(81, "Ready", parent: 8).Build());

        Assert.True(Built(plan, 6));
        Assert.True(Built(plan, 81));
    }

    // A release that blocks another frees the other's stories once its cut started; the other's own cut waits for it to publish.
    [Theory]
    [InlineData("Ready", false)]
    [InlineData("In-Progress", true)]
    public void TheStoriesOfAReleaseBlockedByAnotherAreBuiltOnceThatOnesCutStarted(string stage, bool built)
    {
        var plan = Plan(new Fixture().Story(7, stage, "release,area:clinic,hand").Story(8, "Backlog", Release, subs: 1, blockers: [7]).Story(81, "Ready", parent: 8));

        Assert.Equal(built, Built(plan, 81));
        Assert.Equal(!built, plan.Notes.Contains("#81 waits: its release #8 is blocked by #7"));
    }

    // No link is needed within a product: a later line's stories wait for the earlier line's cut to start.
    [Theory]
    [InlineData("Backlog", "1.3", false)]
    [InlineData("Ready", "v1.3.0", false)]
    [InlineData("In-Progress", "1.3", true)]
    [InlineData("Backlog", "1.3.1", true)]
    [InlineData("Backlog", "2.1", true)]
    [InlineData("Backlog", "", true)]
    public void AStoryOfALaterVersionIsNotBuiltUntilEveryEarlierLineOfItsProductHasStartedItsCut(string stage, string earlier, bool built)
    {
        var board = new Fixture().Story(7, stage, Release).Story(8, "Backlog", Release, subs: 1).Version(8, "2.0").Story(80, "Backlog", subs: 1, parent: 8).Story(81, "Ready", parent: 80);
        if (earlier.Length > 0) board.Version(7, earlier);

        var plan = Plan(board);

        Assert.Equal(built, Built(plan, 81));
        Assert.Equal(!built, plan.Notes.Contains("#81 waits: its release #8 is blocked by #7 (1.3.0 has not cut its branch)"));
    }

    [Fact]
    public void AVersionWhoseTagExistsHasCutAndAnotherProductsVersionHoldsNothing()
    {
        var plan = Plan(new Fixture().Story(6, "Backlog", "release,area:clinic").Version(6, "1.0").Story(7, "Backlog", Release).Version(7, "1.3").Tagged("shop/v1.3.0")
            .Story(8, "Backlog", Release, subs: 1).Version(8, "2.0").Story(81, "Ready", parent: 8));

        Assert.True(Built(plan, 81));
    }

    // A release's stories go with the epics' from its first one, the ones a level down too.
    [Fact]
    public void AReleasesStoriesLeadFromTheFirstOne()
    {
        var plan = Plan(new Fixture().Story(1, "Ready").Story(2, "Ready", parentPercent: 0, parent: 50).Story(50, "Backlog", subs: 1)
            .Story(8, "Backlog", Release, subs: 2).Story(80, "Backlog", subs: 1, parent: 8).Story(81, "Ready", parentPercent: 0, parent: 80).Story(82, "Ready", parentPercent: 0, parent: 8));

        var built = plan.Items.Where(i => i.Kind == WorkKind.Dev).ToList();
        Assert.Equal([81, 82, 1, 2], built.Select(i => i.Story!.Value));
        Assert.Equal(["epic", "epic", "rest", "rest"], built.Select(i => i.Tier));
    }
}
