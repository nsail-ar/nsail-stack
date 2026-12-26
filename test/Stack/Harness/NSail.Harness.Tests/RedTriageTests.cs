// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Hosting;
using NSail.Harness.Jobs;
using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// A release red is sorted one failed test at a time: obvious (the test is stale, and the sentence of the
// change that says so is quoted), complex (the culprit is reverted) or none (the cut's commits are
// halved). An obvious fix touches only test projects, and the andon counts down two hours to its cap.
public class RedTriageTests
{
    const string Culprit = "0123456789abcdef0123456789abcdef01234567";

    static readonly string[] Failed = ["Shop.E2E.KeyCapTests.SaveShowsNoKeyCap", "Shop.E2E.TabTitleTests.ScreenWithNoTitle"];

    static readonly Markers Marks = new("review", ["fleet"]);

    static StoryComment Said(string body, string author = "harness", int minutesAgo = 0)
    {
        return new StoryComment(DateTimeOffset.UtcNow.AddMinutes(-minutesAgo), body, author);
    }

    [Fact]
    public void EveryFailedTestIsSortedAndTheRedIsComplexWhenOneIs()
    {
        var (triage, refused) = RedTriage.Read($"""
            Shop.E2E.KeyCapTests.SaveShowsNoKeyCap obvious "a key cap is drawn only where the page asks for one"
            Shop.E2E.TabTitleTests.ScreenWithNoTitle complex {Culprit[..8]}
            """, Failed);

        Assert.Null(refused);
        Assert.Equal(RedTriage.Complex, triage!.Kind);
        Assert.Equal("\"a key cap is drawn only where the page asks for one\"", triage.Tests[0].Said);
        Assert.Equal([Culprit[..8]], triage.Culprits);
    }

    [Fact]
    public void TheRedIsObviousOnlyWhenEveryTestIs()
    {
        var all = RedTriage.Read(string.Join('\n', Failed.Select(f => $"{f} obvious \"the route is /settings/templates now\"")), Failed).Triage!;
        var one = RedTriage.Read($"{Failed[0]} obvious \"said\"\n{Failed[1]} none", Failed).Triage!;

        Assert.Equal(RedTriage.Obvious, all.Kind);
        Assert.Equal(RedTriage.None, one.Kind);
        Assert.Empty(one.Culprits);
    }

    [Theory]
    [InlineData("Shop.E2E.KeyCapTests.SaveShowsNoKeyCap obvious", "quotes no sentence")]
    [InlineData("Shop.E2E.KeyCapTests.SaveShowsNoKeyCap complex HEAD~1", "names no culprit")]
    [InlineData("Shop.E2E.KeyCapTests.SaveShowsNoKeyCap flaky", "not obvious, complex or none")]
    [InlineData("Shop.E2E.Other.Test none", "no failed test")]
    [InlineData("Shop.E2E.KeyCapTests.SaveShowsNoKeyCap none", "ScreenWithNoTitle` is not sorted")]
    [InlineData("Shop.E2E.KeyCapTests.SaveShowsNoKeyCap none\nShop.E2E.KeyCapTests.SaveShowsNoKeyCap none\nShop.E2E.TabTitleTests.ScreenWithNoTitle none", "sorted twice")]
    public void ASortTheHarnessCannotActOnIsRefusedWithItsReason(string written, string why)
    {
        var (triage, refused) = RedTriage.Read(written, Failed);

        Assert.Null(triage);
        Assert.Contains(why, refused, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMarkerCarriesTheSortAndOnlyTheFleetsWordIsRead()
    {
        var triage = new Triage([new TriagedTest(Failed[0], RedTriage.Obvious, Said: "the notes say \"a key cap | is drawn > only where asked\" -->"), new TriagedTest(Failed[1], RedTriage.Complex, Culprit: Culprit)]);
        var marker = RedTriage.Marker(triage);
        bool Trusted(StoryComment c)
        {
            return Marks.Wrote(c, "harness");
        }

        var own = RedTriage.Of([Said($"Sorted.\n\n{marker}")], Trusted);
        var fleet = RedTriage.Of([Said(marker, author: "fleet")], Trusted);
        var forged = RedTriage.Of([Said(marker, author: "mallory")], Trusted);
        var quoted = RedTriage.Of([Said($"The marker is `{marker}`.")], Trusted);
        var newest = RedTriage.Of([Said(marker, minutesAgo: 30), Said($"<!-- harness:triage {Failed[0]}=none|{Failed[1]}=none -->", minutesAgo: 1)], Trusted);

        Assert.Equal(RedTriage.Complex, own!.Kind);
        Assert.Equal([Culprit], own.Culprits);
        Assert.Equal([RedTriage.Obvious, RedTriage.Complex], own.Tests.Select(t => t.Kind));
        Assert.Equal(triage.Tests[0].Said, own.Tests[0].Said);
        Assert.NotNull(fleet);
        Assert.Null(forged);
        Assert.Null(quoted);
        Assert.Equal(RedTriage.None, newest!.Kind);
        Assert.DoesNotContain("harness:triage", Markers.StripStory($"ready\n{marker}"));
    }

    [Theory]
    [InlineData(true, "test/Apps/Shop/NSail.Shop.E2E/KeyCapTests.cs")]
    [InlineData(true, "test/Stack/Harness/NSail.Harness.Tests/RedTriageTests.cs", "tests/fixtures/a.json")]
    [InlineData(true, "src/Kits/Shop/NSail.Shop.WebApi.Tests/OrderTests.cs")]
    [InlineData(false, "test/Apps/Shop/NSail.Shop.E2E/KeyCapTests.cs", "src/Apps/Shop/NSail.Shop.Web/Pages/Save.razor")]
    [InlineData(false, "NSail.Tests.props")]
    [InlineData(false, "src/Kits/Shop/NSail.Shop.WebApi/Tests.cs")]
    [InlineData(false)]
    public void AnObviousFixTouchesOnlyTestProjects(bool testOnly, params string[] files)
    {
        Assert.Equal(testOnly, RedTriage.TestOnly(files));
    }

    [Fact]
    public void TheAndonCountsDownTwoHoursFromTheRed()
    {
        var filed = DateTimeOffset.UtcNow.AddMinutes(-48);
        var story = new Issue(1, "Regression red on main (Shop)", new HashSet<string>(), "Ready", 0, [], -1, false, 0, 0) { CreatedAt = filed.AddHours(-5) };

        var andon = ReleaseAndon.Of("Shop", story, filed);

        Assert.Equal(filed + TimeSpan.FromHours(2), andon.RevertsAt);
        Assert.Contains("reverts the culprit and cuts in 1 h", PlanPage.Cap(Options, andon, DateTimeOffset.UtcNow), StringComparison.Ordinal);
        Assert.Contains("Past its two hours", PlanPage.Cap(Options, andon, filed.AddHours(3)), StringComparison.Ordinal);
        Assert.Equal("", PlanPage.Cap(Options, andon with { RevertsAt = null }, DateTimeOffset.UtcNow));
    }

    static readonly HarnessOptions Options = new() { Repositories = [new RepositoryOptions { Name = "acme/app" }] };

    [Fact]
    public void PastItsTwoHoursTheAndonSaysThePrItWaitsForAndNoRevert()
    {
        var lit = DateTimeOffset.UtcNow.AddHours(-3);
        Issue Red(string stage)
        {
            return new(1, "Regression red on main (Shop)", new HashSet<string>(), stage, 0, [], -1, false, 0, 0) { CreatedAt = lit };
        }

        var andon = ReleaseAndon.Of("Shop", Red(Stages.Review), lit, "PR #38");
        var html = new System.Text.StringBuilder();
        PlanPage.Banner(html, Options, [andon], null, DateTimeOffset.UtcNow);

        Assert.Contains("it waits for PR <a href=\"https://github.com/acme/app/issues/38\">#38</a>", html.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("reverts the culprit", html.ToString(), StringComparison.Ordinal);
        // Before them the countdown stands: the PR may yet go red.
        Assert.Contains("reverts the culprit and cuts in", PlanPage.Cap(Options, andon, lit.AddHours(1)), StringComparison.Ordinal);
        Assert.Null(ReleaseAndon.Of("Shop", Red(Stages.Merged), lit, "PR #38").AwaitsPr);
    }

    [Fact]
    public void AMergedFixOrAnUnreadRedCountsNothingDown()
    {
        var lit = DateTimeOffset.UtcNow.AddHours(-3);
        Issue Red(string stage)
        {
            return new(1, "Regression red on main (Shop)", new HashSet<string>(), stage, 0, [], -1, false, 0, 0) { CreatedAt = lit };
        }

        Assert.Null(ReleaseAndon.Of("Shop", Red(Stages.Merged), lit).RevertsAt);
        Assert.Null(ReleaseAndon.Of("Shop", Red(Stages.Ready)).RevertsAt);
    }

    [Fact]
    public void AHalvedRedWaitsForTheCut()
    {
        var story = new Issue(1, "Regression red on main (Shop)", new HashSet<string> { Labels.Halving }, Stages.Ready, 0, [], -1, false, 0, 0);

        var andon = ReleaseAndon.Of("Shop", story);

        Assert.Equal(Andon.Cut, andon.Wait);
        Assert.Equal(Labels.Halving, Planner.HoldOf(story, new PlannerOptions()));
    }

    [Fact]
    public void CulpritsAreRevertedNewestFirst()
    {
        string[] history = ["c3", "c2", "c1"];

        Assert.Equal(["c3", "c1", "gone"], CulpritRevert.Newest(["c1", "gone", "c3"], history));
    }

    [Fact]
    public void TheRevertsHeadIsTheHarnesssWordAndNobodyElses()
    {
        var said = Said($"Complex.\n{Markers.Revert(Culprit)}");

        Assert.True(Marks.Says(said, Markers.Revert(Culprit), "harness"));
        Assert.False(Marks.Says(said with { Author = "mallory" }, Markers.Revert(Culprit), "harness"));
        Assert.DoesNotContain("harness:revert", Markers.StripStory(said.Body));
    }
}
