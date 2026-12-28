// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Hosting;
using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

// The status page shows a few rows of the plan and of what it holds; /plan has all of it, searched and
// a page at a time, so a long queue stays readable.
public class PlanPageTests
{
    readonly HarnessOptions _options = new() { Repositories = [new RepositoryOptions { Name = "acme/app" }] };

    static Plan PlanOf(int items, params string[] notes)
    {
        var work = Enumerable.Range(1, items)
            .Select(n => new WorkItem(WorkKind.Dev, n, null, n % 2 == 0 ? "qa" : "rest", "rest"))
            .ToList();
        return new Plan(work, [], notes);
    }

    static int CountRows(string html)
    {
        return html.Split("<td><span class=b>").Length - 1;
    }

    [Fact]
    public void APinRedPastADaySaysSoWithTheStoriesItWaitsOnAndAYoungerOneDoesNot()
    {
        var now = DateTimeOffset.Parse("2026-12-22T12:00:00Z");
        var html = new System.Text.StringBuilder();

        PlanPage.HeldPins(html, _options, [new HeldPin(4810, "0.1.1655", now.AddHours(-30), [90, 712]), new HeldPin(4811, "0.1.1700", now.AddHours(-3), [91])], now);

        var page = html.ToString();
        Assert.Contains("Pin to 0.1.1655 red", page);
        Assert.Contains("/issues/4810", page);
        Assert.Contains("/issues/90", page);
        Assert.Contains("/issues/712", page);
        Assert.DoesNotContain("0.1.1700", page);
    }

    // AC4: a tenant that has not taken a build its walks need for a day is among what waits for a person.
    [Fact]
    public void ATenantLatePastADayIsShownAndAYoungerOneIsNot()
    {
        var now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
        var html = new System.Text.StringBuilder();

        PlanPage.AwaitedBuilds(html,
        [
            new AwaitedBuild("Optical", "test.optical.example", "optical/v0.9.2", null, "optical/v0.9.4", now.AddHours(-38), 4, 0),
            new AwaitedBuild("Clinic", "test.clinic.example", null, "it did not answer", "clinic/v2.0.0", now.AddHours(-3), 1, 0),
        ], now);

        var page = html.ToString();
        Assert.Contains("test.optical.example has not taken optical/v0.9.4", page);
        Assert.Contains("It runs optical/v0.9.2; 4 stories wait for its walk.", page);
        Assert.DoesNotContain("clinic", page);
    }

    [Fact]
    public void TheStatusPageShowsTenPlanRowsAndCountsTheRest()
    {
        var html = new System.Text.StringBuilder();

        PlanPage.Summary(html, _options, PlanOf(60));

        var page = html.ToString();
        Assert.Equal(10, CountRows(page));
        Assert.Contains("Plan (60)", page);
        Assert.Contains("and 50 more: 25 rest · 25 qa", page);
        Assert.Contains("href=\"/plan\"", page);
    }

    [Fact]
    public void TheHeldStoriesReadAsOneLinePerStage()
    {
        var notes = Enumerable.Range(1, 17).Select(n => $"#{n}: stalled in QA, not Analyze — a hand moves it").Append("#99: locked").ToArray();

        var held = PlanPage.Held(notes);

        Assert.Equal(2, held.Count);
        Assert.Contains("#99: locked", held);
        Assert.Contains(held, line => line.StartsWith("17 stalled in QA", StringComparison.Ordinal) && line.Contains("and 7 more"));
    }

    [Fact]
    public void AHeldStoryAnotherMachineLockedReadsTheMachineTheJobAndTheRenewalBeforeItsRuling()
    {
        var renewed = new DateTimeOffset(2026, 12, 23, 14, 2, 0, TimeSpan.Zero);
        var board = BoardViews.Of(new Fixture()
            .Story(6441, "Review", labels: "ruling,screened")
            .HeldBy(6441, "box2", "gate-6441", renewed)
            .Story(6443, "Ready", labels: "ruling")
            .Build());
        var html = new System.Text.StringBuilder();

        PlanPage.Summary(html, _options, PlanOf(0, "#7: stalled in QA, not Analyze — a hand moves it"), board);

        var page = html.ToString();
        Assert.Contains("Held (3)", page);
        Assert.Contains($"#6441</a>: locked by box2&#39;s gate-6441, renewed {StatusPage.Local(renewed):HH:mm} — then `ruling`", page);
        Assert.True(page.IndexOf("locked by", StringComparison.Ordinal) < page.IndexOf("stalled in QA", StringComparison.Ordinal));
        Assert.Contains("`ruling` (1): <a href=", page);
        Assert.Contains("/issues/6443", page);
    }

    [Fact]
    public void OnlyTheAndonThatStandsStillSaysSoWithItsOwnSinceAndOneAJobLockedNamesTheJob()
    {
        var now = new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.Zero);
        var renewed = now.AddMinutes(-4);
        Andon[] lit =
        [
            new("Shop", 1, null, "the cut: the fix of #1 merged"),
            new("Books", 2, null, "a hand: #2 wears `hand`"),
            new("Planner", 3, null, "a hand: #3 wears `hand`"),
            new("Site", 4, null, "the analysis of #4"),
        ];
        StandingAndon[] stands = [new("Books", 2, now.AddHours(-1)), new("Planner", 3, now.AddMinutes(-5))];
        var hands = new Dictionary<int, HeldLock> { [1] = new("box2", "1228113000-release-shop", renewed) };
        var html = new System.Text.StringBuilder();

        PlanPage.Banner(html, _options, lit, stands, now, hands);

        var banners = html.ToString().Split("<b>Release andon — ")[1..];
        Assert.Equal(4, banners.Length);
        Assert.DoesNotContain("Standing still", banners[0]);
        Assert.Contains($"#1</a>: locked by box2&#39;s 1228113000-release-shop, renewed {StatusPage.Local(renewed):HH:mm}", banners[0]);
        Assert.Contains($"Standing still since {StatusPage.Local(now.AddHours(-1)):HH:mm}", banners[1]);
        Assert.DoesNotContain("locked by", banners[1]);
        Assert.DoesNotContain("Standing still", banners[2]);
        Assert.DoesNotContain("Standing still", banners[3]);
        Assert.DoesNotContain("locked by", banners[3]);
    }

    // Every hold a person owns is a line naming its stories, after the locked ones and before the plan's
    // notes; a story another line already names for that hold is not named again.
    [Fact]
    public void EachHoldIsOneLineOfItsStoriesAheadOfTheNotesAndNoStoryTwice()
    {
        var board = BoardViews.Of(new Fixture()
            .Story(1, "Ready", labels: "hand")
            .Story(2, "Review", labels: "hand,blocked")
            .Story(3, "Backlog", labels: "blocked")
            .Story(4, "QA", labels: "stalled")
            .Story(5, "QA", labels: "stalled,unwalkable")
            .Story(6, "Ready", labels: "ruling")
            .HeldBy(6, "box2", "dev-6")
            .Story(7, "Ready")
            .Build());

        var lines = PlanPage.Holds(_options, board, ["#4: stalled in QA, not Analyze — a hand moves it", "#2: PR #20 waits — its story wears `hand`", "#6</a>: locked by box2 — then `ruling`"]);

        Assert.Equal(["`blocked` (2): #2 #3", "`stalled` (1): #5", "`hand` (1): #1", "`unwalkable` (1): #5"], lines.Select(l => System.Text.RegularExpressions.Regex.Replace(l, "<[^>]+>", "")));
        var html = new System.Text.StringBuilder();
        PlanPage.Summary(html, _options, PlanOf(0, "a note of the plan"), board);
        var page = html.ToString();
        Assert.True(page.IndexOf("`hand` (", StringComparison.Ordinal) < page.IndexOf("a note of the plan", StringComparison.Ordinal));
        Assert.True(page.IndexOf("locked by", StringComparison.Ordinal) < page.IndexOf("`blocked` (", StringComparison.Ordinal));
    }

    [Fact]
    public void AStoryHeldForAHandIsNamedOnceByItsNote()
    {
        var snapshot = new Fixture().Story(6719, "Analyze", labels: "stalled").Build() with { HandHeld = new HashSet<int> { 6719 } };
        var html = new System.Text.StringBuilder();

        PlanPage.Summary(html, _options, SampleWorkers.Plan(snapshot), BoardViews.Of(snapshot));

        var page = html.ToString();
        Assert.Contains("Held (1)", page);
        Assert.Contains("held for a hand, until one lifts `stalled`", page);
        Assert.DoesNotContain("`stalled` (", page);
    }

    // Another repository's PR may carry a story's number; it does not name the story.
    [Fact]
    public void APrOfAHeldStorysNumberDoesNotNameTheStory()
    {
        var board = BoardViews.Of(new Fixture().Story(142, "Ready", labels: "hand").Build());

        Assert.Single(PlanPage.Holds(_options, board, ["#7: framework PR #142 waits — its story wears `hand`"]));
    }

    // The stalled notes fold into one line that names the first few; the rest are not said again as a hold.
    [Fact]
    public void AStalledStoryTheFoldedLineLeavesOutIsNotSaidAgainByItsHold()
    {
        var f = new Fixture();
        var stories = Enumerable.Range(1, 12).ToList();
        foreach (var n in stories) f.Story(n, "QA", labels: "stalled");
        var html = new System.Text.StringBuilder();

        PlanPage.Summary(html, _options, PlanOf(0, [.. stories.Select(n => $"#{n}: stalled in QA, not Analyze — a hand moves it")]), BoardViews.Of(f.Build()));

        Assert.Contains("12 stalled in QA", html.ToString());
        Assert.DoesNotContain("`stalled` (", html.ToString());
    }

    [Fact]
    public void ThePlanPagePagesTwentyFiveAtATimeAndClampsThePage()
    {
        var plan = PlanOf(60);

        var first = PlanPage.List(_options, plan, null, null, null, null);
        var last = PlanPage.List(_options, plan, null, null, 99, null);

        Assert.Equal(25, CountRows(first));
        Assert.Contains("page 1 of 3", first);
        Assert.Contains("page 3 of 3", last);
        Assert.Equal(10, CountRows(last));
    }

    [Fact]
    public void ThePlanPageSearchesTheWorkAndFiltersByTier()
    {
        var plan = PlanOf(60);

        var byStory = PlanPage.List(_options, plan, "#42", null, null, null);
        var byTier = PlanPage.List(_options, plan, null, "qa", null, null);
        var none = PlanPage.List(_options, plan, "nothing like this", null, null, null);

        Assert.Equal(1, CountRows(byStory));
        Assert.Contains("1 item<", byStory);
        Assert.Contains("30 items", byTier);
        Assert.Contains("Nothing in the plan matches.", none);
    }

    [Fact]
    public void TheHeldNotesPageOnTheirOwnAndAreSearched()
    {
        var notes = Enumerable.Range(1, 60).Select(n => $"#{n}: stalled in QA, not Analyze").ToArray();
        var plan = PlanOf(3, notes);

        var second = PlanPage.List(_options, plan, null, null, null, 2);
        var found = PlanPage.List(_options, plan, "#37:", null, null, null);

        Assert.Contains("page 2 of 3", second);
        Assert.Contains("1 note<", found);
        Assert.Contains("#37", found);
    }

    [Fact]
    public void WithoutAPassThePlanPageSaysSo()
    {
        Assert.Contains("No pass has run yet.", PlanPage.List(_options, null, null, null, null, null));
    }
}
