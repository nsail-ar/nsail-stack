// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A product whose cut failed has an open red story; until it ships, the release's own work (its
// fix, main's gate, its own cut) takes the first turn and the line runs behind it. It holds no merge.
public class ReleaseAndonTests
{
    const string ShopRed = "Regression red on main (Shop)";

    static PlannerOptions Options(int wip = 0)
    {
        return new PlannerOptions(Gate: true) { WipLimit = wip };
    }

    // A red shop story, and around it every kind of work the harness could start.
    static Fixture Lit(string stage = "Ready")
    {
        return new Fixture().Story(1, stage, title: ShopRed)
            .Story(2, "Ready", "p1").Story(3, "Ready").Story(4, "Ready", "bug")
            .Story(5, "In-Progress").Pr(5, 50, gate: CiState.Red)
            .Story(6, "In-Progress").Pr(6, 60)
            .Story(7, "Released")
            .Story(8, "Analyze");
    }

    [Fact]
    public void AFailedCutPutsTheReleasesWorkFirstAndTheLineRunsBehindIt()
    {
        var plan = SampleWorkers.Plan(Lit().Release(1, sha: null).Due("release-clinic.yml").Due("release-shop.yml").Build(), Options());

        var lit = Assert.Single(plan.Andon);
        Assert.Equal("Shop", lit.Product);
        Assert.Equal(1, lit.Story);
        var goesOn = Assert.Single(plan.Items, i => i.Story == 1);
        Assert.Equal((WorkKind.Release, "shop", ReleaseAndon.Tier), (goesOn.Kind, goesOn.Product, goesOn.Tier));
        Assert.Contains(plan.Items, i => i.Story == 2);
        Assert.Contains(plan.Items, i => i.Story == 8 && i.Kind == WorkKind.Analyze);
        Assert.Contains(plan.Items, i => i.Kind == WorkKind.Release && i.Product == "clinic");
        Assert.All(plan.Items.Where(i => i.Story is not (null or 1)), i => Assert.NotEqual(ReleaseAndon.Tier, i.Tier));
        Assert.Contains(plan.Notes, n => n.Contains("its work goes first", StringComparison.Ordinal));
    }

    [Fact]
    public void TheRedIsItsReleaseJobsAtEveryStepAndGoesBeforeAnythingElse()
    {
        var analyze = SampleWorkers.Plan(Lit("Analyze").Release(1, sha: null).Build(), Options());
        var pr = SampleWorkers.Plan(Lit("In-Progress").Release(1, sha: null).Pr(1, 10, gate: CiState.Red).Build(), Options());
        var read = SampleWorkers.Plan(Lit("In-Progress").Release(1, sha: null).Pr(1, 10, gate: CiState.Green).Build(), Options());

        Assert.All(new[] { analyze, pr, read }, p => Assert.Equal(WorkKind.Release, Assert.Single(p.Items, i => i.Story == 1).Kind));
        Assert.All(new[] { analyze, pr, read }.SelectMany(p => p.Items), i => Assert.Equal(i.Story == 1, i.Tier == ReleaseAndon.Tier));
    }

    [Fact]
    public void ARedMainsStoryIsReleaseWorkToo()
    {
        var plan = SampleWorkers.Plan(Lit().Story(9, "Ready", title: "CI red on main").Build(), Options());

        Assert.Contains(plan.Items, i => i.Story == 9 && i.Tier == ReleaseAndon.Tier);
    }

    [Fact]
    public void MainsGateAfterTheMergeIsReleaseWork()
    {
        var board = Lit("Merged").Build() with { MainSha = "newhead", MainGated = "oldhead" };

        var plan = SampleWorkers.Plan(board, Options());

        Assert.Contains(plan.Items, i => i.Kind == WorkKind.Main && i.Tier == ReleaseAndon.Tier);
    }

    [Fact]
    public void TheMergedFixIsCutOnItsReleaseBranch()
    {
        var plan = SampleWorkers.Plan(Lit("Merged").Release(1).Build(), Options());

        var cut = Assert.Single(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Equal(1, cut.Story);
        Assert.Equal(ReleaseAndon.Tier, cut.Tier);
    }

    [Fact]
    public void JobsAlreadyRunningAreLeftAlone()
    {
        var board = Lit().Flying(dev: [3], reviewPrs: [60], analyze: [8]).Build();

        var plan = SampleWorkers.Plan(board, Options());

        Assert.DoesNotContain(plan.Items, i => i.Story is 3 or 6 or 8);
        Assert.DoesNotContain(plan.Chores, c => c.Story is 3 or 6 or 8);
        Assert.Single(plan.Andon);
    }

    [Fact]
    public void ARunningJobOfTheReleaseIsNotPlannedTwice()
    {
        var plan = SampleWorkers.Plan(Lit().Flying(dev: [1]).Build(), Options());

        Assert.DoesNotContain(plan.Items, i => i.Story == 1);
    }

    [Fact]
    public void TheWipLimitDoesNotHoldReleaseWork()
    {
        var full = Lit().Story(10, "In-Progress").Pr(10, 100, gate: CiState.Pending).Story(11, "In-Progress").Pr(11, 110, gate: CiState.Pending);

        var plan = SampleWorkers.Plan(full.Release(1, sha: null).Build(), Options(wip: 2));

        Assert.Contains(plan.Items, i => i.Kind == WorkKind.Release && i.Story == 1);
        Assert.DoesNotContain(plan.Items, i => i.Story is 2 or 3);
        Assert.Contains(plan.Notes, n => n.Contains("no new story starts", StringComparison.Ordinal));
    }

    [Fact]
    public void WithoutTheAndonTheSameLimitHoldsTheSameStory()
    {
        var full = new Fixture().Story(1).Story(10, "In-Progress").Pr(10, 100, gate: CiState.Pending).Story(11, "In-Progress").Pr(11, 110, gate: CiState.Pending);

        var plan = SampleWorkers.Plan(full.Build(), Options(wip: 2));

        Assert.Empty(plan.Andon);
        Assert.DoesNotContain(plan.Items, i => i.Story == 1);
    }

    [Fact]
    public void TheAndonLiftsWhenTheFixShips()
    {
        var merged = SampleWorkers.Plan(Lit("Merged").Published("shop", "shop/v1.3.0").Build(), Options());
        var shipped = SampleWorkers.Plan(Lit("Released").Build(), Options());

        Assert.Single(merged.Andon);
        Assert.Contains(merged.Items, i => i.Kind == WorkKind.Ship && i.Tag == "shop/v1.3.0" && i.Tier == ReleaseAndon.Tier);
        Assert.Empty(shipped.Andon);
        Assert.Contains(shipped.Items, i => i.Story is 2 or 3 or 4);
        Assert.DoesNotContain(shipped.Items, i => i.Tier == ReleaseAndon.Tier);
    }

    [Fact]
    public void AFixTheProductAlreadyPublishedHoldsNothingWhateverTheWalkDid()
    {
        var shipped = SampleWorkers.Plan(Lit("Merged").FixShipped(1).Build(), Options());

        Assert.Empty(shipped.Andon);
        Assert.Contains(shipped.Items, i => i.Story is 2 or 3 or 4);
    }

    [Fact]
    public void AClosedRedStoryIsNoLongerOnTheBoardAndHoldsNothing()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(2, "Ready", "p1").Build(), Options());

        Assert.Empty(plan.Andon);
        Assert.Contains(plan.Items, i => i.Story == 2);
    }

    // The reader's half: a red story in Merged is out once its product published a release after the merge.
    // Each call is a fresh reader, as after a restart. `enabled`: this machine cuts Shop; the fleet's
    // other machine does when not.
    static async Task<(List<ReleaseCandidate> Candidates, HashSet<int> Shipped)> RedFixes(DateTimeOffset mergedAt, params Release[] releases)
    {
        return await RedFixes(mergedAt, true, releases);
    }

    static async Task<(List<ReleaseCandidate> Candidates, HashSet<int> Shipped)> RedFixes(DateTimeOffset mergedAt, bool enabled, params Release[] releases)
    {
        return await RedFixes(mergedAt, enabled, "", 0, releases);
    }

    static Task<(List<ReleaseCandidate> Candidates, HashSet<int> Shipped)> RedFixes(DateTimeOffset mergedAt, bool enabled, string labels, int runs, params Release[] releases)
    {
        return RedFixes(mergedAt, enabled, labels, runs, releases, null);
    }

    // `holding`: the repository has a line's work, and these are the tags that hold the fix.
    static async Task<(List<ReleaseCandidate> Candidates, HashSet<int> Shipped)> RedFixes(DateTimeOffset mergedAt, bool enabled, string labels, int runs, Release[] releases, string[]? holding)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Workers["release-shop"] = new WorkerOptions { Type = "Release", Enabled = enabled, Product = "Shop", Workflow = "release-shop.yml" };
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergeOf"] = _ => Task.FromResult<Merge?>(new Merge("fixsha", mergedAt)),
            ["RunsSince"] = _ => Task.FromResult(runs),
            ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
            ["Login"] = _ => Task.FromResult("harness"),
            ["Holds"] = a => Task.FromResult(holding!.Contains((string)a[0]!) && (string)a[1]! == "fixsha"),
        });
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        if (holding is not null) repos.Lines();
        var reader = new SnapshotReader(new MemoryBoard(), repos, null!, options);
        var issues = new Fixture().Story(1, "Merged", labels, title: ShopRed).Build().Issues.ToList();
        return await reader.ReadRedFixes(issues, Flight.Empty, releases, CancellationToken.None);
    }

    // A fix merged in a pinned repository: the default repository has no merge of the story, and the
    // commit that moved the pin (an hour after the merge) is where its work reached the default branch.
    static async Task<List<ReleaseCandidate>> PinnedFix(DateTimeOffset mergedAt, bool pinned)
    {
        var lib = new RepositoryOptions { Name = "acme/lib", Label = "area:lib", Pin = new PinOptions { File = "pin.props", Pattern = "<V>([^<]+)</V>", Ref = "v{version}" } };
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }, lib] };
        options.Workers["release-shop"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml" };
        var app = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/app",
            ["Login"] = _ => Task.FromResult("harness"),
            ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
            ["Changes"] = _ => Task.FromResult<IReadOnlyList<Merge>>(pinned ? [new Merge("bump", mergedAt.AddHours(1))] : []),
            ["FileAt"] = _ => Task.FromResult<string?>("<V>1.0.1</V>"),
            ["RunsSince"] = a => Task.FromResult((DateTimeOffset)a[1]! == mergedAt.AddHours(1) ? 0 : 9),
            ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
        });
        var libRepo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/lib",
            ["MergeOf"] = _ => Task.FromResult<Merge?>(new Merge("fixsha", mergedAt)),
            ["Holds"] = a => Task.FromResult((string)a[0]! == "v1.0.1"),
        });
        var reader = new SnapshotReader(new MemoryBoard(), new RepositorySet([(app, options.Repositories[0]), (libRepo, lib)]), null!, options);
        var issues = new Fixture().Story(1, "Merged", title: ShopRed).Build().Issues.ToList();
        return (await reader.ReadRedFixes(issues, Flight.Empty, [], CancellationToken.None)).Candidates;
    }

    // Whether the product published since the fix merged could not be read: the red is neither shipped nor cut
    // again on that pass, which says so.
    [Fact]
    public async Task AMergedFixWhoseProductsNewestReleaseCouldNotBeReadStaysAsItStands()
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Workers["release-shop"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml" };
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergeOf"] = _ => Task.FromResult<Merge?>(new Merge("fixsha", DateTimeOffset.UtcNow.AddHours(-3))),
            ["RunsSince"] = _ => Task.FromResult(0),
            ["LatestRelease"] = _ => Task.FromException<Release?>(new ProviderException("the read failed", 502)),
            ["Login"] = _ => Task.FromResult("harness"),
        });
        var reader = new SnapshotReader(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), null!, options);
        var issues = new Fixture().Story(1, "Merged", title: ShopRed).Build().Issues.ToList();
        var unread = new List<string>();

        var (candidates, shipped) = await reader.ReadRedFixes(issues, Flight.Empty, [], CancellationToken.None, unread: unread);

        Assert.Empty(candidates);
        Assert.Empty(shipped);
        Assert.Equal("#1: whether Shop published since its fix merged could not be read: it stays as it stands until it is", Assert.Single(unread));
    }

    [Fact]
    public async Task AFixMergedInAPinnedRepositoryIsCutOnceItsPinLands()
    {
        var merged = DateTimeOffset.UtcNow.AddHours(-3);

        var waiting = await PinnedFix(merged, pinned: false);
        var landed = await PinnedFix(merged, pinned: true);

        Assert.Empty(waiting);
        Assert.Equal(new ReleaseCandidate(1, "release-shop.yml", "bump"), Assert.Single(landed));
    }

    // A red in Merged with no merge on the default branch, and the merged PRs of it the repository lists.
    static async Task<List<ReleaseCandidate>> Unlanded(string labels, params PrRef[] merged)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Workers["release-shop"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml" };
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_DefaultBranch"] = _ => "main",
            ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
            ["PrsOf"] = _ => Task.FromResult<IReadOnlyList<PrRef>>(merged),
            ["Login"] = _ => Task.FromResult("harness"),
        });
        var board = new MemoryBoard();
        board.Add(1, ShopRed, stage: "Merged");
        var reader = new SnapshotReader(board, new RepositorySet([(repo, options.Repositories[0])]), null!, options);
        var issues = new Fixture().Story(1, "Merged", labels, title: ShopRed).Build().Issues.ToList();
        return (await reader.ReadRedFixes(issues, Flight.Empty, [], CancellationToken.None)).Candidates;
    }

    // The fix merged into a release branch: no merge is coming on the default one, and the job is sent to
    // say so, once (it leaves `hand`). With no PR merged anywhere the story was only moved, and nothing is sent.
    [Fact]
    public async Task AMergedRedWhoseOnlyPrMergedIntoAnotherBranchGoesToItsReleaseJobUntilAHandHoldsIt()
    {
        var astray = new PrRef(70, "app#1: the fix", "story/app-1", DateTimeOffset.UtcNow, "acme/app", "onbranch", "release/shop/20261222");

        Assert.Equal(new ReleaseCandidate(1, "release-shop.yml", null), Assert.Single(await Unlanded("", astray)));
        Assert.Empty(await Unlanded("hand", astray));
        Assert.Empty(await Unlanded(""));
    }

    [Fact]
    public async Task AReleaseOfTheProductAfterTheMergeShipsTheFix()
    {
        var merged = DateTimeOffset.UtcNow.AddHours(-2);

        var (candidates, shipped) = await RedFixes(merged, new Release("shop/v1.4.0", merged.AddHours(1)));

        Assert.Equal([1], shipped);
        Assert.Empty(candidates);
    }

    // A fix of a line is cut from the line's branch: published after the red's fix merged on main, it ships that fix only
    // if its tag holds it. A version cut from main since ships it, whatever fix of a line came later.
    [Theory]
    [InlineData("shop/v1.3.1", "", false)]
    [InlineData("shop/v1.3.1", "shop/v1.3.1", true)]
    [InlineData("shop/v1.3.1 shop/v1.4.0", "", true)]
    [InlineData("shop/v1.3.2 shop/v1.3.1", "shop/v1.3.1", true)]
    public async Task AFixOfALinePublishedAfterTheMergeShipsTheRedsFixOnlyIfItsTagHoldsIt(string published, string holding, bool ships)
    {
        var merged = DateTimeOffset.UtcNow.AddHours(-3);
        var releases = published.Split(' ').Select((tag, older) => new Release(tag, merged.AddHours(2).AddMinutes(-older))).ToArray();

        var (candidates, shipped) = await RedFixes(merged, true, "", 0, releases, holding.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(ships ? [1] : [], shipped);
        Assert.Equal(ships, candidates.Count == 0);
    }

    [Fact]
    public async Task AReleaseAfterTheMergeShipsTheFixOnAMachineThatDoesNotCutTheProduct()
    {
        var merged = DateTimeOffset.UtcNow.AddHours(-2);

        var (candidates, shipped) = await RedFixes(merged, false, new Release("shop/v1.4.0", merged.AddHours(1)));
        var plan = SampleWorkers.Plan(Lit("Merged").FixShipped(1).Build(), Options());

        Assert.Equal([1], shipped);
        Assert.Empty(candidates);
        Assert.Empty(plan.Andon);
    }

    [Fact]
    public async Task AMachineThatDoesNotCutTheProductOffersNoCutOfItsFix()
    {
        var merged = DateTimeOffset.UtcNow.AddHours(-2);

        var (candidates, shipped) = await RedFixes(merged, false, new Release("shop/v1.3.0", merged.AddHours(-1)));

        Assert.Empty(shipped);
        Assert.Empty(candidates);
    }

    [Fact]
    public async Task AReleaseBeforeTheMergeOrOfAnotherProductDoesNot()
    {
        var merged = DateTimeOffset.UtcNow.AddHours(-2);

        var (candidates, shipped) = await RedFixes(merged, new Release("shop/v1.3.0", merged.AddHours(-1)), new Release("clinic/v2.0.0", merged.AddHours(1)));

        Assert.Empty(shipped);
        Assert.Equal([1], candidates.Select(c => c.Story));
    }

    [Fact]
    public void AStoryInQaOrClosedHoldsNothing()
    {
        Assert.Empty(SampleWorkers.Plan(Lit("QA").Build(), Options()).Andon);
        Assert.Empty(SampleWorkers.Plan(Lit("Closed").Build(), Options()).Andon);
    }

    [Fact]
    public void AnotherProductsShipIsNotReleaseWork()
    {
        var plan = SampleWorkers.Plan(Lit().Published("clinic", "clinic/v2.0.0").Build(), Options());

        Assert.NotEqual(ReleaseAndon.Tier, Assert.Single(plan.Items, i => i.Kind == WorkKind.Ship).Tier);
    }

    [Fact]
    public void TheRedStoryWaitingOnAHandSaysSo()
    {
        var plan = SampleWorkers.Plan(Lit().Build(), Options());
        var held = SampleWorkers.Plan(new Fixture().Story(1, "Ready", "ruling", title: ShopRed).Story(2, "Ready").Build(), Options());

        Assert.Contains("builder", Assert.Single(plan.Andon).Waits, StringComparison.Ordinal);
        Assert.Contains("`ruling`", Assert.Single(held.Andon).Waits, StringComparison.Ordinal);
        Assert.DoesNotContain(held.Items, i => i.Story == 1);
    }

    [Fact]
    public void ALitAndonCarriesItsRedStorysTitle()
    {
        var plan = SampleWorkers.Plan(Lit().Build(), Options());

        Assert.Equal(ShopRed, Assert.Single(plan.Andon).Title);
    }

    // Each wait the andon tells apart, as data beside its sentence: the hold it rests on, or the stage.
    [Theory]
    [InlineData("Ready", "ruling", Andon.Hand, "ruling", "a hand: #1 wears `ruling`")]
    [InlineData("In-Progress", "hand", Andon.Hand, "hand", "a hand: #1 wears `hand`")]
    [InlineData("Ready", "blocked", Andon.Hand, "blocked", "a hand: #1 wears `blocked`")]
    [InlineData("In-Progress", "stalled", Andon.Hand, "stalled", "a hand: #1 wears `stalled`")]
    [InlineData("Merged", "unwalkable", Andon.Hand, "unwalkable", "a hand: #1 wears `unwalkable`")]
    [InlineData("Merged", "", Andon.Cut, null, "the cut: the fix of #1 merged")]
    [InlineData("In-Progress", "", Andon.Fix, null, "the fix of #1: its PR, then its merge")]
    [InlineData("Review", "", Andon.Fix, null, "the fix of #1: its PR, then its merge")]
    [InlineData("Ready", "", Andon.Builder, null, "a builder for the fix of #1")]
    [InlineData("Analyze", "", Andon.Analysis, null, "the analysis of #1 (Analyze)")]
    public void ALitAndonCarriesItsWaitAndWhatItRestsOn(string stage, string labels, string wait, string? hold, string waits)
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, stage, labels, title: ShopRed).Build(), Options());

        var andon = Assert.Single(plan.Andon);
        Assert.Equal(wait, andon.Wait);
        Assert.Equal(hold, andon.Hold);
        Assert.Equal(stage, andon.Stage);
        Assert.Equal(waits, andon.Waits);
    }

    [Fact]
    public void ALitAndonWithNothingToStartAndNothingRunningStandsStillSinceItsFirstSuchPass()
    {
        var now = DateTimeOffset.UtcNow;
        var held = SampleWorkers.Plan(new Fixture().Story(1, "Ready", "ruling", title: ShopRed).Story(2, "Ready").Build(), Options());
        var working = SampleWorkers.Plan(Lit().Release(1, sha: null).Build(), Options());
        var unlit = SampleWorkers.Plan(new Fixture().Build(), Options());

        Assert.Equal(now, HarnessLoop.StillSince(null, held, nothingOfItRuns: true, now));
        Assert.Equal(now.AddHours(-1), HarnessLoop.StillSince(now.AddHours(-1), held, nothingOfItRuns: true, now));
        Assert.Null(HarnessLoop.StillSince(now.AddHours(-1), held, nothingOfItRuns: false, now));
        Assert.Null(HarnessLoop.StillSince(now.AddHours(-1), working, nothingOfItRuns: true, now));
        Assert.Null(HarnessLoop.StillSince(null, unlit, nothingOfItRuns: true, now));
    }

    // A red story nothing can work (a hand holds it), and around it the line's own work.
    static Fixture Stuck()
    {
        return new Fixture().Story(1, "Ready", "ruling", title: ShopRed)
            .Story(2, "Ready", "p1").Story(3, "Ready").Story(4, "Ready", "bug");
    }

    [Fact]
    public void AnAndonNothingCanWorkLeavesTheLineRunning()
    {
        var plan = SampleWorkers.Plan(Stuck().Build(), Options());

        Assert.Single(plan.Andon);
        Assert.Equal([2, 3, 4], plan.Items.Select(i => i.Story!.Value).Order());
        Assert.DoesNotContain(plan.Items, i => i.Tier == ReleaseAndon.Tier);
    }

    [Fact]
    public void BesideTheLineTheReleasesWorkIsTheMostUrgent()
    {
        var plan = SampleWorkers.Plan(Lit().Release(1, sha: null).Build(), Options());

        Assert.Equal(ReleaseAndon.Tier, Assert.Single(plan.Items, i => i.Story == 1).Tier);
        Assert.Contains(plan.Items, i => i.Story == 2 && i.Tier != ReleaseAndon.Tier);
    }

    [Fact]
    public void TheWipLimitHoldsTheLineBehindAnAndonAsItDoesWithNone()
    {
        var board = Stuck().Story(5, "In-Progress").Pr(5, 50).Story(6, "In-Progress").Pr(6, 60).Build();

        var plan = SampleWorkers.Plan(board, Options(wip: 2));

        Assert.DoesNotContain(plan.Items, i => i.Story is 2 or 3);
        Assert.Contains(plan.Items, i => i.Story == 4);
        Assert.Contains(plan.Notes, n => n.Contains("no new story starts until one closes", StringComparison.Ordinal));
    }

    [Fact]
    public void TheLinesOwnWorkAndMainsGateAreNoSignThatTheReleaseMoves()
    {
        var now = DateTimeOffset.UtcNow;
        var open = SampleWorkers.Plan(Stuck().Build(), Options());
        var gate = new WorkItem(WorkKind.Main, null, null, ReleaseAndon.Tier, "main moved");
        var cut = new WorkItem(WorkKind.Release, null, null, ReleaseAndon.Tier, "the day's cut", "release-shop.yml");

        Assert.NotEmpty(open.Items);
        Assert.Equal(now.AddHours(-1), HarnessLoop.StillSince(now.AddHours(-1), open, nothingOfItRuns: true, now));
        Assert.False(HarnessLoop.OfTheRelease(gate));
        Assert.True(HarnessLoop.OfTheRelease(cut));
        Assert.False(HarnessLoop.OfTheRelease(open.Items[0]));
    }

    // The reviewer read it clean and its green lapsed: the head stands approved.
    static Fixture Approved(Fixture board)
    {
        return board.Story(20, "In-Progress").Pr(20, 200, word: "approved", gate: CiState.Green);
    }

    [Fact]
    public void AnApprovedHeadLandsWhileTheReleaseIsRed()
    {
        var lit = SampleWorkers.Plan(Approved(Lit()).Build(), Options());

        var lands = Assert.Single(lit.Items, i => i.Story == 20);
        Assert.Equal(WorkKind.Review, lands.Kind);
        Assert.Equal(200, lands.Pr);
        Assert.Equal(WorkerPlanner.Lands, lands.Why);
    }

    [Fact]
    public void AnApprovedHeadInAnotherRepositoryIsNotThisReviewersToLand()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(20, "In-Progress").Pr(20, 200, word: "approved", repo: "acme/other").Build(), Options());

        Assert.DoesNotContain(plan.Items, i => i.Story == 20);
    }

    [Fact]
    public void AMachineThatCutsNothingSeesTheFleetsRedRelease()
    {
        var workers = SampleWorkers.Workers.Where(w => w.Kind != WorkKind.Release).ToList();
        var blind = WorkerPlanner.Make(Approved(Lit()).Build(), workers, Options());
        var told = WorkerPlanner.Make(Approved(Lit()).Build(), workers, Options() with { ReleaseProducts = ["Shop"] });

        Assert.Empty(blind.Andon);
        Assert.Equal("Shop", Assert.Single(told.Andon).Product);
        Assert.DoesNotContain(told.Items, i => i.Story == 1);
        Assert.NotEqual(ReleaseAndon.Tier, Assert.Single(told.Items, i => i.Story == 20).Tier);
    }

    [Fact]
    public void TheAndonIsTheMostUrgentTurn()
    {
        Assert.True(Planner.Rank(ReleaseAndon.Tier) < Planner.Rank("bug"));
    }

    [Fact]
    public void TakeNewOffStillHoldsTheStoryTheAndonStarts()
    {
        var plan = SampleWorkers.Plan(Lit().Story(9, "In-Progress", title: "CI red on main").Pr(9, 10, gate: CiState.Red).Build(), Options());
        var start = new WorkItem(WorkKind.Dev, 1, null, ReleaseAndon.Tier, "andon");
        var round = Assert.Single(plan.Items, i => i.Kind == WorkKind.Dev && i.Pr == 10);
        var cut = new WorkItem(WorkKind.Release, null, null, ReleaseAndon.Tier, "the day's cut", "release-shop.yml");

        Assert.True(HarnessLoop.StartsStory(start));
        Assert.False(HarnessLoop.StartsStory(round));
        Assert.False(HarnessLoop.StartsStory(cut));
    }
}
