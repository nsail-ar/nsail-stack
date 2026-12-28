// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// A story whose ancestor or release is blocked is not built yet: by a blocker linked to it, or — in a
// version's milestone — by an earlier line of the same product whose cut has not started. Its analysis
// goes on.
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

    // A blocker that is the blocked release's own is part of it: held by itself, the release would never move.
    [Fact]
    public void ABlockerOfTheBlockedReleasesOwnMilestoneHoldsNoStoryOfIt()
    {
        var plan = Plan(new Fixture().Story(8, "Backlog", Release, blockers: [41, 43]).Wears(8, M20).Story(41, "Ready").Wears(41, M20).Story(42, "Ready").Wears(42, M20)
            .Story(4, "Backlog", subs: 1).Wears(4, M20).Story(43, "Ready", parent: 4));

        Assert.True(Built(plan, 41));
        Assert.True(Built(plan, 42));
        Assert.True(Built(plan, 43));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("is blocked by", StringComparison.Ordinal));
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
            .Story(7, "Backlog", Release, blockers: [2]).Wears(7, M13).Story(8, "Backlog", Release, blockers: [2]).Wears(8, M20).Story(81, "Ready").Wears(81, M20).Build());

        Assert.True(Built(plan, 6));
        Assert.True(Built(plan, 81));
    }

    // A release that blocks another frees the other's stories once its cut started; the other's own cut waits for it to publish.
    [Theory]
    [InlineData("Ready", false)]
    [InlineData("In-Progress", true)]
    public void TheStoriesOfAReleaseBlockedByAnotherAreBuiltOnceThatOnesCutStarted(string stage, bool built)
    {
        var plan = Plan(new Fixture().Story(7, stage, "release,area:clinic,hand").Story(8, "Backlog", Release, blockers: [7]).Wears(8, M20).Story(81, "Ready").Wears(81, M20));

        Assert.Equal(built, Built(plan, 81));
        Assert.Equal(!built, plan.Notes.Contains("#81 waits: its release #8 is blocked by #7"));
    }

    // No link is needed within a product: a later line's stories wait for the earlier line's cut to start.
    [Theory]
    [InlineData("Backlog", "shop/v1.3", false)]
    [InlineData("Ready", "shop/v1.3.0", false)]
    [InlineData("In-Progress", "shop/v1.3", true)]
    [InlineData("Backlog", "shop/v1.3.1", true)]
    [InlineData("Backlog", "shop/v2.1", true)]
    [InlineData("Backlog", "", true)]
    public void AStoryOfALaterVersionIsNotBuiltUntilEveryEarlierLineOfItsProductHasStartedItsCut(string stage, string earlier, bool built)
    {
        var board = new Fixture().Story(7, stage, Release).Story(8, "Backlog", Release).Wears(8, M20).Story(80, "Backlog", subs: 1).Wears(80, M20).Story(81, "Ready", parent: 80);
        if (earlier.Length > 0) board.Wears(7, earlier);

        var plan = Plan(board);

        Assert.Equal(built, Built(plan, 81));
        Assert.Equal(!built, plan.Notes.Contains("#81 waits: its release #8 is blocked by #7 (1.3.0 has not cut its branch)"));
    }

    [Fact]
    public void AVersionWhoseTagExistsHasCutAndAnotherProductsVersionHoldsNothing()
    {
        var plan = Plan(new Fixture().Story(6, "Backlog", "release,area:clinic").Wears(6, "clinic/v1.0").Story(7, "Backlog", Release).Wears(7, M13).Tagged("shop/v1.3.0")
            .Story(8, "Backlog", Release).Wears(8, M20).Story(81, "Ready").Wears(81, M20));

        Assert.True(Built(plan, 81));
    }

    // The milestone alone is the plan: the later line waits for the earlier one though nobody filed its
    // release issue yet, and though its own has none either.
    [Theory]
    [InlineData(true, "#81 waits: its release #8 is blocked by the milestone `shop/v1.3` (1.3.0 has not cut its branch)")]
    [InlineData(false, "#81 waits: its milestone `shop/v2.0` is blocked by the milestone `shop/v1.3` (1.3.0 has not cut its branch)")]
    public void AStoryOfALaterMinorWaitsWhereOnlyTheEarlierMilestoneExists(bool filed, string note)
    {
        var board = new Fixture().Planned(M13).Planned("clinic/v1.0").Planned("Sprint 12").Story(81, "Ready").Wears(81, M20);
        if (filed) board.Story(8, "Backlog", Release).Wears(8, M20);

        var plan = Plan(board);

        Assert.False(Built(plan, 81));
        Assert.Contains(note, plan.Notes);
    }

    // The release of a story is the one of the milestone it wears, whatever its epic wears; one that wears
    // none is of its nearest ancestor that wears one.
    [Fact]
    public void AStoryBelongsToTheReleaseOfItsOwnMilestoneElseOfItsNearestAncestorThatWearsOne()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(3, "Ready")
            .Story(7, "Ready", Release, title: "Shop 1.3", blockers: [2]).Wears(7, M13).Story(8, "In-Progress", "release,area:shop,hand", title: "Shop 2.0", blockers: [3]).Wears(8, M20)
            .Story(50, "Backlog", subs: 2).Story(51, "Ready", parent: 50).Wears(51, M13).Story(52, "Ready", parent: 50)
            .Story(60, "Backlog", subs: 2).Wears(60, M20).Story(61, "Backlog", subs: 1, parent: 60).Story(62, "Ready", parent: 61).Story(63, "Ready", parent: 60).Wears(63, M13));

        Assert.Contains("#51 waits: its release #7 is blocked by #2", plan.Notes);
        Assert.True(Built(plan, 52));
        Assert.Contains("#62 waits: its release #8 is blocked by #3", plan.Notes);
        Assert.Contains("#63 waits: its release #7 is blocked by #2", plan.Notes);
        Assert.Contains("release #7 (Shop 1.3) waits for #51, #63, #2", plan.Notes);
    }

    // The stamp of a cut already made may be left open: it is no version still to come.
    [Fact]
    public void AnOpenMilestoneOfAPublishedVersionHoldsNothing()
    {
        var plan = Plan(new Fixture().Planned("shop/v1.3").Planned("shop/v1.4.2").Tagged("shop/v1.5.0").Story(80, "Ready").Wears(80, "shop/v1.3").Story(81, "Ready").Wears(81, M20)
            .Story(9, "Ready", Release).Wears(9, "shop/v2.1").Story(82, "Merged").Wears(82, "shop/v2.1"));

        Assert.True(Built(plan, 80));
        Assert.True(Built(plan, 81));
        Assert.Contains(plan.Items, i => i.Story == 9 && i.Kind == WorkKind.Release);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("shop/v1", StringComparison.Ordinal));
    }

    // A release's stories go with the epics' from its first one, the ones a level down too.
    [Fact]
    public void AReleasesStoriesLeadFromTheFirstOne()
    {
        var plan = Plan(new Fixture().Story(1, "Ready").Story(2, "Ready", parentPercent: 0, parent: 50).Story(50, "Backlog", subs: 1)
            .Story(8, "Backlog", Release).Wears(8, M20).Story(80, "Backlog", subs: 1).Wears(80, M20).Story(81, "Ready", parentPercent: 0, parent: 80).Story(82, "Ready").Wears(82, M20));

        var built = plan.Items.Where(i => i.Kind == WorkKind.Dev).ToList();
        Assert.Equal([81, 82, 1, 2], built.Select(i => i.Story!.Value));
        Assert.Equal(["epic", "epic", "rest", "rest"], built.Select(i => i.Tier));
    }
}
