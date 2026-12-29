// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// A story under a blocked epic is not built yet, nor one whose release another release blocks, nor — in
// a version's milestone — one an earlier line of the same product has not started its cut for. A release
// blocked by anything else waits to cut and holds no building. Its analysis goes on.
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

    // A blocker merged where a pin has not brought it holds a release's cut, never the building under the epic it
    // blocks: the story that adapts the product to the pin's bump may be one of them.
    [Fact]
    public void AStoryUnderAnEpicWhoseBlockerOnlyAwaitsThePinIsBuilt()
    {
        var plan = Plan(new Fixture().Story(2, "Merged", "area:stack").AwaitingPin(2).Story(5, "Backlog", subs: 1, blockers: [2]).Story(6, "Ready", parent: 5)
            .Story(7, "Ready", Release, title: "Shop 1.3", blockers: [2]).Wears(7, M13));

        Assert.True(Built(plan, 6));
        Assert.DoesNotContain("#6 waits: its epic #5 is blocked by #2", plan.Notes);
        Assert.Contains("release #7 (Shop 1.3) waits for #2", plan.Notes);
    }

    [Fact]
    public void AStoryTwoLevelsUnderABlockedEpicIsHeldToo()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(5, "Backlog", subs: 1, blockers: [2]).Story(51, "Backlog", subs: 1, parent: 5).Story(52, "Ready", parent: 51));

        Assert.False(Built(plan, 52));
        Assert.Contains("#52 waits: its epic #5 is blocked by #2", plan.Notes);
    }

    // The cut is of the default branch whole, so a release waits for whatever blocks it — a story of
    // another epic, one of its own milestone — while its milestone's stories are built all the same.
    [Fact]
    public void AReleaseBlockedByAnOrdinaryIssueHoldsItsCutAndNoBuildingOfItsMilestonesStories()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(8, "Ready", Release, title: "Shop 2.0", blockers: [2, 41]).Wears(8, M20).Story(41, "Ready").Wears(41, M20).Story(42, "Merged").Wears(42, M20)
            .Story(4, "Backlog", subs: 1).Wears(4, M20).Story(43, "Ready", parent: 4));

        Assert.True(Built(plan, 2));
        Assert.True(Built(plan, 41));
        Assert.True(Built(plan, 43));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("is blocked by", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Items, i => i.Story == 8 && i.Kind == WorkKind.Release);
        Assert.Contains("release #8 (Shop 2.0) waits for #4, #41, #2", plan.Notes);
    }

    // An epic of a release's milestone is an epic still: what blocks the epic holds what hangs from it.
    [Fact]
    public void AnEpicOfAReleasesMilestoneBlockedByAnythingHoldsItsOwnStories()
    {
        var plan = Plan(new Fixture().Story(2, "Ready").Story(8, "Backlog", Release).Wears(8, M20).Story(4, "Backlog", subs: 1, blockers: [2]).Wears(4, M20).Story(43, "Ready", parent: 4).Wears(43, M20)
            .Story(44, "Ready").Wears(44, M20));

        Assert.False(Built(plan, 43));
        Assert.True(Built(plan, 44));
        Assert.Contains("#43 waits: its epic #4 is blocked by #2", plan.Notes);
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
            .Story(7, "Backlog", Release, blockers: [2]).Wears(7, M13).Story(8, "Backlog", Release, blockers: [2]).Wears(8, M20).Story(81, "Ready").Wears(81, M20).Build());

        Assert.True(Built(plan, 6));
        Assert.True(Built(plan, 81));
    }

    // A release blocked by another release goes on that one's branch: its milestone's stories are not built
    // until that one's cut started; the blocked one's own cut waits for it to publish.
    [Theory]
    [InlineData("Ready", false, false)]
    [InlineData("In-Progress", false, true)]
    [InlineData("QA", true, true)]
    public void TheStoriesOfAReleaseBlockedByAnotherReleaseAreBuiltOnceThatOnesCutStarted(string stage, bool published, bool built)
    {
        var board = new Fixture().Story(7, stage, "release,area:clinic,hand").Story(8, "Backlog", Release, blockers: [7]).Wears(8, M20).Story(81, "Ready").Wears(81, M20)
            .Story(80, "Backlog", subs: 1).Wears(80, M20).Story(82, "Ready", parent: 80);
        if (published) board.ReleasePublished(7);

        var plan = Plan(board);

        Assert.Equal(built, Built(plan, 81));
        Assert.Equal(built, Built(plan, 82));
        Assert.Equal(!built, plan.Notes.Contains("#81 waits: its release #8 is blocked by the release #7, which has not cut its branch"));
        Assert.Equal(!built, plan.Notes.Contains("#82 waits: its release #8 is blocked by the release #7, which has not cut its branch"));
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

    // The milestone alone is the plan: the later line waits for the earlier one though nobody created its
    // release issue, which the note says, and though its own has none either.
    [Theory]
    [InlineData(true, "#81 waits: its release #8 is blocked by the milestone `shop/v1.3` (1.3.0 has not cut its branch: nobody has created its release issue)")]
    [InlineData(false, "#81 waits: its milestone `shop/v2.0` is blocked by the milestone `shop/v1.3` (1.3.0 has not cut its branch: nobody has created its release issue)")]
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
        var plan = Plan(new Fixture().Story(2, "Ready", "release,area:clinic,hand").Story(3, "Ready", "release,area:clinic,hand")
            .Story(7, "Ready", Release, title: "Shop 1.3", blockers: [2]).Wears(7, M13).Story(8, "In-Progress", "release,area:shop,hand", title: "Shop 2.0", blockers: [3]).Wears(8, M20)
            .Story(50, "Backlog", subs: 2).Story(51, "Ready", parent: 50).Wears(51, M13).Story(52, "Ready", parent: 50)
            .Story(60, "Backlog", subs: 2).Wears(60, M20).Story(61, "Backlog", subs: 1, parent: 60).Story(62, "Ready", parent: 61).Story(63, "Ready", parent: 60).Wears(63, M13));

        Assert.Contains("#51 waits: its release #7 is blocked by the release #2, which has not cut its branch", plan.Notes);
        Assert.True(Built(plan, 52));
        Assert.Contains("#62 waits: its release #8 is blocked by the release #3, which has not cut its branch", plan.Notes);
        Assert.Contains("#63 waits: its release #7 is blocked by the release #2, which has not cut its branch", plan.Notes);
        Assert.Contains("release #7 (Shop 1.3) waits for #51, #63, #2", plan.Notes);
    }

    // The stamp of a cut already made may be left open: it is no version still to come.
    [Fact]
    public void AnOpenMilestoneOfAPublishedVersionHoldsNothing()
    {
        var plan = Plan(new Fixture().Planned("shop/v1.3").Planned("shop/v1.4.2").Tagged("shop/v1.5.0").Line("shop/1.3", "1.3.0").Line("shop/1.4", "1.4.2").Story(80, "Ready").Wears(80, "shop/v1.3").Story(81, "Ready").Wears(81, M20)
            .Story(9, "Ready", Release).Wears(9, "shop/v2.1").Story(82, "Merged").Wears(82, "shop/v2.1"));

        Assert.True(Built(plan, 80));
        Assert.True(Built(plan, 81));
        Assert.Contains(plan.Items, i => i.Story == 9 && i.Kind == WorkKind.Release);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("shop/v1", StringComparison.Ordinal));
    }

    // Only `{a product's tag prefix}v{version}` reads as a version: a person's draft titled `1.0` is no
    // product's — not the default one's either, which the sample's Shop is — so it holds nothing, tiers
    // nothing, is no earlier line of anything, and the walk to the nearest ancestor that wears a version
    // passes over it.
    [Fact]
    public void AMilestoneTitledWithNoProductIsNoVersionAndAStoryThatWearsItHasNoRelease()
    {
        var plan = Plan(new Fixture().Planned("1.0").Planned("v1.0").Story(1, "Ready").Story(81, "Ready").Wears(81, "1.0").Story(7, "Backlog", Release).Wears(7, M13).Story(82, "Ready").Wears(82, M13)
            .Story(6, "Ready", "release,area:clinic,hand").Story(8, "Backlog", Release, blockers: [6]).Wears(8, M20)
            .Story(80, "Backlog", subs: 1).Wears(80, M20).Story(83, "Ready", parent: 80).Wears(83, "1.0")
            .Story(9, "Backlog", Release, title: "A draft").Wears(9, "1.0"));

        var built = plan.Items.Where(i => i.Kind == WorkKind.Dev).ToList();
        Assert.Equal([82, 1, 81], built.Select(i => i.Story!.Value));
        Assert.Equal(["epic", "rest", "rest"], built.Select(i => i.Tier));
        Assert.Contains("#83 waits: its release #8 is blocked by the release #6, which has not cut its branch", plan.Notes);
        Assert.Contains("release #9 (A draft): its milestone `1.0` reads as no version of Shop (`shop/v1.3`, `shop/v1.3.0`) — no release job takes it until a person fixes it", plan.Notes);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("#81 waits", StringComparison.Ordinal) || n.Contains("#82 waits", StringComparison.Ordinal));
    }

    // A release's stories go with the epics' from its first one, the ones a level down too — those of a
    // version's open milestone, whether anybody created its release issue yet or not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReleasesStoriesLeadFromTheFirstOne(bool sent)
    {
        var board = new Fixture().Story(1, "Ready").Story(2, "Ready", parentPercent: 0, parent: 50).Story(50, "Backlog", subs: 1)
            .Story(80, "Backlog", subs: 1).Wears(80, M20).Story(81, "Ready", parentPercent: 0, parent: 80).Story(82, "Ready").Wears(82, M20);
        var plan = Plan(sent ? board.Story(8, "Backlog", Release).Wears(8, M20) : board);

        var built = plan.Items.Where(i => i.Kind == WorkKind.Dev).ToList();
        Assert.Equal([81, 82, 1, 2], built.Select(i => i.Story!.Value));
        Assert.Equal(["epic", "epic", "rest", "rest"], built.Select(i => i.Tier));
    }
}
