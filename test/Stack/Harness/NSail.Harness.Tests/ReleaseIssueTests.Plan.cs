// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// When the release an issue asks for is planned: armed, its scope resolved, once, for its product's
// release worker and no other.
public partial class ReleaseIssueTests
{
    const string Release = "release,area:shop";
    const string M13 = "shop/v1.3";
    const string M14 = "shop/v1.4";
    const string M20 = "shop/v2.0";

    static readonly PlannerOptions Asking = new() { ReleaseLabel = "release", Products = ReleaseIssues.Products(SampleWorkers.Options) };

    static Plan Plan(Fixture board)
    {
        return SampleWorkers.Plan(board.Build(), Asking);
    }

    [Fact]
    public void WithNoReleaseLabelAnIssueThatWearsItIsAStoryLikeAnyOther()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", Release).Build());

        var item = Assert.Single(plan.Items);
        Assert.Equal(WorkKind.Dev, item.Kind);
        Assert.Equal(7, item.Story);
    }

    [Fact]
    public void AnArmedReleaseWhoseScopeLandedIsPlannedOnceForItsProductsReleaseWorker()
    {
        var plan = Plan(new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "Ready", Release).Wears(7, M13));

        var item = Assert.Single(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Equal(7, item.Story);
        Assert.Equal("shop", item.Product);
        Assert.Equal("release-shop", item.Worker);
        Assert.Equal(ReleaseJob.AskedBy(7), item.Why);
        Assert.DoesNotContain(plan.Items, i => i.Story == 7 && i.Kind != WorkKind.Release);
    }

    // A release that pressed its workflow is no job's while the version may still come out: its job goes
    // again once the code host shows the release, whatever holds the issue, or once the wait is over —
    // to say so, and, with `hand` taken off after that word, to press again.
    [Theory]
    [InlineData(10, false, null, false, false)]
    [InlineData(59, false, null, false, false)]
    [InlineData(61, false, null, false, true)]
    [InlineData(10, false, "shop/v1.3.0", false, true)]
    [InlineData(90, true, null, true, false)]
    [InlineData(90, true, "shop/v1.3.0", true, true)]
    [InlineData(90, true, null, false, true)]
    public void AReleaseThatPressedItsWorkflowIsTakenAgainOnceItsVersionIsOutOrItsWaitIsOver(int minutes, bool said, string? tag, bool hand, bool taken)
    {
        var board = new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "In-Progress", hand ? $"{Release},hand" : Release).Wears(7, M13)
            .Pressed(7, TimeSpan.FromMinutes(minutes), said, tag);

        var plan = Plan(board);
        var elsewhere = Plan(board.HeldBy(7, "dev2"));

        Assert.Equal(taken, plan.Items.Any(i => i.Story == 7 && i.Kind == WorkKind.Release && i.Why == ReleaseJob.AskedBy(7)));
        Assert.DoesNotContain(elsewhere.Items, i => i.Story == 7);
        Assert.Equal(!taken && !hand, plan.Notes.Any(n => n.EndsWith($" waits for release-shop.yml to bring its version out: pressed {minutes} min ago, said after 60", StringComparison.Ordinal)));
    }

    // From its press on a release goes by what the press recorded: its milestone renamed since, it waits
    // for its version and is taken once the wait is over, as any that pressed, and is no pair to say. Once
    // the wait was said the cut is to make again, and the pair is read as it stands.
    [Theory]
    [InlineData(10, false, false)]
    [InlineData(61, false, true)]
    [InlineData(90, true, false)]
    public void AReleaseWhoseMilestoneWasRenamedAfterItsPressWaitsAndIsTakenAsAnyThatPressed(int minutes, bool said, bool taken)
    {
        var board = new Fixture().Story(3, "Merged", "area:shop").Wears(3, "Sprint 12").Story(7, "In-Progress", Release).Wears(7, "Sprint 12").Pressed(7, TimeSpan.FromMinutes(minutes), said);

        var plan = Plan(board);
        var snapshot = board.Build();
        var refusals = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Refusals();

        Assert.Equal(taken, plan.Items.Any(i => i.Story == 7 && i.Kind == WorkKind.Release));
        Assert.Equal(said, plan.Notes.Any(n => n.Contains("reads as no version of Shop", StringComparison.Ordinal)));
        Assert.Equal(said ? [7] : [], refusals.Select(r => r.Release));
        Assert.Equal(!taken && !said, plan.Notes.Any(n => n.Contains(" waits for release-shop.yml to bring its version out", StringComparison.Ordinal)));
    }

    // A release that said it published and still stands In-Progress has steps to do: its job is due
    // whatever it wears, waits for or is paired with.
    [Theory]
    [InlineData(Release, M13, true)]
    [InlineData(Release + ",hand", M13, true)]
    [InlineData(Release + ",hand", "Sprint 12", true)]
    [InlineData(Release + ",hand", M13, false)]
    public void AReleaseThatSaidItPublishedAndStillStandsInProgressIsTakenWhateverHoldsIt(string labels, string milestone, bool unsettled)
    {
        var board = new Fixture().Story(9, "Ready").Story(7, "In-Progress", labels, blockers: [9]).Wears(7, milestone);
        if (unsettled) board.Unsettled(7);

        var plan = Plan(board);

        Assert.Equal(unsettled, plan.Items.Any(i => i.Story == 7 && i.Kind == WorkKind.Release && i.Why == ReleaseJob.AskedBy(7)));
    }

    // What a release waits for holds its cut, not the word that its press brought nothing out, nor its
    // publishing; pressed again, it waits as any armed release.
    [Theory]
    [InlineData(10, false, null, false)]
    [InlineData(61, false, null, true)]
    [InlineData(10, false, "shop/v1.3.0", true)]
    [InlineData(90, true, null, false)]
    public void WhatAReleaseWaitsForHoldsNeitherTheWordOfItsPressNorItsPublishing(int minutes, bool said, string? tag, bool taken)
    {
        var plan = Plan(new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(9, "Ready").Story(7, "In-Progress", Release, blockers: [9]).Wears(7, M13)
            .Pressed(7, TimeSpan.FromMinutes(minutes), said, tag));

        Assert.Equal(taken, plan.Items.Any(i => i.Story == 7 && i.Kind == WorkKind.Release));
        Assert.Equal(said, plan.Notes.Any(n => n.EndsWith(" waits for #9", StringComparison.Ordinal)));
    }

    // The building of a later version waits for the earlier one to cut its branch, not to publish: a
    // release that pressed its workflow has cut it. The cut of the later version waits for it to publish.
    [Theory]
    [InlineData("Ready")]
    [InlineData("Merged")]
    public void AReleaseThatPressedItsWorkflowHasCutItsBranchAndHasNotPublished(string later)
    {
        var plan = Plan(new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "In-Progress", Release).Wears(7, M13).Pressed(7, TimeSpan.FromMinutes(10))
            .Story(4, later, "area:shop").Wears(4, M14).Story(8, "Ready", Release).Wears(8, M14));

        Assert.DoesNotContain(plan.Items, i => i.Story is 7 or 8);
        if (later == "Ready") Assert.Contains(plan.Items, i => i.Story == 4 && i.Kind == WorkKind.Dev);
        else Assert.Contains("release #8 waits for #7 (1.3.0) to publish", plan.Notes);
    }

    [Fact]
    public void AReleaseBeingCutIsNotPlannedAgain()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).Cutting("release-shop.yml"));

        Assert.Empty(plan.Items);
    }

    [Fact]
    public void TheDaysCutAndAnIssuesReleaseOfOneProductAreOneCut()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).Due("release-shop.yml").Due("release-clinic.yml"));

        var cuts = plan.Items.Where(i => i.Kind == WorkKind.Release).ToList();
        Assert.Equal(["shop", "clinic"], cuts.Select(c => c.Product));
        Assert.Equal([7, null], cuts.Select(c => c.Story));
    }

    // Whatever hangs from it: the reds its cut found are its children, and its analysis is still its own.
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void InAnalyzeItsAnalysisTakesItWhateverHangsFromIt(int children)
    {
        var plan = Plan(new Fixture().Story(7, "Analyze", Release, subs: children));

        var item = Assert.Single(plan.Items);
        Assert.Equal(WorkKind.Analyze, item.Kind);
        Assert.Equal(7, item.Story);
    }

    // No worker over stories takes it and no keeper moves it, an epic's among them: its children done close nothing.
    [Theory]
    [InlineData("Backlog", "")]
    [InlineData("In-Progress", "hand")]
    [InlineData("Review", "")]
    [InlineData("Merged", "")]
    [InlineData("QA", "")]
    [InlineData("Ready", "hand")]
    [InlineData("Ready", "ruling")]
    [InlineData("Ready", "blocked")]
    [InlineData("Ready", "stalled")]
    [InlineData("Ready", "unwalkable")]
    public void OutOfReadyOrUnderAHoldNoWorkerTakesIt(string stage, string hold)
    {
        var plan = Plan(new Fixture().Story(7, stage, $"{Release},{hold}", subs: 2, ownPercent: 100).Pr(7, 70));

        Assert.Empty(plan.Items);
        Assert.DoesNotContain(plan.Chores, c => c.Story == 7);
    }

    // In-Progress its release is running: the stage is its job's, which takes it again, and no builder's.
    [Fact]
    public void InProgressItIsItsReleaseJobsAgainAndNoStoryBeingBuilt()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Ready").Story(7, "In-Progress", Release).Pr(7, 70, CiState.Red).Build(), Asking with { WipLimit = 1 });

        Assert.Equal([(WorkKind.Release, 7), (WorkKind.Dev, 1)], plan.Items.Select(i => (i.Kind, i.Story!.Value)));
        Assert.DoesNotContain(plan.Chores, c => c.Story == 7);
        Assert.Empty(plan.Stuck);
    }

    [Fact]
    public void AnIssueOfItsMilestoneThatHasNotLandedHoldsItAndTheNoteNamesIt()
    {
        var plan = Plan(new Fixture().Story(3, "Ready", "area:shop").Wears(3, M13).Story(4, "Merged").Wears(4, M13).Story(7, "Ready", Release, title: "Shop 1.3").Wears(7, M13));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Contains("release #7 (Shop 1.3) waits for #3", plan.Notes);
    }

    // The scope is the milestone's issues: what hangs from the release and wears another milestone, or
    // none, holds nothing and is said; a red hangs from it by right and another release issue is no scope.
    [Fact]
    public void WhatHangsFromItOutOfItsMilestoneIsNoScopeAndIsSaid()
    {
        var plan = Plan(new Fixture().Story(3, "Ready", "area:shop", parent: 7).Story(4, "Ready", parent: 7).Wears(4, "Sprint 12").Story(5, "Merged").Wears(5, M13)
            .Story(6, "Analyze", "p1", title: "Regression red on main (Shop)", parent: 7).Story(7, "Ready", "release,area:shop,hand", title: "Shop 1.3", subs: 3).Wears(7, M13)
            .Story(8, "Ready", Release, title: "A preview", subs: 1).Story(9, "Ready", parent: 8));

        Assert.Equal(["release #7 (Shop 1.3): #3, #4 hang from it and wear another milestone or none — no scope of the release, which is the issues that wear its milestone"],
            plan.Notes.Where(n => n.StartsWith("release #7 (Shop 1.3):", StringComparison.Ordinal)));
        Assert.Contains("release #8 (A preview): #9 hangs from it — no scope: a release that wears no milestone is a preview, which cuts the default branch as it is", plan.Notes);
        Assert.Contains(plan.Items, i => i.Story == 8 && i.Kind == WorkKind.Release);
        Assert.True(Built(plan, 3));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("release #", StringComparison.Ordinal) && n.Contains("waits for", StringComparison.Ordinal));
    }

    [Fact]
    public void ABlockerOutOfItsMilestoneHoldsItToo()
    {
        var plan = Plan(new Fixture().Story(5, "Review").Story(7, "Ready", Release, title: "Shop 1.3", blockers: [5]).Wears(7, M13));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Contains("release #7 (Shop 1.3) waits for #5", plan.Notes);
    }

    // A story merged into a pinned repository lands in the product once a release of that repository holds it — and,
    // for the release that is cut from the default branch, once that branch's pin carries the merge.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStoryMergedWhereAPinHasNotBroughtItHoldsIt(bool released)
    {
        var board = new Fixture().Story(5, "Merged", "area:stack").Wears(5, M13).Story(7, "Ready", Release, title: "Shop 1.3").Wears(7, M13);

        var plan = Plan(released ? board.AwaitingPin(5) : board.AwaitingRelease(5));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Contains("release #7 (Shop 1.3) waits for #5", plan.Notes);
    }

    // A sub-issue the board does not read (another repository's) wears no milestone of this one: no scope.
    [Fact]
    public void AnOpenChildTheBoardDoesNotReadHoldsNothing()
    {
        var plan = Plan(new Fixture().Story(3, "Merged").Wears(3, M13).Story(7, "Ready", Release, title: "Shop 1.3", subs: 1).OpenSubIssues(7, 1).Wears(7, M13));

        Assert.Contains(plan.Items, i => i.Story == 7 && i.Kind == WorkKind.Release);
    }

    [Theory]
    [InlineData("Ready", false)]
    [InlineData("Merged", true)]
    public void AnEpicOfItsMilestoneIsResolvedWhenEveryStoryUnderItIs(string last, bool due)
    {
        var plan = Plan(new Fixture().Story(3, "Backlog", subs: 2).Wears(3, M13).Story(31, "QA", parent: 3).Story(32, "Backlog", subs: 1, parent: 3).Story(321, last, "hand", parent: 32)
            .Story(7, "Ready", Release, title: "Shop 1.3").Wears(7, M13));

        Assert.Equal(due, plan.Items.Any(i => i.Story == 7 && i.Kind == WorkKind.Release));
        Assert.Equal(!due, plan.Notes.Contains("release #7 (Shop 1.3) waits for #3"));
    }

    // An armed release nobody would ever cut is said: a product no Release worker of the fleet names, or one
    // released from another repository. One a worker of another machine cuts is that machine's, and silent.
    [Theory]
    [InlineData("area:books", "release #7 (Books 1.0) is Books's, which no Release worker cuts from the default repository (a worker's Product is the product's name in Harness:Products) — no release job takes it")]
    [InlineData("area:admin", null)]
    public void AnArmedReleaseOfAProductNoWorkerCutsIsSaid(string area, string? note)
    {
        var products = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase) { ["Shop"] = ["area:shop"], ["Books"] = ["area:books"], ["Admin"] = ["area:admin"] };
        var here = SampleWorkers.Workers.Where(w => w.Options.Product != "Admin").ToList();

        var plan = WorkerPlanner.Make(new Fixture().Story(7, "Ready", $"release,{area}", title: "Books 1.0").Build(), here, new PlannerOptions { ReleaseLabel = "release", Products = products, ReleaseProducts = ["Shop", "Clinic", "Admin"] });

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Equal(note is null ? [] : [note], plan.Notes.Where(n => n.StartsWith("release #7", StringComparison.Ordinal)));
    }

    [Fact]
    public void AnArmedReleaseOfAProductReleasedFromAnotherRepositoryIsSaidAndNotCut()
    {
        var options = Scheduleless(label: true, check: true);
        options.Repositories.Add(new RepositoryOptions { Name = "acme/lib", Label = "area:lib" });
        options.Workers["release-shop"].Repository = "acme/lib";

        var plan = WorkerPlanner.Make(new Fixture().Story(7, "Ready", Release, title: "Shop 1.3").Build(), Worker.Compile(options), new PlannerOptions { ReleaseLabel = "release", Products = ReleaseIssues.Products(options) });

        Assert.Empty(plan.Items);
        Assert.Contains("release #7 (Shop 1.3) is Shop's, released from acme/lib: a release issue cuts only a product of the default repository — no release job takes it", plan.Notes);
    }

    // Published, the issue waits where its stories are walked: no worker's, no keeper's while one is open.
    [Fact]
    public void APublishedReleaseInQaIsNotPlannedAgainAndNoWorkerTakesIt()
    {
        var plan = WorkerPlanner.Make(new Fixture().Story(41, "QA", "area:shop").Wears(41, M13).Story(7, "QA", Release, title: "Shop 1.3").Wears(7, M13).ReleasePublished(7).Stamped(7).Build(),
            ClosingEpics, Asking);

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.DoesNotContain(plan.Chores, c => c.Story == 7);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("#7", StringComparison.Ordinal));
    }

    // It is closed before it is moved to Closed: a pass that dies between the two leaves a closed issue the sweep
    // of the closed moves, not an open one in Closed no keeper reads.
    // The keeper that closes an epic whose children are all closed closes a published release, and says the
    // version is walked: once the walk of its tag stamped it, no open issue wears its milestone and nothing
    // open hangs from it. One that has not published closes by its cut alone.
    [Theory]
    [InlineData(true, true, false, 0, true)]
    [InlineData(true, true, true, 0, false)]
    [InlineData(true, false, false, 0, false)]
    [InlineData(true, true, false, 1, false)]
    [InlineData(false, true, false, 0, false)]
    public void APublishedReleaseClosesOnceItsVersionIsWalkedAndNotBefore(bool published, bool stamped, bool member, int hung, bool closes)
    {
        var board = new Fixture().Story(7, published ? "QA" : "In-Progress", Release, title: "Shop 1.3", subs: 1 + hung, ownPercent: 100).OpenSubIssues(7, hung).Wears(7, M13);
        if (member) board.Story(41, "QA", "area:shop").Wears(41, M13);
        if (published) board.ReleasePublished(7);
        if (stamped) board.Stamped(7);

        var plan = WorkerPlanner.Make(board.Build(), ClosingEpics, Asking);

        var chores = plan.Chores.Where(c => c.Story == 7).Select(c => (c.Kind, c.Value)).ToList();
        if (closes) Assert.Equal([(ChoreKind.Close, ""), (ChoreKind.MoveStage, "Closed"), (ChoreKind.Comment, "Every story of this release is closed: the version is walked.")], chores);
        else Assert.Empty(chores);
    }

    // A preview wears no milestone: its stories are the open ones that wear the milestone titled as its
    // tag, which the walk gave to what shipped wearing none. It closes once that walk stamped it, they
    // are closed and so are its reds; a story that shipped in it wearing another milestone holds nothing.
    [Theory]
    [InlineData(true, null, 0, true)]
    [InlineData(false, null, 0, false)]
    [InlineData(true, "shop/v1.0.1", 0, false)]
    [InlineData(true, "shop/v2.0", 0, true)]
    [InlineData(true, null, 1, false)]
    public void APublishedPreviewClosesOnceTheWalkOfItsTagStampedItAndTheStoriesOfThatTagAreClosed(bool stamped, string? worn, int hung, bool closes)
    {
        var board = new Fixture().Story(7, "QA", Release, subs: hung, ownPercent: 100).OpenSubIssues(7, hung).ReleasePublished(7).Story(41, "QA", "area:shop");
        if (worn is not null) board.Wears(41, worn);
        if (stamped) board.Stamped(7, "shop/v1.0.1");

        var plan = WorkerPlanner.Make(board.Build(), ClosingEpics, Asking);

        Assert.Equal(closes, plan.Chores.Any(c => c.Story == 7 && c.Kind == ChoreKind.Close));
    }

    // What holds another release is that this one published, not that its stories are walked.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReleaseThatPublishedHoldsNoReleaseItBlocksNorALaterVersion(bool published)
    {
        var board = new Fixture().Story(41, "QA", "area:shop").Wears(41, M13).Story(7, "QA", Release, title: "Shop 1.3").Wears(7, M13)
            .Story(8, "Ready", Release, title: "Shop 1.4", blockers: [7]).Wears(8, M14);
        if (published) board.ReleasePublished(7);

        var plan = Plan(board);

        Assert.Equal(published, plan.Items.Any(i => i.Story == 8 && i.Kind == WorkKind.Release));
        Assert.Equal(!published, plan.Notes.Contains("release #8 (Shop 1.4) waits for #7"));
    }

    [Fact]
    public async Task TheReleasesThatStandInQaAndSayTheyPublishedAreRead()
    {
        var board = new MemoryBoard();
        board.Add(7, "Shop 1.3", stage: Stages.Qa, labels: ["release", "area:shop"]).Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", "harness"));
        board.Add(8, "Shop 1.4", stage: Stages.Qa, labels: ["release", "area:shop"]).Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", "someone"));
        board.Add(9, "Shop 1.5", stage: Stages.Ready, labels: ["release", "area:shop"]).Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", "harness"));
        board.Add(10, "a story", stage: Stages.Qa);
        var options = Scheduleless(label: true, check: true);
        var repos = new RepositorySet([(Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>> { ["get_Name"] = _ => "acme/app", ["Login"] = _ => Task.FromResult("harness") }), options.Repositories[0])]);

        var published = await new SnapshotReader(board, repos, null!, options).ReadPublished(await board.Stories());

        Assert.Equal([7], published);
    }

    static readonly IReadOnlyList<Worker> ClosingEpics = Worker.Compile(WithEpicsDone());

    // The sample's workers and the keeper a deployment closes its epics with.
    static HarnessOptions WithEpicsDone()
    {
        const string keeper = "Harness:Workers:epics-done";
        var o = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "harness-settings.json")).AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{keeper}:Type"] = "UpdateBoard",
            [$"{keeper}:Priority"] = "121",
            [$"{keeper}:Filter:Status"] = "!Closed",
            [$"{keeper}:Filter:SubIssues"] = ">0",
            [$"{keeper}:Filter:EpicDone"] = "true",
            [$"{keeper}:On:Executed:0:MoveTo"] = "Closed",
            [$"{keeper}:On:Executed:1:Close"] = "true",
        }).Build().GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        foreach (var w in o.Workers.Values.Where(w => !w.Enabled)) w.Enabled = true;
        return o;
    }

    // An epic may span two versions: what hangs from it and wears the later one's milestone is the later
    // release's, and holds the earlier one no more than the earlier one's stories hold the later.
    [Theory]
    [InlineData(M13, M14)]
    [InlineData(M14, M13)]
    public void AnEpicThatSpansTwoVersionsHoldsEachReleaseByItsOwnStories(string epic, string child)
    {
        var board = new Fixture().Story(50, "Backlog", "area:shop", subs: 2).Wears(50, epic).Story(51, "Merged", "area:shop", parent: 50).Story(52, "Ready", "area:shop", parent: 50).Wears(52, child)
            .Story(7, "Ready", Release, title: "Shop 1.3").Wears(7, M13).Story(8, "Ready", Release, title: "Shop 1.4").Wears(8, M14);

        var plan = Plan(board);

        if (epic == M13)
        {
            Assert.Contains(plan.Items, i => i.Story == 7 && i.Kind == WorkKind.Release);
            Assert.Contains("#52 waits: its release #8 is blocked by #7 (1.3.0 has not cut its branch)", plan.Notes);
            return;
        }
        Assert.Contains("release #7 (Shop 1.3) waits for #52", plan.Notes);
        Assert.True(Built(plan, 52));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("release #8 (Shop 1.4) waits for", StringComparison.Ordinal));
    }

    // A closed epic is in no read of the open stories: the milestone it wears places what hangs from it all
    // the same, through another closed one between them.
    [Fact]
    public void AClosedEpicThatWearsTheMilestoneHidesNoOpenStoryFromTheRelease()
    {
        var board = new Fixture().Story(2, "Ready").Story(3, "Ready", "area:shop", parent: 5).Story(7, "Ready", Release, title: "Shop 1.3", blockers: [2]).Wears(7, M13);

        var hidden = Plan(board);
        var plan = Plan(board.Above(5, 4).ClosedWears(4, M13));

        Assert.Contains("release #7 (Shop 1.3) waits for #2", hidden.Notes);
        Assert.True(Built(hidden, 3));
        Assert.Contains("release #7 (Shop 1.3) waits for #3, #2", plan.Notes);
        Assert.True(Built(plan, 3));
        Assert.Equal("epic", plan.Items.Single(i => i.Story == 3 && i.Kind == WorkKind.Dev).Tier);
        Assert.Equal("rest", hidden.Items.Single(i => i.Story == 3 && i.Kind == WorkKind.Dev).Tier);
    }

    // The plan asks the board what a closed issue hangs from once, and only where an issue may be a release.
    [Fact]
    public async Task TheBoardSaysWhatAClosedParentOfAnOpenStoryHangsFrom()
    {
        var board = new MemoryBoard();
        board.Add(7, "Shop 1.3", labels: ["release", "area:shop"]).Children.Add(5);
        board.Add(5, "an epic", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow).Children.Add(4);
        board.Add(4, "an epic under it", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow).Children.Add(3);
        board.Add(3);
        board.Add(6, "an epic").Children.Add(61);
        board.Add(61);
        var issues = await board.Stories();
        var reader = new SnapshotReader(board, null!, null!, Scheduleless(label: true, check: true));

        var above = await reader.ReadAbove(issues);
        await reader.ReadAbove(issues);
        var off = await new SnapshotReader(board, null!, null!, new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] }).ReadAbove(issues);

        Assert.Equal([(4, 5), (5, 7)], above.OrderBy(a => a.Key).Select(a => (a.Key, a.Value)));
        Assert.Equal([4, 5], board.AskedAbove);
        Assert.Empty(off);
    }

    // The milestone of a closed issue comes with what was read already: its open child's own read, or the
    // answer that named it as a parent.
    [Fact]
    public async Task TheBoardSaysTheMilestoneAClosedIssueAboveAnOpenStoryWears()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var epic = board.Add(5, "an epic", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow);
        epic.Children.Add(4);
        epic.Milestone = plan.Number;
        board.Add(4, "an epic under it", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow).Children.Add(3);
        board.Add(3);
        var near = board.Add(6, "another", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow);
        near.Children.Add(61);
        near.Milestone = board.Plan(M14).Number;
        board.Add(61);
        var issues = await board.Stories();
        var reader = new SnapshotReader(board, null!, null!, Scheduleless(label: true, check: true));

        var worn = reader.ReadWorn(issues, await reader.ReadAbove(issues));

        Assert.Equal([(5, M13), (6, M14)], worn.OrderBy(w => w.Key).Select(w => (w.Key, w.Value.Title)));
        Assert.Equal([4, 5, 6], board.AskedAbove);
    }

    // The red its own cut filed hangs from it and is no scope, and the release is the red's job's while it is
    // open: under a hold or another job's lock, the release waits with it and no pass runs its suite again.
    // A red nothing moved within the lapse holds no turn, in a hold or not, and the release says it gives
    // the fleet's turn up.
    [Theory]
    [InlineData("p1,ruling")]
    [InlineData("p1,blocked")]
    [InlineData("p1")]
    public void BesideAnOpenRedOfItsOwnCutTheReleaseWaitsAndTheRedIsNoScope(string labels)
    {
        var plan = Plan(new Fixture().Story(3, "Merged").Wears(3, M13).Story(9, "Analyze", labels, title: "Regression red on main (Shop)", parent: 7).Wears(9, M13)
            .Story(7, "In-Progress", Release, title: "Shop 1.3", subs: 1).OpenSubIssues(7, 1).Wears(7, M13).HeldBy(9, "box2"));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Equal(["release #7 (Shop 1.3) waits for its red #9", GivesUp], plan.Notes.Where(n => n.StartsWith("release #7", StringComparison.Ordinal)));
    }

    // Two entries of Harness:Products named alike but for their case are one product, and with no release
    // label nothing reads the products at all.
    [Fact]
    public void ProductsNamedAlikeButForTheirCaseAreOneAndAreNotReadWithNoReleaseLabel()
    {
        var options = Scheduleless(label: true, check: true);
        options.Products["store"] = new ProductOptions { Name = "shop", Labels = ["area:store"] };
        var off = Scheduleless(label: false, check: true);
        off.Products["store"] = new ProductOptions { Name = "shop", Labels = ["area:store"] };

        var products = ReleaseIssues.Products(options);

        Assert.Equal(["area:shop", "area:store"], Assert.Single(products).Value);
        Assert.Equal("release", HarnessLoop.PlannerOptionsOf(options).ReleaseLabel);
        Assert.Empty(HarnessLoop.PlannerOptionsOf(off).Products);
    }

    // An issue left asking for a version the product already published will never publish it.
    [Fact]
    public void AnIssueAskingForAVersionAlreadyPublishedHoldsNoLaterOne()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).Wears(7, M14).Story(8, "Backlog", Release).Wears(8, M13).Tagged("shop/v1.3.0"));

        Assert.Contains(plan.Items, i => i.Story == 7 && i.Kind == WorkKind.Release);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("to publish", StringComparison.Ordinal));
    }

    // A pass that could not read what main is owed does not read it as nothing: a version that opens a line is not
    // cut on it, and the plan says so.
    [Fact]
    public void AReleaseThatOpensALineIsHeldOnAPassThatCouldNotReadWhatMainIsOwed()
    {
        var board = new Fixture().Story(3, "Merged", "area:shop").Wears(3, M14).Story(7, "Ready", Release, title: "Shop 1.4").Wears(7, M14)
            .Story(4, "Merged", "area:shop").Wears(4, "shop/v1.3.1").Story(8, "Ready", Release, title: "Shop 1.3.1").Wears(8, "shop/v1.3.1").Branch("release/shop/1.3")
            .OwesUnread("what the default branch is owed of the lines' fixes could not be read (the read failed)");

        var plan = Plan(board);

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Contains("release #7 waits: what the default branch is owed of the earlier lines' fixes could not be read", plan.Notes);
        Assert.Contains("what the default branch is owed of the lines' fixes could not be read (the read failed)", plan.Notes);
        // A fix is cut from its line's branch, and waits for nothing main is owed.
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("release #8 waits: what the default branch", StringComparison.Ordinal));
    }

    // Cut from main, a version that opens a later line would publish without a fix its earlier line holds and main does not.
    [Fact]
    public void AReleaseThatOpensALineWaitsWhileMainLacksAFixOfAnEarlierLineOfItsProduct()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).Wears(7, M14).Story(3, "Ready", "area:shop").OwesMain(3, "release/shop/1.3"));

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Contains("release #7 waits for #3: main lacks the fix of 1.3", plan.Notes);
        Assert.Contains(plan.Items, i => i.Story == 3 && i.Kind == WorkKind.Dev);
    }

    // A fix is cut from its line's branch, so a story whose work is whole there holds it no more, its carry still to
    // be built; the version that opens the next line waits for that carry, and so does a fix of another line.
    [Theory]
    [InlineData("shop/v1.3.1", "release/shop/1.3", true, true)]
    [InlineData("shop/v1.3.1", "release/shop/1.3", false, false)]
    [InlineData("shop/v1.3.1", "release/shop/1.2", true, false)]
    [InlineData("shop/v1.4", "release/shop/1.3", true, false)]
    public void AFixIsCutOnceItsLineHoldsItsStoriesWhole(string version, string line, bool whole, bool cut)
    {
        var board = new Fixture().Story(7, "Ready", Release).Wears(7, version).Story(3, "Ready", "area:shop").Wears(3, version).Tagged("shop/v1.3.0");

        var plan = Plan(whole ? board.WholeOnLine(3, line) : board.OwesMain(3, line));

        Assert.Equal(cut, plan.Items.Any(i => i.Kind == WorkKind.Release && i.Story == 7));
        Assert.Equal(!cut, plan.Notes.Any(n => n.EndsWith(" waits for #3", StringComparison.Ordinal)));
        Assert.Contains(plan.Items, i => i.Story == 3 && i.Kind == WorkKind.Dev);
    }

    // What is walked build by build has landed on main: where a product's releases have a ring, its fixes wait for the carry.
    [Fact]
    public void AFixWalkedBuildByBuildWaitsForItsStorysCarry()
    {
        IReadOnlyList<string> Waits(PlannerOptions options)
        {
            var board = new Fixture().Story(7, "Ready", Release).Wears(7, "shop/v1.3.1").Story(3, "Ready", "area:shop").Wears(3, "shop/v1.3.1").WholeOnLine(3, "release/shop/1.3").Tagged("shop/v1.3.0").Build();
            return WorkerPlanner.Released(board, board.Issues, SampleWorkers.Workers, options).Waits(board.Issues.Single(i => i.Number == 7));
        }

        Assert.Empty(Waits(Asking));
        Assert.Equal(["#3"], Waits(Asking with { Rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase) { ["shop"] = new() } }));
    }

    // Another product's line, a line that is not earlier, a fix release (cut from its own line) and a preview wait for no carry.
    [Theory]
    [InlineData("1.4", "release/clinic/1.3")]
    [InlineData("1.4", "release/shop/1.4")]
    [InlineData("1.4", "release/shop/2.0")]
    [InlineData("1.4.1", "release/shop/1.3")]
    [InlineData("", "release/shop/1.3")]
    [InlineData("1.4", "")]
    public void AReleaseWaitsForNoCarryThatIsNotOfAnEarlierLineOfItsProduct(string version, string line)
    {
        var board = new Fixture().Story(7, "Ready", Release);
        if (version.Length > 0) board.Wears(7, $"shop/v{version}");
        board.Story(3, "Ready", "area:shop");

        var plan = Plan(line.Length > 0 ? board.OwesMain(3, line) : board);

        Assert.Contains(plan.Items, i => i.Kind == WorkKind.Release && i.Story == 7);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("main lacks", StringComparison.Ordinal));
    }

    // A fix is cut from its line's branch: it orders the fixes of that line, and neither holds another line's version nor is held by one.
    [Theory]
    [InlineData("1.4", "1.3.1", null, null)]
    [InlineData("1.4.1", "1.3.1", null, null)]
    [InlineData("1.3.2", "1.3.1", null, "release #7 waits for #8 (1.3.1) to publish")]
    [InlineData("1.3.2", "1.3.1", "shop/v1.4.0", "release #7 waits for #8 (1.3.1) to publish")]
    [InlineData("1.3.2", "1.3.1", "shop/v1.3.1", null)]
    [InlineData("1.3.1", "1.3", null, "release #7 waits for #8 (1.3.0) to publish")]
    public void AFixReleaseWaitsForAnEarlierVersionOfItsOwnLineAndHoldsNoOtherLine(string version, string other, string? tagged, string? waits)
    {
        var board = new Fixture().Story(7, "Ready", Release).Wears(7, $"shop/v{version}").Story(8, "Backlog", Release).Wears(8, $"shop/v{other}");
        if (tagged == "shop/v1.4.0") board.Line("shop/1.3", "1.3.0");

        var plan = Plan(tagged is null ? board : board.Tagged(tagged));

        Assert.Equal(waits is null, plan.Items.Any(i => i.Kind == WorkKind.Release && i.Story == 7));
        if (waits is not null) Assert.Contains(waits, plan.Notes);
        else Assert.DoesNotContain(plan.Notes, n => n.Contains("to publish", StringComparison.Ordinal));
    }

    [Fact]
    public void OfTwoVersionsOfAProductTheLowerPublishesFirstWhereverItStands()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).Wears(7, M14).Story(8, "Backlog", Release).Wears(8, M13));

        Assert.Empty(plan.Items);
        Assert.Contains("release #7 waits for #8 (1.3.0) to publish", plan.Notes);
    }

    // Neither waits for a version: both are ready, and one cuts at a time.
    [Fact]
    public void APreviewAndAnotherProductsReleaseWaitForNoVersion()
    {
        var plan = Plan(new Fixture().Story(6, "Ready", Release).Story(8, "Backlog", Release).Wears(8, "shop/v1.3.0")
            .Story(9, "Ready", "release,area:clinic").Wears(9, "clinic/v2.0").Story(10, "Merged").Wears(10, "clinic/v2.0"));

        Assert.Equal([(6, "shop")], plan.Items.Where(i => i.Kind == WorkKind.Release).Select(i => (i.Story!.Value, i.Product!)));
        Assert.Contains("release #9 (story 9) waits its turn behind release #6 (story 6): one release cuts at a time", plan.Notes);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("to publish", StringComparison.Ordinal));
    }

    // A release that blocks another holds its cut until it publishes, whatever the product.
    [Fact]
    public void AReleaseBlockedByAnotherIsCutOnceThatOnePublishes()
    {
        var plan = Plan(new Fixture().Story(7, "In-Progress", "release,area:clinic,hand").Story(8, "Ready", Release, title: "Shop 2.0", blockers: [7]));

        Assert.DoesNotContain(plan.Items, i => i.Story == 8);
        Assert.Contains("release #8 (Shop 2.0) waits for #7", plan.Notes);
    }

    [Theory]
    [InlineData("release")]
    [InlineData("release,area:shop,area:clinic")]
    public void AReleaseOfNoOneProductIsNotCutAndThePlanSaysSo(string labels)
    {
        var plan = Plan(new Fixture().Story(7, "Ready", labels, title: "the next one"));

        Assert.Empty(plan.Items);
        Assert.Contains("release #7 (the next one) wears the label of no product, or of several — no release job takes it", plan.Notes);
    }

    [Fact]
    public void AReleaseWaitsForTheCheckItsWorkerNeeds()
    {
        var options = Scheduleless(label: true, check: true);
        var board = new Fixture().Story(7, "Ready", Release, title: "Shop 1.3").CheckHolds("release-shop.yml", "red at abcdef12").Build();

        var plan = WorkerPlanner.Make(board, Worker.Compile(options), new PlannerOptions { ReleaseLabel = "release", Products = ReleaseIssues.Products(options) });

        Assert.Empty(plan.Items);
        Assert.Contains("release #7 (Shop 1.3) waits for its Integration check: red at abcdef12", plan.Notes);
    }

    // The check's verdict on main says nothing of a line's branch: a fix is cut whatever it is, and a version cut from main waits.
    [Theory]
    [InlineData("1.3.1", true)]
    [InlineData("1.3", false)]
    [InlineData(null, false)]
    public void AFixReleaseDoesNotWaitForTheCheckItsWorkerNeedsOnMain(string? version, bool cut)
    {
        var options = Scheduleless(label: true, check: true);
        var fixture = new Fixture().Story(7, "Ready", Release, title: "Shop, the next").CheckHolds("release-shop.yml", "red at abcdef12");
        var board = (version is null ? fixture : fixture.Wears(7, $"shop/v{version}")).Build();

        var plan = WorkerPlanner.Make(board, Worker.Compile(options), new PlannerOptions { ReleaseLabel = "release", Products = ReleaseIssues.Products(options) });

        Assert.Equal(cut, plan.Items.Any(i => i.Kind == WorkKind.Release && i.Story == 7));
        Assert.Equal(!cut, plan.Notes.Contains("release #7 (Shop, the next) waits for its Integration check: red at abcdef12"));
    }

    static HarnessOptions Scheduleless(bool label, bool check = false)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Harness:Board:ReleaseLabel"] = label ? "release" : null,
            ["Harness:Products:shop:Name"] = "Shop",
            ["Harness:Products:shop:Labels:0"] = "area:shop",
            ["Harness:Workers:release-shop:Type"] = "Release",
            ["Harness:Workers:release-shop:Product"] = "Shop",
            ["Harness:Workers:release-shop:Workflow"] = "release-shop.yml",
            ["Harness:Workers:release-shop:Paths"] = ".github/products/shop.paths",
            ["Harness:Workers:release-shop:Command"] = "walk.sh",
        };
        if (check)
        {
            settings["Harness:Repositories:0:Name"] = "acme/app";
            settings["Harness:Repositories:0:Build:Integration:0"] = "Acme.Data.Testing";
            settings["Harness:Workers:integration:Type"] = "Release";
            settings["Harness:Workers:integration:Product"] = "Integration";
            settings["Harness:Workers:integration:Integration"] = "true";
            settings["Harness:Workers:release-shop:Needs"] = "Integration";
        }
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build().GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
    }

    // A deployment may run by release issues alone: its release workers have no schedule, nothing is ever
    // due on its own, and an armed issue is cut.
    [Fact]
    public void WithNoScheduleAReleaseWorkerCutsOnlyWhatAnIssueAsksFor()
    {
        var options = Scheduleless(label: true);
        var workers = Worker.Compile(options);
        var none = new Dictionary<string, IReadOnlyList<StatusMark>>();
        var asking = new PlannerOptions { ReleaseLabel = "release", Products = ReleaseIssues.Products(options) };

        var (due, notes) = HarnessLoop.DueReleases(workers, [], none, DateTimeOffset.UtcNow);
        var idle = WorkerPlanner.Make(new Fixture().Story(1, "Merged").Build(), workers, asking);
        var asked = WorkerPlanner.Make(new Fixture().Story(7, "Ready", Release).Build(), workers, asking);

        Assert.Empty(due);
        Assert.Empty(notes);
        Assert.Empty(HarnessLoop.DueRehearsals(workers, [], [], DateTimeOffset.UtcNow).Due);
        Assert.Empty(idle.Items);
        var cut = Assert.Single(asked.Items);
        Assert.Equal((WorkKind.Release, 7, "shop"), (cut.Kind, cut.Story, cut.Product));
    }

    [Fact]
    public void AReleaseWorkerWithNoScheduleAndNoReleaseLabelIsRefused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Worker.Compile(Scheduleless(label: false)));

        Assert.Contains("Harness:Workers:release-shop: a Release needs When.Schedule (its day's cut) or Harness:Board:ReleaseLabel", refused.Message);
    }

    // The check a release's cut needs runs when a release asks for it, schedule or none, until it answers;
    // meanwhile, and while it is red, the release waits.
    [Fact]
    public void ACheckAReleaseAskedForIsDueUntilItAnswersAndHoldsTheReleaseMeanwhile()
    {
        var workers = Worker.Compile(Scheduleless(label: true, check: true));
        var none = new Dictionary<string, IReadOnlyList<StatusMark>>();
        var now = DateTimeOffset.UtcNow;
        var key = workers.Single(w => w.Options.Product == "Integration").Options.ReleaseKey!;
        StatusMark Mark(string sha, string context, bool ok = true)
        {
            return new(sha, context, ok, now.AddMinutes(-5));
        }
        var asked = Mark("bbbbbbbbbbbb", Markers.AskedContext("integration"));
        IReadOnlyList<StatusMark> unanswered = [asked, Mark("aaaaaaaaaaaa", Markers.SuiteContext("integration"))];
        IReadOnlyList<StatusMark> green = [Mark("bbbbbbbbbbbb", Markers.SuiteContext("integration")), asked];
        IReadOnlyList<StatusMark> red = [Mark("cccccccccccc", Markers.SuiteContext("integration"), ok: false), asked];

        Assert.Equal([key], HarnessLoop.DueReleases(workers, unanswered, none, now).Due);
        Assert.Empty(HarnessLoop.DueReleases(workers, green, none, now).Due);
        Assert.Empty(HarnessLoop.DueReleases(workers, red, none, now).Due);
        Assert.Equal("asked for at bbbbbbbb, no verdict since", HarnessLoop.ReleaseHolds(workers, unanswered, "bbbbbbbbbbbb")["release-shop.yml"]);
        Assert.Empty(HarnessLoop.ReleaseHolds(workers, green, "bbbbbbbbbbbb"));
        Assert.Equal("red at cccccccc", HarnessLoop.ReleaseHolds(workers, red, "cccccccccccc")["release-shop.yml"]);
        // A red behind main's head says nothing of the head: the release is planned, and asks again there.
        Assert.Empty(HarnessLoop.ReleaseHolds(workers, red, "dddddddddddd"));
    }

    // A release in Ready whose scope holds a story its analysis did not read is not cut, and the plan names
    // the story. No reason: a story that left, one that shipped already (the walk's stamp placed it), a
    // suite's red, the part a story the analysis read left under it, an analysis that recorded no scope,
    // and a release whose cut began.
    [Theory]
    [InlineData("joined", false)]
    [InlineData("left", true)]
    [InlineData("shipped", true)]
    [InlineData("red", true)]
    [InlineData("part", true)]
    [InlineData("unrecorded", true)]
    [InlineData("cutting", true)]
    public void AStoryThatJoinsAReadyReleaseAfterItsAnalysisHoldsItsCut(string how, bool cut)
    {
        var board = new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, how == "cutting" ? "In-Progress" : "Ready", Release, title: "Shop 1.3").Wears(7, M13);
        board = how switch
        {
            "left" => board.Analyzed(7, 3, 5),
            "shipped" => board.Story(4, "QA", "area:shop").Wears(4, M13).Analyzed(7, 3),
            "red" => board.Story(4, "Merged", "area:shop", title: "Regression red on main (Shop)").Wears(4, M13).Analyzed(7, 3),
            "part" => board.Story(4, "Merged", "area:shop", parent: 6).ClosedWears(6, M13).Analyzed(7, 3, 6),
            "unrecorded" => board.Story(4, "Merged", "area:shop").Wears(4, M13),
            _ => board.Story(4, "Merged", "area:shop").Wears(4, M13).Analyzed(7, 3),
        };

        var plan = Plan(board);

        Assert.Equal(cut, plan.Items.Any(i => i.Kind == WorkKind.Release && i.Story == 7));
        Assert.Equal(how == "joined", plan.Notes.Contains("release #7 (Shop 1.3) waits: #4 joined its scope after its analysis — it goes back to Analyze once its scope stands still, and nothing is cut meanwhile"));
        var snapshot = board.Build();
        Assert.Equal(how == "joined" ? [(7, "4")] : [], WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Regrown().Select(r => (r.Release, string.Join(",", r.Joined))));
    }

    // A story still to land that joins a release in Ready is said as joined, not only waited for: the
    // release is analyzed again before its cut waits on it. A held release is a person's, and is left.
    [Theory]
    [InlineData(Release, true)]
    [InlineData(Release + ",ruling", false)]
    public void AStoryStillToLandThatJoinsAReadyReleaseSendsItBackWhereNobodyHoldsIt(string labels, bool regrown)
    {
        var board = new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(4, "Ready", "area:shop").Wears(4, M13).Story(5, "Backlog", "area:shop", subs: 1).Wears(5, M13)
            .Story(51, "Ready", "area:shop", parent: 5).Story(7, "Ready", labels, title: "Shop 1.3").Wears(7, M13).Analyzed(7, 3).Build();

        var plan = SampleWorkers.Plan(board, Asking);

        Assert.Equal(regrown ? [(7, "4,5")] : [], WorkerPlanner.Released(board, board.Issues, SampleWorkers.Workers, Asking).Regrown().Select(r => (r.Release, string.Join(",", r.Joined))));
        Assert.Equal(regrown, plan.Notes.Any(n => n.StartsWith("release #7 (Shop 1.3) waits: #4, #5 joined its scope after its analysis", StringComparison.Ordinal)));
        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
    }

    // Of the releases with nothing to wait for one starts, across products: a fix of a line before a
    // version that opens one, then the milestone due first — the furthest past, then the nearest, one with
    // no date last —, then the lowest number; a preview has no date. The others say whose turn it is.
    [Theory]
    [InlineData(5, -2, false, 9)]
    [InlineData(-9, -2, false, 7)]
    [InlineData(null, 30, false, 9)]
    [InlineData(null, null, false, 7)]
    [InlineData(-9, null, true, 9)]
    public void OfTheReleasesReadyToCutTheOneFurthestBehindStartsAndTheOthersWaitTheirTurn(int? shop, int? clinic, bool fix, int first)
    {
        var now = DateTimeOffset.UtcNow;
        var theirs = fix ? "clinic/v1.0.1" : "clinic/v2.0";
        var board = new Fixture().Planned(M13, shop is { } s ? now.AddDays(s) : null).Planned(theirs, clinic is { } c ? now.AddDays(c) : null)
            .Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "Ready", Release, title: "Shop 1.3").Wears(7, M13)
            .Story(4, "Merged", "area:clinic").Wears(4, theirs).Story(9, "Ready", "release,area:clinic", title: "Clinic next").Wears(9, theirs)
            .Story(11, "Ready", "release,area:admin", title: "Admin, a preview");
        if (fix) board.Tagged("clinic/v1.0.0").Line("clinic/1.0", "1.0.0");

        var plan = Plan(board);

        var waits = first == 7 ? 9 : 7;
        Assert.Equal([first], plan.Items.Where(i => i.Kind == WorkKind.Release).Select(i => i.Story!.Value));
        Assert.Contains($"release #{waits} ({(waits == 7 ? "Shop 1.3" : "Clinic next")}) waits its turn behind release #{first} ({(first == 7 ? "Shop 1.3" : "Clinic next")}): one release cuts at a time", plan.Notes);
        Assert.Contains($"release #11 (Admin, a preview) waits its turn behind release #{first} ({(first == 7 ? "Shop 1.3" : "Clinic next")}): one release cuts at a time", plan.Notes);
    }

    static readonly string GivesUp = $"release #7 (Shop 1.3) gives the turn up: no job runs it, and the board did not move it in {Markers.ClaimLapse.TotalMinutes:0} min";
    const string Behind = "release #9 (Clinic 2.0) waits its turn behind release #7 (Shop 1.3): one release cuts at a time";

    static List<int> Asked(Plan plan)
    {
        return [.. plan.Items.Where(i => i.Kind == WorkKind.Release && i.Why == ReleaseJob.AskedBy(i.Story ?? 0)).Select(i => i.Story!.Value)];
    }

    // The turn is a courtesy. A release in its cut holds it only while a live job's lock is on it, or while
    // the board moved it within the lapse: no other starts meanwhile, whatever its product, though due
    // before it, and each says which one it waits for. Anything older gives the turn up, and says so
    // where no job of its own starts here. One a person holds, one that said it published and one that
    // wears no product's label hold no turn, and of two that hold it the first in line starts.
    [Theory]
    [InlineData("touched", 7, 7)]
    [InlineData("untouched", 9, 9)]
    [InlineData("running", null, 7)]
    [InlineData("lock lapsed", 9, null)]
    [InlineData("no product", 9, null)]
    [InlineData("hand", 9, null)]
    [InlineData("ruling", 9, null)]
    [InlineData("published", 9, null)]
    [InlineData("both", 9, 9)]
    [InlineData("both, one running", 9, null)]
    public void AReleaseHoldsTheTurnOnlyWhileAJobRunsItOrTheBoardMovedItWithinTheLapse(string how, int? cuts, int? turn)
    {
        var now = DateTimeOffset.UtcNow;
        var labels = how is "hand" or "ruling" ? $"{Release},{how}" : how == "no product" ? "release" : Release;
        var both = how.StartsWith("both", StringComparison.Ordinal);
        var quiet = how is "untouched" or "running" or "lock lapsed" or "both, one running" ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(5);
        var board = new Fixture().At(now).Planned(M13, now.AddDays(3)).Planned("clinic/v2.0", now.AddDays(-3))
            .Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "In-Progress", labels, title: "Shop 1.3", quiet: quiet).Wears(7, M13)
            .Story(4, "Merged", "area:clinic").Wears(4, "clinic/v2.0").Story(9, both ? "In-Progress" : "Ready", "release,area:clinic", title: "Clinic 2.0", quiet: TimeSpan.FromMinutes(5)).Wears(9, "clinic/v2.0");
        if (how == "published") board.Unsettled(7);
        if (how is "running" or "both, one running") board.HeldBy(7, "box2", at: now.AddMinutes(-5));
        if (how == "lock lapsed") board.HeldBy(7, "box2", at: now.AddMinutes(-40));

        var plan = Plan(board);

        Assert.Equal(how == "published" ? [7, 9] : cuts is { } one ? [one] : [], Asked(plan));
        Assert.Equal(turn == 7, plan.Notes.Contains(Behind));
        Assert.Equal(turn == 9, plan.Notes.Contains("release #7 (Shop 1.3) waits its turn behind release #9 (Clinic 2.0): one release cuts at a time"));
        Assert.Equal(how == "lock lapsed", plan.Notes.Contains(GivesUp));
        Assert.Equal(how is "running" or "lock lapsed" or "both, one running", plan.Notes.Contains("#7: box2 holds its lock — no release job takes it until it is released"));
    }

    // A red of its cut reserves no turn for a release, wherever it stands and whoever works on it: left
    // untouched for days, moved a moment ago, landed, or with a builder's live lock on it, the release
    // first in line gives the turn up once nothing moved the issue itself within the lapse, and the other
    // starts. The workers that mend a red may be out of their week's quota while the ones that cut are
    // not.
    [Theory]
    [InlineData("Analyze", 72, false)]
    [InlineData("Ready", 72, false)]
    [InlineData("Review", 72, false)]
    [InlineData("Backlog", 72, false)]
    [InlineData("Analyze", 0, false)]
    [InlineData("Merged", 0, false)]
    [InlineData("Analyze", 72, true)]
    public void ARedOfItsCutReservesNoTurnForARelease(string stage, int hours, bool mended)
    {
        var now = DateTimeOffset.UtcNow;
        var board = new Fixture().At(now).Planned(M13, now.AddDays(-3)).Planned("clinic/v2.0", now.AddDays(3))
            .Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "In-Progress", Release, title: "Shop 1.3", subs: 1, quiet: TimeSpan.FromHours(72)).Wears(7, M13)
            .Story(5, stage, "area:shop", title: "Regression red on main (Shop)", parent: 7, quiet: TimeSpan.FromHours(hours)).OpenSubIssues(7, 1)
            .Story(4, "Merged", "area:clinic").Wears(4, "clinic/v2.0").Story(9, "Ready", "release,area:clinic", title: "Clinic 2.0").Wears(9, "clinic/v2.0");
        if (mended) board.HeldBy(5, "box2", at: now.AddMinutes(-5));

        var plan = Plan(board);

        Assert.Equal([9], Asked(plan));
        Assert.Contains(GivesUp, plan.Notes);
        Assert.Contains("release #7 (Shop 1.3) waits for its red #5", plan.Notes);
    }

    // Builders that keep failing — the agent's API, a broken workspace — take a release's red and leave it
    // every ten minutes without end, with no hold on it: at every pass the red was just moved, or its lock
    // just renewed. The release holds the turn for the lapse after its own start and no longer, and from
    // then on the other product's release starts.
    [Fact]
    public void ARedTakenAndLeftWithoutEndLetsTheOtherReleaseStart()
    {
        var began = DateTimeOffset.UtcNow;
        var started = new List<int>();

        for (var minute = 0; minute <= 24 * 60; minute += 10)
        {
            var now = began.AddMinutes(minute);
            var board = new Fixture().At(now).Planned(M13, began.AddDays(-3)).Planned("clinic/v2.0", began.AddDays(3))
                .Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "In-Progress", Release, title: "Shop 1.3", subs: 1, quiet: now - began).Wears(7, M13)
                .Story(5, "Analyze", "area:shop", title: "Regression red on main (Shop)", parent: 7, quiet: TimeSpan.Zero).OpenSubIssues(7, 1)
                .Story(4, "Merged", "area:clinic").Wears(4, "clinic/v2.0").Story(9, "Ready", "release,area:clinic", title: "Clinic 2.0").Wears(9, "clinic/v2.0");
            if (minute % 20 == 0) board.HeldBy(5, $"box{minute / 20 % 5}", at: now);

            var plan = Plan(board);

            Assert.Equal(now - began < Markers.ClaimLapse ? [] : [9], Asked(plan));
            Assert.Equal(now - began < Markers.ClaimLapse, plan.Notes.Contains(Behind));
            if (Asked(plan).Count > 0) started.Add(minute);
        }

        Assert.Equal((int)Markers.ClaimLapse.TotalMinutes, started[0]);
    }

    // A machine chooses among the releases it could start: one first in line whose worker may not start
    // here now — its test database is down — keeps no other from starting here. Already in its cut it is
    // waited for while the board moved it within the lapse, and after that it says it gives the turn up.
    [Theory]
    [InlineData("Ready", 5, 9, false)]
    [InlineData("In-Progress", 5, null, false)]
    [InlineData("In-Progress", 45, 9, true)]
    public void AReleaseThisMachineCannotStartNowLeavesTheTurnToOneItCan(string stage, int quiet, int? cuts, bool givesUp)
    {
        var board = new Fixture().Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, stage, Release, title: "Shop 1.3", quiet: TimeSpan.FromMinutes(quiet)).Wears(7, M13)
            .Story(4, "Merged", "area:clinic").Wears(4, "clinic/v2.0").Story(9, "Ready", "release,area:clinic", title: "Clinic 2.0").Wears(9, "clinic/v2.0");

        var plan = WorkerPlanner.Make(board.Build(), SampleWorkers.Workers, Asking, (w, _) => w.Options.Product != "Shop");

        Assert.Equal(cuts is { } one ? [one] : [], plan.Items.Where(i => i.Kind == WorkKind.Release).Select(i => i.Story!.Value));
        Assert.Equal(cuts is null ? [Behind] : givesUp ? [GivesUp] : [], plan.Notes.Where(n => n.Contains("turn", StringComparison.Ordinal)));
    }

    // What ends a release's job with nothing to do is the job's to see, not the plan's — the suite already
    // red at this head, a closed story's pin not on main yet —, and the job rests on its machine a while:
    // its release, first in line and past the lapse, is no one to start here meanwhile, and the next one
    // starts instead of waiting behind a release that is planned every pass and never cut. Nor is one to
    // start whose worker's next job is its product's red, which does not hang from it.
    [Theory]
    [InlineData("", 7)]
    [InlineData("rests", 9)]
    [InlineData("red of the product", 9)]
    public void AReleaseWhoseOwnJobWouldNotStartHereNowKeepsNoOtherFromStarting(string how, int cuts)
    {
        var now = DateTimeOffset.UtcNow;
        var board = new Fixture().At(now).Planned(M13, now.AddDays(-3)).Planned("clinic/v2.0", now.AddDays(3))
            .Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "In-Progress", Release, title: "Shop 1.3", quiet: TimeSpan.FromHours(1)).Wears(7, M13)
            .Story(4, "Merged", "area:clinic").Wears(4, "clinic/v2.0").Story(9, "Ready", "release,area:clinic", title: "Clinic 2.0").Wears(9, "clinic/v2.0");
        if (how == "red of the product") board.Story(5, "Analyze", "area:shop", title: "Regression red on main (Shop)").Release(5, sha: null);
        var asked = new List<WorkItem>();

        var plan = WorkerPlanner.Make(board.Build(), SampleWorkers.Workers, Asking, (_, item) =>
        {
            if (item is not null) asked.Add(item);
            return how != "rests" || item?.Story != 7;
        });

        Assert.Equal([cuts], Asked(plan));
        Assert.Equal(cuts == 9, plan.Notes.Contains(GivesUp));
        Assert.Equal(cuts == 7, plan.Notes.Contains("release #9 (Clinic 2.0) waits its turn behind release #7 (Shop 1.3): one release cuts at a time"));
        Assert.All(asked, item => Assert.Equal((WorkKind.Release, ReleaseJob.AskedBy(item.Story!.Value)), (item.Kind, item.Why)));
        Assert.Equal(how == "red of the product" ? [9] : [7, 9], asked.Select(i => i.Story!.Value).Order());
    }

    // The only machine that cuts a product went off in the middle of its cut: its job's lock is no longer
    // renewed, and once the lapse has passed with nothing moving the release on the board, the others of
    // the fleet start theirs and say it gave the turn up. Back, the machine finds it in line as any other.
    [Theory]
    [InlineData(5, 120, true)]
    [InlineData(40, 10, true)]
    [InlineData(40, 31, false)]
    public void AReleaseWhoseOnlyMachineWentOffGivesTheTurnUpOnceTheLapsePassed(int renewed, int quiet, bool waits)
    {
        var now = DateTimeOffset.UtcNow;
        var board = new Fixture().At(now).Planned(M13, now.AddDays(3)).Planned("clinic/v2.0", now.AddDays(-3))
            .Story(3, "Merged", "area:shop").Wears(3, M13).Story(7, "In-Progress", Release, title: "Shop 1.3", quiet: TimeSpan.FromMinutes(quiet)).Wears(7, M13).HeldBy(7, "box2", at: now.AddMinutes(-renewed))
            .Story(4, "Merged", "area:clinic").Wears(4, "clinic/v2.0").Story(9, "Ready", "release,area:clinic", title: "Clinic 2.0").Wears(9, "clinic/v2.0").Build();
        var fleet = Asking with
        {
            ReleaseProducts = ["Shop", "Clinic", "Admin"],
            ReleasePrefixes = ReleaseIssues.PrefixesOf(SampleWorkers.Options.Workers.Values.Where(w => w.Type == "Release")),
        };

        var others = WorkerPlanner.Make(board, SampleWorkers.Workers.Where(w => w.Options.Product != "Shop").ToList(), fleet);
        var back = WorkerPlanner.Make(board with { LockHolders = new Dictionary<int, LockHolder>() }, SampleWorkers.Workers, fleet);

        Assert.Equal(waits ? [] : [9], others.Items.Where(i => i.Kind == WorkKind.Release).Select(i => i.Story!.Value));
        Assert.Equal(waits ? [Behind] : [GivesUp], others.Notes.Where(n => n.Contains("turn", StringComparison.Ordinal)));
        Assert.Equal([quiet < 30 ? 7 : 9], back.Items.Where(i => i.Kind == WorkKind.Release).Select(i => i.Story!.Value));
    }

    // Whether the reason is one of a release with a build out.
    static bool Walked(ReleaseWait why)
    {
        return why is ReleaseWait.Asker or ReleaseWait.Ship or ReleaseWait.NextBuild or ReleaseWait.Walk or ReleaseWait.Moved or ReleaseWait.Ringless;
    }

    // Each reason the plan gives for not cutting a release, with one variant where the reason has several
    // faces: a red that moved a moment ago, one a job mends, one in a hold and one left alone — none of
    // which holds the turn —; a press said a moment ago and one past its wait; a story of the scope, or of
    // a build that is walked, in a hand's hold.
    static IEnumerable<string> Faces(ReleaseWait why)
    {
        return why switch
        {
            ReleaseWait.Red => ["touched", "mended", "held", "left"],
            ReleaseWait.Pressed => ["awaited", "overdue"],
            ReleaseWait.Scope or ReleaseWait.NextBuild or ReleaseWait.Walk => ["", "hand"],
            _ => [""],
        };
    }

    public static TheoryData<ReleaseWait, string, string, string, bool> Waiting()
    {
        var rows = new TheoryData<ReleaseWait, string, string, string, bool>();
        foreach (var why in Enum.GetValues<ReleaseWait>())
        {
            foreach (var face in Faces(why))
            {
                foreach (var stage in why == ReleaseWait.Moved ? new[] { "Backlog", "QA" } : ["Ready", "In-Progress"])
                {
                    // Stories that join after the cut began are read by nobody, and only an issue in its cut pressed.
                    if (why == ReleaseWait.Joined && stage != "Ready" || why == ReleaseWait.Pressed && stage == "Ready") continue;
                    foreach (var other in new[] { "", "ready", "walked" })
                    {
                        foreach (var lower in new[] { false, true }) rows.Add(why, face, stage, other, lower);
                    }
                }
            }
        }
        return rows;
    }

    // Release #7 (Shop 1.3) with one reason not to cut; `other`: release #9 of another product, ready to
    // cut, or with a build out and all of it walked (`walked`), both products walked on rings then;
    // `lower`: release #8, a lower version of #7's own product, ready as far as that reason lets it.
    static (BoardSnapshot Board, IReadOnlyList<Worker> Workers, PlannerOptions Options) Stopped(ReleaseWait why, string face, string stage, string other, bool lower)
    {
        var now = DateTimeOffset.UtcNow;
        var (workers, options) = (SampleWorkers.Workers, Asking);
        var labels = Release;
        var board = new Fixture().At(now);
        var runs = new Dictionary<int, ReleaseRun>();
        void Built(int release, string tag, int story, bool shipped = true)
        {
            runs[release] = new() { Builds = [new ReleaseBuild(tag, "abcdef1234567890", now.AddHours(-2)) { Shipped = shipped ? [story] : null }] };
        }
        switch (why)
        {
            case ReleaseWait.NoProduct:
                labels = "release";
                break;
            case ReleaseWait.NoWorker:
                labels = "release,area:books";
                options = Asking with { Products = new Dictionary<string, IReadOnlyCollection<string>>(Asking.Products, StringComparer.OrdinalIgnoreCase) { ["Books"] = ["area:books"] } };
                break;
            case ReleaseWait.Elsewhere:
                var elsewhere = Scheduleless(label: true, check: true);
                elsewhere.Repositories.Add(new RepositoryOptions { Name = "acme/lib", Label = "area:lib" });
                elsewhere.Workers["release-shop"].Repository = "acme/lib";
                elsewhere.Products["clinic"] = new ProductOptions { Name = "Clinic", Labels = ["area:clinic"] };
                elsewhere.Workers["release-clinic"] = new WorkerOptions { Type = "Release", Product = "Clinic", Workflow = "release-clinic.yml", Paths = ".github/products/clinic.paths", Command = "walk.sh" };
                (workers, options) = (Worker.Compile(elsewhere), new PlannerOptions { ReleaseLabel = "release", Products = ReleaseIssues.Products(elsewhere) });
                break;
            case ReleaseWait.Pressed:
                var wait = SampleWorkers.Options.Workers["release-shop"].PublishWait;
                board.Pressed(7, face == "overdue" ? wait + TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(10));
                break;
            case ReleaseWait.Joined:
                board.Analyzed(7, 3).Story(6, "Merged", "area:shop").Wears(6, M13);
                break;
            case ReleaseWait.Red:
                board.Story(5, "Analyze", face == "held" ? "area:shop,hand" : "area:shop", title: "Regression red on main (Shop)", parent: 7,
                    quiet: face is "touched" or "held" ? TimeSpan.FromMinutes(5) : TimeSpan.FromHours(72));
                if (face == "mended") board.HeldBy(5, "box2", at: now.AddMinutes(-5));
                break;
            case ReleaseWait.Scope:
                board.Story(6, "Ready", face == "hand" ? "area:shop,hand" : "area:shop").Wears(6, M13);
                break;
            case ReleaseWait.Unread:
                board.OwesUnread("what the default branch is owed of the lines' fixes could not be read (the read failed)");
                break;
            case ReleaseWait.Lacks:
                board.Story(6, "Ready", "area:shop").OwesMain(6, "release/shop/1.2");
                break;
            case ReleaseWait.Earlier:
                board.Story(6, "Backlog", Release, title: "Shop 1.1").Wears(6, "shop/v1.1");
                break;
            case ReleaseWait.Check:
                board.CheckHolds("release-shop.yml", "red at abcdef12");
                break;
            case ReleaseWait.Asker:
                Built(7, "shop/v1.3.0-preview.7", 3);
                break;
            case ReleaseWait.Ship:
                Built(7, "shop/v1.3.0-rc.1", 3, shipped: false);
                break;
            case ReleaseWait.NextBuild:
                Built(7, "shop/v1.3.0-rc.1", 3);
                board.Story(6, "Ready", face == "hand" ? "area:shop,hand" : "area:shop").Wears(6, M13);
                break;
            case ReleaseWait.Walk:
                Built(7, "shop/v1.3.0-rc.1", 6);
                board.Story(6, "QA", face == "hand" ? "area:shop,hand" : "area:shop").Wears(6, M13);
                break;
            case ReleaseWait.Moved:
                Built(7, "shop/v1.3.0-rc.1", 3);
                break;
            case ReleaseWait.Ringless:
                break;
            default:
                throw new InvalidOperationException($"a reason the plan gives and this table holds no release for: {why}");
        }
        // A product nobody cuts here has no version a milestone names: its releases are previews.
        var versioned = why is not (ReleaseWait.NoWorker or ReleaseWait.Elsewhere or ReleaseWait.Asker);
        // The word of a press moves the issue as it is said, and a walk leaves its words there.
        var quiet = face == "awaited" || Walked(why) ? TimeSpan.FromMinutes(10) : TimeSpan.FromHours(72);
        board.Story(3, why == ReleaseWait.Walk ? "Closed" : "Merged", "area:shop").Wears(3, M13).Story(7, stage, labels, title: "Shop 1.3", subs: why == ReleaseWait.Red ? 1 : 0, quiet: quiet);
        if (versioned) board.Wears(7, M13);
        if (why == ReleaseWait.Red) board.OpenSubIssues(7, 1);
        // What main is owed, unread, holds every version that opens a line: the other product's is a fix of a line.
        var theirs = why == ReleaseWait.Unread ? "clinic/v1.0.1" : "clinic/v2.0";
        if (other.Length > 0)
        {
            board.Story(4, "Merged", "area:clinic").Wears(4, theirs).Story(9, other == "ready" ? "Ready" : "In-Progress", "release,area:clinic", title: "Clinic 2.0", quiet: TimeSpan.FromMinutes(5)).Wears(9, theirs);
        }
        if (other == "walked") Built(9, $"{(why == ReleaseWait.Unread ? theirs : "clinic/v2.0.0")}-rc.1", 4);
        if (other.Length > 0 && why == ReleaseWait.Unread) board.Tagged("clinic/v1.0.0").Line("clinic/1.0", "1.0.0");
        if (lower) board.Story(2, "Merged", "area:shop").Wears(2, "shop/v1.2").Story(8, "Ready", labels, title: "Shop 1.2");
        if (lower && versioned) board.Wears(8, "shop/v1.2");
        if (runs.Count > 0)
        {
            var rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase) { ["clinic"] = new() };
            if (why != ReleaseWait.Ringless) rings["shop"] = new();
            options = options with { Rings = rings };
        }
        return (board.Build() with { Runs = runs, WalkedElsewhere = new HashSet<int>(why == ReleaseWait.Ringless ? [7] : []) }, workers, options);
    }

    // Whatever keeps a release from its cut keeps no other from its own, past the courtesy of the turn. For
    // every reason the plan can give (ReleaseWait), beside another product's release that is ready, or whose
    // build is walked, and beside a lower version of its own: something always starts — one of the others
    // the plan reads as able to cut, or the release's own job where its press ran out — or the turn is held
    // by a live job on the release or, with no build out, by a move of it on the board inside the lapse, and
    // then the others say they wait for it. With no other able to cut nothing starts, and the plan says what
    // the release waits for. A reason added to the plan with no release here fails the table.
    [Theory]
    [MemberData(nameof(Waiting))]
    public void WhateverKeepsAReleaseFromItsCutAnotherThatCouldCutStarts(ReleaseWait why, string face, string stage, string other, bool lower)
    {
        var (board, workers, options) = Stopped(why, face, stage, other, lower);
        var released = WorkerPlanner.Released(board, board.Issues, workers, options);
        var stop = released.Stops(board.Issues.First(i => i.Number == 7), workers, board.ReleaseHolds);
        var could = board.Issues.Where(i => i.Number is 8 or 9 && released.Stops(i, workers, board.ReleaseHolds) is null).Select(i => i.Number).ToList();
        var cutting = stage == "In-Progress" && why != ReleaseWait.NoProduct;
        var held = cutting && face == "awaited";

        var plan = WorkerPlanner.Make(board, workers, options);

        var others = Asked(plan).Where(a => a != 7).ToList();
        Assert.NotNull(stop);
        if (!lower) Assert.Equal(why, stop.Value.Why);
        if (other.Length > 0) Assert.Contains(9, could);
        Assert.Equal(face == "overdue", Asked(plan).Contains(7));
        Assert.All(others, o => Assert.Contains(o, could));
        if (held) Assert.Empty(others);
        else if (face != "overdue") Assert.Equal(Math.Min(1, could.Count), others.Count);
        if (held) Assert.All(could, c => Assert.Contains(plan.Notes, n => n.StartsWith($"release #{c} ", StringComparison.Ordinal) && n.Contains(" waits its turn behind release #7 (Shop 1.3)", StringComparison.Ordinal)));
        if (face != "overdue") Assert.Contains(stop.Value.Note, plan.Notes);
        Assert.Equal(cutting && !held && face != "overdue", plan.Notes.Contains(Walked(why) ? "release #7 (Shop 1.3) gives the turn up: no job runs it, and its build is out" : GivesUp));
    }

    // From any state of that table, with the clock past the lapse and no job alive, every release able to
    // cut starts within as many passes as there are releases — each job that starts ending with nothing
    // cut, its release left in its cut and resting on this machine (HarnessLoop.BackedOff), which is the
    // most a pass can be made to wait for.
    [Theory]
    [MemberData(nameof(Waiting))]
    public void PastTheLapseWithNoJobAliveEveryReleaseAbleToCutStartsWithinAsManyPassesAsThereAreReleases(ReleaseWait why, string face, string stage, string other, bool lower)
    {
        var (read, workers, options) = Stopped(why, face, stage, other, lower);
        var lapse = Markers.ClaimLapse + TimeSpan.FromMinutes(1);
        var board = read with { ReadAt = read.ReadAt + lapse, LockHolders = new Dictionary<int, LockHolder>() };
        var released = WorkerPlanner.Released(board, board.Issues, workers, options);
        var able = board.Issues.Where(i => i.Number is 8 or 9 && released.Stops(i, workers, board.ReleaseHolds) is null).Select(i => i.Number).ToList();
        var rests = new HashSet<int>();

        for (var pass = read.Issues.Count(i => i.Has("release")); pass > 0; pass--)
        {
            var started = Asked(WorkerPlanner.Make(board, workers, options, (_, item) => item is null || !rests.Contains(item.Story ?? 0)));
            rests.UnionWith(started);
            var at = board.ReadAt;
            // The job of a press that ran out says so, and its issue takes `hand`; any other leaves its release in its cut.
            board = board with
            {
                ReadAt = at + lapse,
                Issues = [.. board.Issues.Select(i => !started.Contains(i.Number) ? i
                    : board.Dispatched.ContainsKey(i.Number) ? i with { Labels = i.Labels.Append(Labels.Hand).ToHashSet() }
                    : i with { Stage = Stages.InProgress, TouchedAt = at })],
                Dispatched = board.Dispatched.Where(d => !started.Contains(d.Key)).ToDictionary(),
            };
        }

        if (other.Length > 0) Assert.Contains(9, able);
        Assert.All(able, release => Assert.Contains(release, rests));
    }
}
