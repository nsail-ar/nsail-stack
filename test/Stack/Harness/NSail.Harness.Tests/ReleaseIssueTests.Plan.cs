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
        var plan = Plan(new Fixture().Story(3, "Merged", "area:shop", parent: 7).Story(7, "Ready", Release, subs: 1).Version(7, "1.3"));

        var item = Assert.Single(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Equal(7, item.Story);
        Assert.Equal("shop", item.Product);
        Assert.Equal("release-shop", item.Worker);
        Assert.Equal(ReleaseJob.AskedBy(7), item.Why);
        Assert.DoesNotContain(plan.Items, i => i.Story == 7 && i.Kind != WorkKind.Release);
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

    // Whatever hangs from it: its stories and the reds its cut found are its children, and its analysis is still its own.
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
    public void AChildThatHasNotLandedHoldsItAndTheNoteNamesIt()
    {
        var plan = Plan(new Fixture().Story(3, "Ready", "area:shop", parent: 7).Story(4, "Merged", parent: 7).Story(7, "Ready", Release, title: "Shop 1.3", subs: 2).Version(7, "1.3"));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Contains("release #7 (Shop 1.3) waits for #3", plan.Notes);
    }

    [Fact]
    public void ABlockerThatDoesNotHangFromItHoldsItToo()
    {
        var plan = Plan(new Fixture().Story(5, "Review").Story(7, "Ready", Release, title: "Shop 1.3", blockers: [5]).Version(7, "1.3"));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Contains("release #7 (Shop 1.3) waits for #5", plan.Notes);
    }

    // A story merged into a pinned repository lands in the product once a release of that repository holds it.
    [Fact]
    public void AStoryMergedWhereAPinHasNotBroughtItHoldsIt()
    {
        var plan = Plan(new Fixture().Story(5, "Merged", "area:stack", parent: 7).Story(7, "Ready", Release, title: "Shop 1.3", subs: 1).AwaitingRelease(5));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Contains("release #7 (Shop 1.3) waits for #5", plan.Notes);
    }

    // A child in another repository is no story of the board's read: open, it holds the release.
    [Fact]
    public void AnOpenChildTheBoardDoesNotReadHoldsIt()
    {
        var plan = Plan(new Fixture().Story(3, "Merged", parent: 7).Story(7, "Ready", Release, title: "Shop 1.3", subs: 2).OpenSubIssues(7, 2));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Contains("release #7 (Shop 1.3) waits for a sub-issue the board does not read", plan.Notes);
    }

    [Theory]
    [InlineData("Ready", false)]
    [InlineData("Merged", true)]
    public void AnEpicThatHangsFromItIsResolvedWhenEveryStoryUnderItIs(string last, bool due)
    {
        var plan = Plan(new Fixture().Story(3, "Backlog", subs: 2, parent: 7).Story(31, "QA", parent: 3).Story(32, "Backlog", subs: 1, parent: 3).Story(321, last, "hand", parent: 32)
            .Story(7, "Ready", Release, title: "Shop 1.3", subs: 1).Version(7, "1.3"));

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
        var plan = WorkerPlanner.Make(new Fixture().Story(41, "QA", "area:shop", parent: 7).Story(7, "QA", Release, title: "Shop 1.3", subs: 2, ownPercent: 50).Version(7, "1.3").ReleasePublished(7).Build(),
            ClosingEpics, Asking);

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.DoesNotContain(plan.Chores, c => c.Story == 7);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("#7", StringComparison.Ordinal));
    }

    // The keeper that closes an epic whose children are all closed closes a published release, and says the
    // version is walked; one that has not published closes by its cut alone.
    [Theory]
    [InlineData(true, 100, true)]
    [InlineData(true, 50, false)]
    [InlineData(false, 100, false)]
    public void APublishedReleaseClosesWhenItsLastChildClosesAndNotBefore(bool published, double closed, bool closes)
    {
        var board = new Fixture().Story(7, published ? "QA" : "In-Progress", Release, title: "Shop 1.3", subs: 2, ownPercent: closed).Version(7, "1.3");
        if (published) board.ReleasePublished(7);

        var plan = WorkerPlanner.Make(board.Build(), ClosingEpics, Asking);

        var chores = plan.Chores.Where(c => c.Story == 7).Select(c => (c.Kind, c.Value)).ToList();
        if (closes) Assert.Equal([(ChoreKind.MoveStage, "Closed"), (ChoreKind.Close, ""), (ChoreKind.Comment, "Every story that hangs from this release is closed: the version is walked.")], chores);
        else Assert.Empty(chores);
    }

    // What holds another release is that this one published, not that its stories are walked.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReleaseThatPublishedHoldsNoReleaseItBlocksNorALaterVersion(bool published)
    {
        var board = new Fixture().Story(41, "QA", "area:shop", parent: 7).Story(7, "QA", Release, title: "Shop 1.3", subs: 1).Version(7, "1.3")
            .Story(8, "Ready", Release, title: "Shop 1.4", blockers: [7]).Version(8, "1.4");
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

    // A closed epic is in no read of the open stories: what hangs from it is the release's all the same.
    [Fact]
    public void AClosedEpicBetweenThemHidesNoOpenStoryFromTheRelease()
    {
        var board = new Fixture().Story(2, "Ready").Story(3, "Ready", "area:shop", parent: 5).Story(7, "Ready", Release, title: "Shop 1.3", subs: 1, blockers: [2]).OpenSubIssues(7, 0).Version(7, "1.3");

        var hidden = Plan(board);
        var plan = Plan(board.Above(5, 7));

        Assert.Contains("release #7 (Shop 1.3) waits for #2", hidden.Notes);
        Assert.True(Built(hidden, 3));
        Assert.Contains("release #7 (Shop 1.3) waits for #3, #2", plan.Notes);
        Assert.False(Built(plan, 3));
        Assert.Contains("#3 waits: its release #7 is blocked by #2", plan.Notes);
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

    // The red its own cut filed hangs from it and is no scope, and the release is the red's job's while it is
    // open: under a hold or another job's lock, the release waits with it and no pass runs its suite again.
    [Theory]
    [InlineData("p1,ruling")]
    [InlineData("p1,blocked")]
    [InlineData("p1")]
    public void BesideAnOpenRedOfItsOwnCutTheReleaseWaitsAndTheRedIsNoScope(string labels)
    {
        var plan = Plan(new Fixture().Story(3, "Merged", parent: 7).Story(9, "Analyze", labels, title: "Regression red on main (Shop)", parent: 7)
            .Story(7, "In-Progress", Release, title: "Shop 1.3", subs: 2).OpenSubIssues(7, 2).HeldBy(9, "box2"));

        Assert.DoesNotContain(plan.Items, i => i.Story == 7);
        Assert.Equal(["release #7 (Shop 1.3) waits for its red #9"], plan.Notes.Where(n => n.StartsWith("release #7", StringComparison.Ordinal)));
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

    // A version field of another type reads as no version: cut so, every release would be a preview.
    [Fact]
    public void WhereTheVersionFieldIsNoTextFieldNoReleaseIsCutAndThePlanSaysIt()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).VersionMistyped(7).Story(8, "Backlog", Release).VersionMistyped(8).Story(9, "Ready", "release,area:clinic"));

        Assert.Equal([9], plan.Items.Where(i => i.Kind == WorkKind.Release).Select(i => i.Story!.Value));
        Assert.Contains("the board's version field (Board:VersionField) is no text field: the version of #7, #8 cannot be read — no release job takes them", plan.Notes);
    }

    // An issue left asking for a version the product already published will never publish it.
    [Fact]
    public void AnIssueAskingForAVersionAlreadyPublishedHoldsNoLaterOne()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).Version(7, "1.4").Story(8, "Backlog", Release).Version(8, "v1.3").Tagged("shop/v1.3.0"));

        Assert.Contains(plan.Items, i => i.Story == 7 && i.Kind == WorkKind.Release);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("to publish", StringComparison.Ordinal));
    }

    // Cut from main, a version that opens a later line would publish without a fix its earlier line holds and main does not.
    [Fact]
    public void AReleaseThatOpensALineWaitsWhileMainLacksAFixOfAnEarlierLineOfItsProduct()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).Version(7, "1.4").Story(3, "Ready", "area:shop").OwesMain(3, "release/shop/1.3"));

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Contains("release #7 waits for #3: main lacks the fix of 1.3", plan.Notes);
        Assert.Contains(plan.Items, i => i.Story == 3 && i.Kind == WorkKind.Dev);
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
        var board = new Fixture().Story(7, "Ready", Release).Version(7, version).Story(3, "Ready", "area:shop");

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
        var board = new Fixture().Story(7, "Ready", Release).Version(7, version).Story(8, "Backlog", Release).Version(8, other);

        var plan = Plan(tagged is null ? board : board.Tagged(tagged));

        Assert.Equal(waits is null, plan.Items.Any(i => i.Kind == WorkKind.Release && i.Story == 7));
        if (waits is not null) Assert.Contains(waits, plan.Notes);
        else Assert.DoesNotContain(plan.Notes, n => n.Contains("to publish", StringComparison.Ordinal));
    }

    [Fact]
    public void OfTwoVersionsOfAProductTheLowerPublishesFirstWhereverItStands()
    {
        var plan = Plan(new Fixture().Story(7, "Ready", Release).Version(7, "1.4").Story(8, "Backlog", Release).Version(8, "v1.3"));

        Assert.Empty(plan.Items);
        Assert.Contains("release #7 waits for #8 (1.3.0) to publish", plan.Notes);
    }

    [Fact]
    public void APreviewAndAnotherProductsReleaseWaitForNoVersion()
    {
        var plan = Plan(new Fixture().Story(6, "Ready", Release).Story(8, "Backlog", Release).Version(8, "1.3.0")
            .Story(9, "Ready", "release,area:clinic", subs: 1).Version(9, "2.0").Story(10, "Merged", parent: 9));

        Assert.Equal([(6, "shop"), (9, "clinic")], plan.Items.Where(i => i.Kind == WorkKind.Release).Select(i => (i.Story!.Value, i.Product!)));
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
        var board = (version is null ? fixture : fixture.Version(7, version)).Build();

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
}
