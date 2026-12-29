// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Messaging.Runtime.Validation;
using NSail.Harness.Planning;

namespace NSail.Harness.Tests;

public class PlannerTests
{
    [Fact]
    public void EveryTiersRankIsALeaseTheApiAccepts()
    {
        foreach (var rank in Planner.Ranks.Values.Append(Planner.Rank("rest")))
        {
            var problem = MessageValidator.Validate(new AcquireBuildLease { Holder = "dev-5413", Rank = rank, Pid = 4242 });

            Assert.True(problem is null, $"rank {rank}: {string.Join("; ", problem?.Issues.Select(i => i.Message) ?? [])}");
        }
    }

    static List<string> Lines(Fixture f)
    {
        return SampleWorkers.Plan(f.Build()).Items.Select(i => i.ToString()).ToList();
    }

    [Fact]
    public void TheOrderIsFinishingBeforeStarting()
    {
        var f = new Fixture()
            .Story(10, "Ready")                                  // rest
            .Story(11, "Ready", "p1")                            // p1
            .Story(12, "Analyze")                                // analyze
            .Story(13, "Analyze", "stalled")                     // stalled
            .Story(14, "In-Progress").Pr(14, 140)                // review (green, unread)
            .Story(15, "In-Progress").Pr(15, 150, CiState.Red)   // round
            .Story(16, "Merged", title: "CI red on main: X (Shop)").Release(16)
            .Story(17, "Ready", parentPercent: 50, parent: 1);   // epic

        // p1 work goes first in every worker: the p1 story is ahead of every review and analysis.
        Assert.Equal(
        [
            "release shop (the red fix #16 merged)",
            "dev #11 (p1)",
            "review PR #140 (story #14)",
            "dev #15 (round (PR #150: CI red))",
            "analyze #13 (stalled)",
            "analyze #12 (analyze)",
            "dev #17 (epic)",
            "dev #10 (rest)",
        ], Lines(f));
    }

    // The word the planner reads off the thread: findings at the head are a round's; a builder's answer
    // in words after them sends the same head back to its reviewer.
    [Fact]
    public void AHeadWhoseFindingsItsBuilderAnsweredInWordsIsReviewedAgain()
    {
        const string head = "abcdef1234567890";
        var markers = new Markers("harness:review");
        List<string> thread = [$"1. no EXPLAIN\n\n<!-- harness:review:findings:{head} -->"];

        Assert.Equal(["dev #14 (round (PR #140 read findings at abcdef12))"], Lines(new Fixture().Story(14, "Ready").Pr(14, 140, word: markers.ReviewAt(thread, head))));

        thread.Add($"The EXPLAIN.\n\n— Gru\n<!-- harness:review:answered:{head} -->");
        Assert.Equal(["review PR #140 (story #14)"], Lines(new Fixture().Story(14, "In-Progress").Pr(14, 140, word: markers.ReviewAt(thread, head))));
    }

    [Fact]
    public void APinPrOfAMergedStoryIsReviewed()
    {
        // A Stack story is Merged once its framework PR lands; its pin PR here is still open.
        var f = new Fixture().Story(2246, "Merged").Pr(2246, 2669);

        Assert.Equal(["review PR #2669 (story #2246)"], Lines(f));
    }

    [Fact]
    public void AStalledStoryInReadyGoesToAnalyzeForTheAnalyst()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(2673, "Ready", "stalled").Pr(2673, 2815, CiState.Red).Build());

        Assert.Contains(plan.Chores, c => c is { Kind: ChoreKind.MoveStage, Story: 2673, Value: "Analyze" });
        Assert.Equal(["analyze #2673 (stalled)"], plan.Items.Select(i => i.ToString()));
    }

    [Theory]
    [InlineData("Ready", false)]
    [InlineData("In-Progress", false)]
    [InlineData("Review", true)]
    [InlineData("Analyze", false)]
    public void AStoryHeldForAHandIsNotPlannedAndSaidOnce(string stage, bool pr)
    {
        var f = new Fixture().Story(5, stage, "stalled");
        if (pr) f.Pr(5, 50, CiState.Red);

        var plan = SampleWorkers.Plan(f.Build() with { HandHeld = new HashSet<int> { 5 }, UnjudgedFixes = new HashSet<int> { 5 } });

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Chores);
        Assert.Equal("#5: held for a hand, until one lifts `stalled`", Assert.Single(plan.Notes, n => n.Contains("#5", StringComparison.Ordinal)));
    }

    // The job refuses each of them, whatever its worker's filter leaves in.
    [Theory]
    [InlineData("ruling")]
    [InlineData("hand")]
    [InlineData("blocked")]
    [InlineData("unwalkable")]
    public void AStalledStoryUnderAnotherHoldIsNotPlanned(string hold)
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(5, "Analyze", $"stalled,{hold}").Build());

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Chores);
    }

    [Fact]
    public void AStalledStoryUnderALockWaitsForIt()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(5, "Ready", "stalled,claimed").Flying(dev: [5]).Build());

        Assert.Empty(plan.Items);
        Assert.Empty(plan.Chores);
    }

    [Fact]
    public void AStalledStoryOutsideTheStoryStagesIsAHandsAndSaidOutLoud()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(5, "Released", "stalled").Build());

        Assert.Empty(plan.Items);
        Assert.Contains(plan.Notes, n => n.Contains("#5"));
    }

    // A story stands in QA only while it is walked: one a dead walk left there is no hand's, the next walk takes it.
    [Fact]
    public void AStoryLeftInQaIsNotSaidToBeAHands()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(6, "QA").Story(7, "QA", "ruling").Build());

        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("#6:", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("#7:", StringComparison.Ordinal));
    }

    [Fact]
    public void AStackPrGreenAndUnreadPastItsReviewsLimitIsSaidOutLoud()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(8, "In-Progress").Pr(8, 174, repo: Fixture.Stack, greenFor: TimeSpan.FromMinutes(61)).Build());

        Assert.Contains(plan.Notes, n => n.StartsWith("#8: framework PR #174 green and unread", StringComparison.Ordinal));
    }

    [Fact]
    public void AStackPrGreenForLessThanItsReviewsLimitIsNotSaid()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(8, "In-Progress").Pr(8, 174, repo: Fixture.Stack, greenFor: TimeSpan.FromMinutes(59)).Build());

        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("#8:", StringComparison.Ordinal));
    }

    [Fact]
    public void AStackPrOfAStoryAHandHoldsIsSaidByItsHoldNotAsUnread()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(8, "In-Progress", "hand").Pr(8, 142, repo: Fixture.Stack, greenFor: TimeSpan.FromMinutes(61)).Build());

        Assert.Equal("#8: framework PR #142 waits — its story wears `hand`", Assert.Single(plan.Notes, n => n.StartsWith("#8:", StringComparison.Ordinal)));
    }

    [Fact]
    public void AHomePrGreenAndUnreadIsReviewedHereNotSaid()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(8, "In-Progress").Pr(8, 140, greenFor: TimeSpan.FromMinutes(61)).Build());

        Assert.Equal(["review PR #140 (story #8)"], plan.Items.Select(i => i.ToString()));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("#8:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ruling")]
    [InlineData("blocked")]
    [InlineData("hand")]
    [InlineData("claimed")]
    [InlineData("review")]
    [InlineData("analyzing")]
    [InlineData("walking")]
    public void AHeldStoryIsNotTaken(string hold)
    {
        Assert.Empty(Lines(new Fixture().Story(1, "Ready", hold).LockAge(1, hold, TimeSpan.FromMinutes(1))));
    }

    [Fact]
    public void AStoryForADriverNoHarnessHereRunsIsHeld()
    {
        Assert.Empty(SampleWorkers.Plan(new Fixture().Story(1, "Ready", "codex:gpt-5").Build(), new PlannerOptions { UnrunnableDrivers = ["codex"] }).Items);
        Assert.Single(Lines(new Fixture().Story(1, "Ready", "codex:gpt-5")));
    }

    // Its lock ref stands while its harness renews it: a claim of six hours stays, and nothing starts.
    [Fact]
    public void AClaimWhoseLockAnotherMachineHoldsStaysHoweverOldAndNothingStartsOnIt()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "In-Progress", "claimed").LockAge(7, "claimed", TimeSpan.FromHours(6)).HeldBy(7, "ozarg144").Build());

        Assert.DoesNotContain(plan.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 7 });
        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
    }

    [Fact]
    public void AStaleClaimComesOffAndTheStoryIsTakenAgain()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "claimed").LockAge(7, "claimed", TimeSpan.FromMinutes(11)).Build());

        Assert.Contains(plan.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 7, Value: "claimed" });
        Assert.Equal(["dev #7 (rest)"], plan.Items.Select(i => i.ToString()));
    }

    [Fact]
    public void AllowProtectedLiftsTheScreensRulingAndTheStoryIsTaken()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "ruling,screened,allow-protected").Build());

        Assert.Contains(plan.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 7, Value: "ruling" });
        Assert.Contains(plan.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 7, Value: "screened" });
        Assert.Equal(["dev #7 (rest)"], plan.Items.Select(i => i.ToString()));
    }

    [Fact]
    public void AllowProtectedLeavesARulingTheScreenDidNotSet()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "ruling,allow-protected").Build());

        Assert.Empty(plan.Chores);
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void TheScreensRulingWaitsForAllowProtected()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "ruling,screened").Build());

        Assert.Empty(plan.Chores);
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void AScreenedMarkWithItsRulingLiftedComesOff()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "screened").Build());

        Assert.Contains(plan.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 7, Value: "screened" });
        Assert.Equal(["dev #7 (rest)"], plan.Items.Select(i => i.ToString()));
    }

    [Fact]
    public void AFreshClaimStays()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "claimed").LockAge(7, "claimed", TimeSpan.FromMinutes(5)).Build());

        Assert.Empty(plan.Chores);
        Assert.Empty(plan.Items);
    }


    [Fact]
    public void AStaleReviewLockComesOffWhenNoReviewRunsOnItsPrs()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(8, "In-Progress", "review").Pr(8, 80).LockAge(8, "review", TimeSpan.FromMinutes(20)).Build());

        Assert.Contains(plan.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 8, Value: "review" });
        Assert.Equal(["review PR #80 (story #8)"], plan.Items.Select(i => i.ToString()));
    }

    [Fact]
    public void APendingPrWaitsAndHoldsItsStory()
    {
        Assert.Empty(Lines(new Fixture().Story(3, "In-Progress").Pr(3, 30, CiState.Pending)));
    }

    [Fact]
    public void AReadPrGoesToARoundWithTheWordItGot()
    {
        Assert.Equal(["dev #3 (round (PR #30 read findings at abcdef12))"], Lines(new Fixture().Story(3, "In-Progress").Pr(3, 30, word: "findings")));
    }

    [Fact]
    public void AConflictingPrGoesToARound()
    {
        Assert.Equal(["dev #3 (round (PR #30: CI conflict))"], Lines(new Fixture().Story(3, "In-Progress").Pr(3, 30, CiState.Conflict)));
    }

    [Fact]
    public void AGreenStackPrIsLeftToTheStacksOwnReview()
    {
        Assert.Empty(Lines(new Fixture().Story(3, "In-Progress").Pr(3, 130, repo: Fixture.Stack)));
    }

    [Fact]
    public void AStackPrReadWithFindingsGoesToARoundHere()
    {
        Assert.Equal(["dev #3 (round (framework PR #130 read findings at abcdef12))"],
            Lines(new Fixture().Story(3, "In-Progress").Pr(3, 130, word: "findings", repo: Fixture.Stack)));
    }

    [Fact]
    public void ReviewsGoBeforeRoundsInsideTheirTier()
    {
        var f = new Fixture()
            .Story(1, "In-Progress").Pr(1, 10, CiState.Red)
            .Story(2, "In-Progress").Pr(2, 20);

        Assert.Equal(["review PR #20 (story #2)", "dev #1 (round (PR #10: CI red))"], Lines(f));
    }

    [Fact]
    public void NothingRunsTwice()
    {
        var f = new Fixture()
            .Story(1, "In-Progress").Pr(1, 10).Flying(reviewPrs: [10])
            .Story(2, "Ready")
            .Story(3, "Analyze");
        var f2 = new Fixture().Story(2, "Ready").Story(3, "Analyze").Flying(dev: [2], analyze: [3]);

        Assert.Equal(["analyze #3 (analyze)", "dev #2 (rest)"], Lines(f));
        Assert.Empty(Lines(f2));
    }

    [Fact]
    public void AnAnalyzeStoryWithAnOpenPrIsTheRoundsNotAnalysts()
    {
        Assert.Equal(["review PR #40 (story #4)"], Lines(new Fixture().Story(4, "Analyze").Pr(4, 40)));
    }

    [Fact]
    public void AnEpicIsNeverBuiltButItsCardMovesWhenAChildStarts()
    {
        var plan = SampleWorkers.Plan(new Fixture()
            .Story(100, "Ready", subs: 3)
            .Story(101, "In-Progress", parent: 100, parentPercent: 0)
            .Flying(dev: [101])
            .Build());

        Assert.Empty(plan.Items);
        Assert.Contains(plan.Chores, c => c is { Kind: ChoreKind.MoveStage, Story: 100, Value: "In-Progress" });
    }

    [Fact]
    public void ABlockedStoryWaitsUntilItsBlockerLands()
    {
        Assert.Empty(Lines(new Fixture().Story(1, "Ready", blockers: [2]).Story(2, "In-Progress").Flying(dev: [2])));
        Assert.Equal(["dev #1 (rest)"], Lines(new Fixture().Story(1, "Ready", blockers: [2]).Story(2, "Merged")));
    }

    [Fact]
    public void EpicsClosestToDoneGoFirst()
    {
        var f = new Fixture()
            .Story(1, "Ready", parentPercent: 20, parent: 90)
            .Story(2, "Ready", parentPercent: 80, parent: 91)
            .Story(3, "Ready", parentPercent: 80, parent: 91);

        Assert.Equal(["dev #2 (epic)", "dev #3 (epic)", "dev #1 (epic)"], Lines(f));
    }

    [Fact]
    public void AStoryInAnAreaNoLaneBuildsGoesFirst()
    {
        var f = new Fixture()
            .Story(1, "Ready", "area:shop")
            .Story(2, "Ready", "area:clinic")
            .Story(9, "In-Progress", "area:shop").Flying(dev: [9]);

        Assert.Equal(["dev #2 (rest)", "dev #1 (rest)"], Lines(f));
    }

    // Two stories of one area in one pass would meet in the same files: the second goes behind the ones in
    // areas nobody builds, and is still planned, so no machine is left idle for it.
    [Fact]
    public void TheSecondStoryOfAnAreaInOnePassGoesBehindTheFreeAreas()
    {
        var f = new Fixture()
            .Story(1, "Ready", "area:billing")
            .Story(2, "Ready", "area:billing")
            .Story(3, "Ready", "area:stock")
            .Story(4, "Ready", "area:stock");

        Assert.Equal(["dev #1 (rest)", "dev #3 (rest)", "dev #2 (rest)", "dev #4 (rest)"], Lines(f));
    }

    static readonly PlannerOptions Paced = new() { ReleaseLabel = "release", Products = ReleaseIssues.Products(SampleWorkers.Options) };
    static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    static DateTimeOffset Day(int day)
    {
        return new DateTimeOffset(2026, 12, day, 8, 0, 0, TimeSpan.Zero);
    }

    static List<int> Built(Plan plan)
    {
        return plan.Items.Where(i => i.Kind == WorkKind.Dev).Select(i => i.Story!.Value).ToList();
    }

    static string? Order(Plan plan)
    {
        return plan.Notes.SingleOrDefault(n => n.StartsWith("milestones, the furthest behind first", StringComparison.Ordinal));
    }

    // The share of its time gone over the share of its stories landed: half the time with nothing landed is
    // further behind than nearly all of it with most landed, whatever the dates. The epic above two of the
    // stories is not counted, they are; nor is a closed one lost, though the board reads the open ones alone.
    [Fact]
    public void TheMilestoneFurthestBehindItsTimeIsBuiltFirst()
    {
        var f = new Fixture().At(Noon).Planned("clinic/v2.0", Day(3), Noon.AddDays(-17.5), issues: 5).Planned("shop/v1.3", Day(20), Noon.AddDays(-20))
            .Story(1, "Ready").Wears(1, "clinic/v2.0")
            .Story(11, "Merged").Wears(11, "clinic/v2.0").Story(12, "QA").Wears(12, "clinic/v2.0")
            .Story(20, "Backlog", subs: 2).Wears(20, "shop/v1.3").Story(2, "Ready", parent: 20).Story(3, "Ready", parent: 20)
            .Story(4, "Ready").Wears(4, "shop/v1.3");

        var plan = SampleWorkers.Plan(f.Build(), Paced);

        Assert.Equal([2, 3, 4, 1], Built(plan));
        Assert.Equal("milestones, the furthest behind first: shop/v1.3 (50% of its time, 0 of 3 landed), clinic/v2.0 (87% of its time, 4 of 5 landed)", Order(plan));
    }

    // A milestone of ten stories weighs as one of two: at half of each the two are alike, and the one with
    // more left a day goes first; with one more of the big one landed, the small one does.
    [Theory]
    [InlineData(5, 3)]
    [InlineData(6, 1)]
    public void ABigMilestoneWeighsNoMoreThanASmallOne(int landed, int first)
    {
        var f = new Fixture().At(Noon).Planned("clinic/v2.0", Day(10), Noon.AddDays(-9.5), issues: 2).Planned("shop/v1.3", Day(10), Noon.AddDays(-9.5), issues: 10)
            .Story(1, "Ready").Wears(1, "clinic/v2.0");
        foreach (var n in Enumerable.Range(3, 10 - landed)) f.Story(n, "Ready").Wears(n, "shop/v1.3");

        Assert.Equal(first, Built(SampleWorkers.Plan(f.Build(), Paced))[0]);
    }

    // Past its date with stories left a milestone goes before every other, the one furthest past first; a
    // p1 story still goes before them all.
    [Fact]
    public void AMilestonePastItsDateGoesBeforeEveryOtherTheLatestFirst()
    {
        var f = new Fixture().At(Noon.AddDays(9)).Planned("shop/v1.3", Day(10)).Planned("clinic/v2.0", Day(5)).Planned("admin/v0.5", Day(8))
            .Story(1, "Ready").Wears(1, "shop/v1.3").Story(2, "Ready").Wears(2, "shop/v1.3").Story(3, "Ready").Wears(3, "shop/v1.3")
            .Story(7, "Ready", "p1")
            .Story(8, "Ready").Wears(8, "admin/v0.5")
            .Story(9, "Ready").Wears(9, "clinic/v2.0");

        var plan = SampleWorkers.Plan(f.Build(), Paced);

        Assert.Equal([7, 9, 8, 1, 2, 3], Built(plan));
        Assert.Equal("milestones, the furthest behind first: clinic/v2.0 (5 days late, 0 of 1 landed), admin/v0.5 (2 days late, 0 of 1 landed), shop/v1.3 (1 day left, 0 of 3 landed)", Order(plan));
    }

    // With no date a milestone goes after the dated ones, and what no milestone places after them all: the
    // story of an epic nearly done too. Inside one milestone the epic closest to done still goes first.
    [Fact]
    public void AMilestoneWithNoDateGoesAfterTheDatedOnesAndBeforeWhatNoMilestonePlaces()
    {
        var f = new Fixture().At(Noon).Planned("clinic/v2.0").Planned("shop/v1.3", Day(30))
            .Story(1, "Ready", parentPercent: 90, parent: 50)
            .Story(2, "Ready").Wears(2, "clinic/v2.0")
            .Story(3, "Ready", parentPercent: 20, parent: 51).Wears(3, "shop/v1.3")
            .Story(4, "Ready", parentPercent: 80, parent: 52).Wears(4, "shop/v1.3");

        var plan = SampleWorkers.Plan(f.Build(), Paced);

        Assert.Equal([4, 3, 2, 1], Built(plan));
        Assert.Equal("milestones, the furthest behind first: shop/v1.3 (30 days left, 0 of 2 landed), clinic/v2.0 (no date, 0 of 1 landed)", Order(plan));
    }

    // One milestone alone is no order to say, and a version the product already published places nothing:
    // its story is one of no milestone, however late its date.
    [Fact]
    public void AVersionAlreadyOutIsNoMilestoneOfTheOrder()
    {
        var f = new Fixture().At(Noon).Planned("shop/v1.3", Day(1).AddDays(-3)).Planned("clinic/v2.0", Day(20)).Tagged("shop/v1.3.0")
            .Story(1, "Ready").Wears(1, "shop/v1.3")
            .Story(2, "Ready").Wears(2, "clinic/v2.0");

        var plan = SampleWorkers.Plan(f.Build(), Paced);

        Assert.Equal([2, 1], Built(plan));
        Assert.Null(Order(plan));
    }

    // The milestone's day is the board's and today the schedules' zone's: at 22:00 in Buenos Aires the day
    // has not turned, and a milestone due the next day has two days left, not one.
    [Theory]
    [InlineData("America/Argentina/Buenos_Aires", 4, "clinic/v2.0 (3 days left, 0 of 5 landed), shop/v1.3 (2 days left, 0 of 3 landed)")]
    [InlineData("UTC", 1, "shop/v1.3 (1 day left, 0 of 3 landed), clinic/v2.0 (2 days left, 0 of 5 landed)")]
    public void TodayIsTheSchedulesZones(string zone, int first, string order)
    {
        var f = new Fixture().At(new DateTimeOffset(2026, 12, 2, 1, 0, 0, TimeSpan.Zero)).Planned("shop/v1.3", Day(2)).Planned("clinic/v2.0", Day(3));
        foreach (var n in new[] { 1, 2, 3 }) f.Story(n, "Ready").Wears(n, "shop/v1.3");
        foreach (var n in new[] { 4, 5, 6, 7, 8 }) f.Story(n, "Ready").Wears(n, "clinic/v2.0");

        var plan = SampleWorkers.Plan(f.Build(), Paced with { Zone = TimeZoneInfo.FindSystemTimeZoneById(zone) });

        Assert.Equal(first, Built(plan)[0]);
        Assert.Equal("milestones, the furthest behind first: " + order, Order(plan));
    }

    // The zone is the standup's schedule's, which counts the same days; with no standup, the first worker's
    // by name that has a schedule; with none, UTC. A worker switched off here counts: every machine orders alike.
    [Fact]
    public void TheZoneIsTheStandupsScheduleElseTheFirstScheduledWorkersElseUtc()
    {
        static WorkerOptions Scheduled(string type, string zone)
        {
            return new WorkerOptions { Type = type, Enabled = false, When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 2 * * *", TimeZone = zone } } };
        }

        var options = new HarnessOptions { Workers = { ["develop"] = new WorkerOptions { Type = "Develop" } } };
        Assert.Equal(TimeZoneInfo.Utc, HarnessLoop.PlannerOptionsOf(options).Zone);

        options.Workers["release-b"] = Scheduled("Release", "Europe/Madrid");
        options.Workers["release-a"] = Scheduled("Release", "Asia/Tokyo");
        Assert.Equal("Asia/Tokyo", HarnessLoop.PlannerOptionsOf(options).Zone.Id);

        options.Workers["standup"] = Scheduled("Standup", "America/Argentina/Buenos_Aires");
        Assert.Equal("America/Argentina/Buenos_Aires", HarnessLoop.PlannerOptionsOf(options).Zone.Id);
    }

    // A free area goes before a milestone's pace: the second story of the front milestone's area waits
    // behind a story of no milestone in an area nobody builds.
    [Fact]
    public void AFreeAreaGoesBeforeAMilestonesPace()
    {
        var f = new Fixture().At(Noon).Planned("shop/v1.3", Day(2)).Planned("clinic/v2.0", Day(20))
            .Story(1, "Ready", "area:billing").Wears(1, "shop/v1.3")
            .Story(2, "Ready", "area:billing").Wears(2, "shop/v1.3")
            .Story(3, "Ready", "area:stock").Wears(3, "clinic/v2.0")
            .Story(4, "Ready", "area:orders");

        Assert.Equal([1, 3, 4, 2], Built(SampleWorkers.Plan(f.Build(), Paced)));
    }

    // A product's own label is no area: most stories of its milestone wear it, and counted as one it would
    // give every turn but one of the milestone furthest behind to the other products. A
    // narrower area beside it still counts.
    [Fact]
    public void AProductsOwnLabelIsNoArea()
    {
        var f = new Fixture().At(Noon).Planned("shop/v1.3", Day(2)).Planned("clinic/v2.0", Day(20))
            .Story(1, "Ready", "area:shop").Wears(1, "shop/v1.3")
            .Story(2, "Ready", "area:shop,area:billing").Wears(2, "shop/v1.3")
            .Story(3, "Ready", "area:shop").Wears(3, "shop/v1.3")
            .Story(4, "Ready", "area:shop,area:billing").Wears(4, "shop/v1.3")
            .Story(5, "Ready", "area:clinic").Wears(5, "clinic/v2.0")
            .Story(6, "Ready", "area:clinic").Wears(6, "clinic/v2.0")
            .Story(9, "In-Progress", "area:shop").Wears(9, "shop/v1.3").Flying(dev: [9]);

        Assert.Equal([1, 2, 3, 5, 6, 4], Built(SampleWorkers.Plan(f.Build(), Paced)));
    }

    // The analyst reads the stories of the milestone furthest behind first, then by number; a
    // stalled one keeps its turn before them.
    [Fact]
    public void TheAnalystTakesTheMilestonesStoriesByTheirPaceToo()
    {
        var f = new Fixture().At(Noon).Planned("clinic/v2.0", Day(20)).Planned("shop/v1.3", Day(2))
            .Story(1, "Analyze")
            .Story(2, "Analyze").Wears(2, "clinic/v2.0")
            .Story(3, "Analyze", "stalled")
            .Story(4, "Analyze").Wears(4, "shop/v1.3")
            .Story(5, "Analyze").Wears(5, "shop/v1.3");

        var plan = SampleWorkers.Plan(f.Build(), Paced);

        Assert.Equal([3, 4, 5, 2, 1], plan.Items.Where(i => i.Kind == WorkKind.Analyze).Select(i => i.Story!.Value).ToList());
    }

    [Fact]
    public void TheRedStoryJumpsEveryQueue()
    {
        var f = new Fixture()
            .Story(1, "Ready", "p1")
            .Story(2, "In-Progress").Pr(2, 20)
            .Story(3, "Ready", title: "Regression red on main (Shop)").Release(3, sha: null);

        // A red suite story lights the andon: its work takes the turn above every other.
        var plan = SampleWorkers.Plan(f.Build());
        Assert.Equal(ReleaseAndon.Tier, Assert.Single(plan.Items, i => i.Story == 3).Tier);
        Assert.All(plan.Items.Where(i => i.Story != 3), i => Assert.True(Planner.Rank(ReleaseAndon.Tier) < Planner.Rank(i.Tier)));
    }

    [Fact]
    public void TheRedStorysPrIsReadBeforeAnyOther()
    {
        var f = new Fixture()
            .Story(2, "In-Progress").Pr(2, 20)
            .Story(3, "In-Progress", title: "CI red on main: Foo").Pr(3, 30);

        Assert.Equal(["review PR #30 (story #3)", "review PR #20 (story #2)"], Lines(f));
    }

    [Fact]
    public void AStoryIsPlannedOnceEvenWhenTwoTiersWantIt()
    {
        // A stalled story in Analyze is the stalled tier's, never the analyze tier's as well.
        Assert.Equal(["analyze #5 (stalled)"], Lines(new Fixture().Story(5, "Analyze", "stalled")));
    }
}
