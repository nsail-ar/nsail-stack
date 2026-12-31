// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// Stories that wait for each other in a circle — by a blocker, an epic's part or a version built after another —
// are said once, together, and nothing that only waits is.
public partial class ReleaseIssueTests
{
    static IEnumerable<string> Circles(Plan plan)
    {
        return plan.Notes.Where(n => n.StartsWith("a ring of waits", StringComparison.Ordinal));
    }

    [Fact]
    public void StoriesThatBlockEachOtherAreOneRingAndWhatOnlyWaitsForThemIsNoPart()
    {
        var plan = Plan(new Fixture().Story(4, "Ready", blockers: [98]).Story(66, "Ready", blockers: [4]).Story(98, "Backlog", blockers: [66]).Story(99, "Backlog", blockers: [98]));

        Assert.Equal("a ring of waits: #4 waits for #98, #98 waits for #66, #66 waits for #4 — none of them can start until a person takes one of these waits off", Assert.Single(Circles(plan)));
    }

    // A story of the version that goes first blocked by one of the version after it, which is not built until the first cuts.
    [Theory]
    [InlineData(true, "#7 waits for #41, #41 waits for #82, #82 waits for #7")]
    [InlineData(false, "#41 waits for #82, #82 waits for #41")]
    public void AStoryBlockedByOneOfALaterVersionIsARingThroughTheVersions(bool sent, string ring)
    {
        var board = new Fixture().Story(41, "Ready", blockers: [82]).Wears(41, M13).Story(8, "Backlog", Release).Wears(8, M20).Story(82, "Ready").Wears(82, M20);
        var plan = Plan(sent ? board.Story(7, "Backlog", Release).Wears(7, M13) : board);

        Assert.StartsWith($"a ring of waits: {ring} — ", Assert.Single(Circles(plan)));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("#82 waits:", StringComparison.Ordinal));
    }

    // The other way round is the versions' own order, and a version that cut its branch holds the later one no more.
    [Fact]
    public void AStoryBlockedByOneOfAnEarlierVersionIsNoRingNorIsAVersionThatHasCut()
    {
        Assert.Empty(Circles(Plan(new Fixture().Story(41, "Ready").Wears(41, M13).Story(7, "Backlog", Release).Wears(7, M13).Story(8, "Backlog", Release).Wears(8, M20).Story(82, "Ready", blockers: [41]).Wears(82, M20))));
        Assert.Empty(Circles(Plan(new Fixture().Story(41, "Ready", blockers: [82]).Wears(41, M13).Story(7, "In-Progress", Release).Wears(7, M13).Story(8, "Backlog", Release).Wears(8, M20).Story(82, "Ready").Wears(82, M20))));
    }

    // A bug starts whatever its version waits for.
    [Fact]
    public void ABugOfALaterVersionWaitsForNoEarlierOneAndClosesNoRing()
    {
        Assert.Empty(Circles(Plan(new Fixture().Story(41, "Ready", blockers: [82]).Wears(41, M13).Story(8, "Backlog", Release).Wears(8, M20).Story(82, "Ready", "bug").Wears(82, M20))));
    }

    [Fact]
    public void AnEpicBlockedByAStoryThatWaitsForOneOfItsPartsIsARing()
    {
        var plan = Plan(new Fixture().Story(2, "Ready", blockers: [6]).Story(5, "Backlog", subs: 1, blockers: [2]).Story(6, "Ready", parent: 5));

        Assert.StartsWith("a ring of waits: #2 waits for #6, #6 waits for #2 — ", Assert.Single(Circles(plan)));
    }

    // A blocker that landed holds nothing, nor does a link a started story still wears above it.
    [Fact]
    public void ABlockerThatLandedClosesNoRing()
    {
        Assert.Empty(Circles(Plan(new Fixture().Story(2, "Ready", blockers: [6]).Story(6, "Merged", blockers: [2]))));
    }
}
