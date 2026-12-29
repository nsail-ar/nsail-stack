// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// When a product's cut is planned: its day's cut once due, a red fix's at once, never twice.
public class ReleasePlannerTests
{
    [Fact]
    public void ADueCutGoesBeforeEveryStory()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Ready", "p1").Due("release-shop.yml").Build());

        Assert.Equal(WorkKind.Release, plan.Items[0].Kind);
        Assert.Equal("shop", plan.Items[0].Product);
        Assert.Null(plan.Items[0].Story);
    }

    [Fact]
    public void ACutAlreadyInFlightIsNotPlannedAgain()
    {
        var plan = SampleWorkers.Plan(new Fixture().Due("release-shop.yml").Cutting("release-shop.yml").Build());

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
    }

    [Fact]
    public void ARedFixAndTheDaysCutOfOneProductAreOneCut()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(5, "Merged").Release(5).Due("release-shop.yml").Due("release-clinic.yml").Build());

        var cuts = plan.Items.Where(i => i.Kind == WorkKind.Release).ToList();
        Assert.Equal(["shop", "clinic"], cuts.Select(c => c.Product));
        Assert.Equal(5, cuts[0].Story);
    }

    // Only a cut that runs a suite or a command opens a browser: one that builds and ships with neither
    // takes none of the machine's, so a walk or a suite beside it still starts.
    [Fact]
    public void ACutWithNoSuiteAndNoCommandTakesNoBrowser()
    {
        WorkerOptions Cut(int priority, string product, string? suite = null, string? command = null)
        {
            return new WorkerOptions
            {
                Type = "Release", Priority = priority, Product = product, Workflow = $"release-{product.ToLowerInvariant()}.yml", Paths = $".github/products/{product.ToLowerInvariant()}.paths",
                Suite = suite, Command = command, When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 2 * * *" } },
            };
        }
        var o = new HarnessOptions
        {
            Workers = { ["release-shop"] = Cut(1, "Shop", suite: "test/Shop.E2E/Shop.E2E.csproj"), ["release-tool"] = Cut(2, "Tool", command: "walk.sh"), ["release-docs"] = Cut(3, "Docs") },
        };
        var board = new Fixture().Due("release-shop.yml").Due("release-tool.yml").Due("release-docs.yml").Build();

        var cuts = WorkerPlanner.Make(board, Worker.Compile(o), new PlannerOptions()).Items.Where(i => i.Kind == WorkKind.Release).ToList();

        Assert.Equal(["shop", "tool", "docs"], cuts.Select(c => c.Product));
        Assert.Equal([false, false, true], cuts.Select(c => c.Browserless));
        Assert.Equal([Resource.Build], Capacity.Needs(cuts[2]));
        Assert.Equal(["shop", "docs"], Capacity.Pick(cuts, new Dictionary<Resource, int>(), new Limits(Agents: 5, Builds: 3, Browsers: 1)).Select(c => c.Product));
    }

    [Fact]
    public void APublishedReleaseIsWalkedEvenWhileItsProductCuts()
    {
        var plan = SampleWorkers.Plan(new Fixture().Published("shop", "shop/v1.2.0").Cutting("release-shop.yml").Build());

        var ship = Assert.Single(plan.Items, i => i.Kind == WorkKind.Ship);
        Assert.Equal("shop/v1.2.0", ship.Tag);
        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
    }

    [Fact]
    public void AReleaseBeingWalkedIsNotPlannedAgain()
    {
        var plan = SampleWorkers.Plan(new Fixture().Published("shop", "shop/v1.2.0").Shipping("shop/v1.2.0").Build());

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Ship);
    }

    // A product's red is its release job's alone, whatever a job that died left of it on the board.
    [Theory]
    [InlineData("Analyze", null, null, "")]
    [InlineData("Ready", null, null, "")]
    [InlineData("Ready", null, null, "halving")]
    [InlineData("In-Progress", null, null, "claimed")]
    [InlineData("Review", null, null, "")]
    [InlineData("Review", CiState.Green, null, "")]
    [InlineData("Review", CiState.Green, "approved", "review")]
    [InlineData("In-Progress", CiState.Red, null, "")]
    [InlineData("Ready", CiState.Green, "findings", "")]
    [InlineData("Merged", null, null, "")]
    public void ASuitesRedIsPlannedAsItsReleaseJobAndNoOther(string stage, CiState? gate, string? word, string labels)
    {
        var board = new Fixture().Story(1, stage, labels, title: "Regression red on main (Shop)").Release(1, sha: stage == "Merged" ? "fixfixfixfix" : null);
        if (stage is "Review" or "In-Progress" || word is not null) board.Pr(1, 10, gate: gate, word: word);

        var plan = SampleWorkers.Plan(board.Build(), new PlannerOptions(Gate: true));

        var item = Assert.Single(plan.Items, i => i.Story == 1);
        Assert.Equal(WorkKind.Release, item.Kind);
        Assert.Equal("shop", item.Product);
        Assert.Equal(ReleaseAndon.Tier, item.Tier);
    }

    // Any other red keeps its planned jobs: a red main, whose fix is a story's, and one a pin's tests left.
    [Fact]
    public void ARedMainsStoryIsStillBuiltByAPlannedJob()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(9, "Ready", title: "CI red on main").Build(), new PlannerOptions(Gate: true));

        Assert.Equal(WorkKind.Dev, Assert.Single(plan.Items, i => i.Story == 9).Kind);
    }

    // The red's lock is a job's, wherever it runs: this harness starts none beside it.
    [Fact]
    public void ARedAnotherMachineWorksIsPlannedHereByNothing()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Ready", title: "Regression red on main (Shop)").Release(1, sha: null).HeldBy(1, "dev2").Build(), new PlannerOptions(Gate: true));

        Assert.DoesNotContain(plan.Items, i => i.Story == 1);
        Assert.Contains(plan.Notes, n => n.StartsWith("#1: dev2 holds its lock", StringComparison.Ordinal));
    }

    static Task<string?> NextToShip(MemoryBoard board, params string[] newestFirst)
    {
        return NextToShip(board, null, null, newestFirst);
    }

    static Task<string?> NextToShip(MemoryBoard board, IReadOnlySet<string>? walking, List<string>? givenUp, params string[] newestFirst)
    {
        return NextWalk(board, walking, givenUp, [], new HashSet<int>(), newestFirst);
    }

    // `issues` and `stamped`: the open issues, where one may be a release, and the release issues a walk stamped.
    static async Task<string?> NextWalk(MemoryBoard board, IReadOnlySet<string>? walking, List<string>? givenUp, IReadOnlyList<Issue> issues, IReadOnlySet<int> stamped, params string[] newestFirst)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Workers["release-depot"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Depot", Workflow = "release-depot.yml" };
        if (issues.Count > 0)
        {
            options.Board.ReleaseLabel = "release";
            options.Products["depot"] = new ProductOptions { Name = "Depot", Labels = ["area:depot"] };
        }
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>> { ["LatestRelease"] = _ => Task.FromResult<Release?>(null) });
        var reader = new SnapshotReader(board, new RepositorySet([(repo, options.Repositories[0])]), null!, options);
        var releases = newestFirst.Select((tag, i) => new Release(tag, DateTimeOffset.UtcNow.AddHours(-i))).ToList();
        return (await reader.ReadUnshipped(releases, CancellationToken.None, walking, givenUp, issues, stamped)).GetValueOrDefault("depot");
    }

    // A release an issue published is walked once the walk says so on the issue: its milestone stays open until
    // the issue closes, and the walks stop there all the same.
    [Theory]
    [InlineData(true, 6, "depot/v6.3.2")]
    [InlineData(false, 7, "depot/v7.3.1")]
    public async Task AReleaseWhoseIssueTheWalkStampedIsWalkedThoughItsMilestoneIsOpen(bool stamped, int major, string next)
    {
        var board = new MemoryBoard();
        await board.CloseVersion($"depot/v{major}.3.0");
        var release = new Issue(9, "Release of a fix", new HashSet<string> { "release", "area:depot" }, Stages.Qa, 0, [], -1, false, 0, 0, 0) { Milestone = new Milestone(7, $"depot/v{major}.3.1") };

        var first = await NextWalk(board, null, null, [release], stamped ? new HashSet<int> { 9 } : [], $"depot/v{major}.4.0", $"depot/v{major}.3.2", $"depot/v{major}.3.1", $"depot/v{major}.3.0");

        Assert.Equal(next, first);
    }

    // A line's patch published before a later version, both before the walk: neither is skipped. The one left unwalked
    // under a release already walked (1.3.0) is never gone back for.
    [Fact]
    public async Task EveryReleasePublishedSinceTheLastOneWalkedIsShippedOldestFirst()
    {
        var board = new MemoryBoard();
        await board.CloseVersion("depot/v1.3.1");
        string[] published = ["depot/v1.4.0", "depot/v1.3.2", "depot/v1.3.1", "depot/v1.3.0"];

        var first = await NextToShip(board, published);
        await board.CloseVersion("depot/v1.3.2");
        var second = await NextToShip(board, published);
        await board.CloseVersion("depot/v1.4.0");
        var third = await NextToShip(board, published);

        Assert.Equal("depot/v1.3.2", first);
        Assert.Equal("depot/v1.4.0", second);
        Assert.Null(third);
    }

    // With no release of the product found walked there is no telling where its walks stopped: its newest is walked and
    // its history never. From then on the ones that come are walked oldest first, above those.
    [Fact]
    public async Task WithNoReleaseOfTheProductWalkedOnlyItsNewestIsWalkedAndItsOlderOnesNever()
    {
        var board = new MemoryBoard();

        var first = await NextToShip(board, "depot/v2.2.0", "depot/v2.1.0", "depot/v2.0.0");
        var later = await NextToShip(board, "depot/v2.4.0", "depot/v2.3.0", "depot/v2.2.0", "depot/v2.1.0", "depot/v2.0.0");
        foreach (var walked in new[] { "depot/v2.2.0", "depot/v2.3.0", "depot/v2.4.0" }) await board.CloseVersion(walked);
        var last = await NextToShip(board, "depot/v2.4.0", "depot/v2.3.0", "depot/v2.2.0", "depot/v2.1.0", "depot/v2.0.0");

        Assert.Equal("depot/v2.2.0", first);
        Assert.Equal("depot/v2.2.0", later);
        Assert.Null(last);
    }

    // A release whose walk this harness started three times with none finished does not hold the ones after it: it is
    // given up, and said. One whose walk is under way is not given up meanwhile.
    [Fact]
    public async Task AReleaseWhoseWalkKeepsFailingIsGivenUpAndTheOnesAfterItAreWalked()
    {
        var board = new MemoryBoard();
        await board.CloseVersion("depot/v5.0.0");
        string[] published = ["depot/v5.2.0", "depot/v5.1.0", "depot/v5.0.0"];
        SnapshotReader.Walking("depot/v5.1.0");
        SnapshotReader.Walking("depot/v5.1.0");
        var twice = await NextToShip(board, published);
        SnapshotReader.Walking("depot/v5.1.0");
        var givenUp = new List<string>();

        var underWay = await NextToShip(board, new HashSet<string> { "depot/v5.1.0" }, [], published);
        var after = await NextToShip(board, null, givenUp, published);

        Assert.Equal("depot/v5.1.0", twice);
        Assert.Equal("depot/v5.1.0", underWay);
        Assert.Equal("depot/v5.2.0", after);
        Assert.Equal(["depot/v5.1.0"], givenUp);
        Assert.Equal(["depot/v5.1.0"], SnapshotReader.OvertakenBy("depot/v5.2.0"));
    }

    [Fact]
    public void AWalkGivenUpIsSaidInThePlan()
    {
        var plan = SampleWorkers.Plan(new Fixture().WalkGivenUp("shop/v1.3.1").Build(), new PlannerOptions(Gate: true));

        Assert.Contains("shop/v1.3.1's walk was started 3 times here and none finished: it is not walked again until the harness restarts, and the walk of the release after it ends it", plan.Notes);
    }

    // The debt is the merge's, whatever became of its story. Story 1 merged into a line with no carry since; 2 the same
    // and wears `no-carry`; 3 merged onto main only; 4 stands landed, 5 has sub-issues and 6 is closed, each with its
    // merge into the line unsettled; 7 is closed and wears `no-carry`.
    [Theory]
    [InlineData("release", "1,4,5,6")]
    [InlineData("", "")]
    public async Task WhatOwesMainIsEveryMergeIntoALineNothingSettledWhateverBecameOfItsStory(string label, string owes)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Board.ReleaseLabel = label;
        PrRef Of(int story)
        {
            return new PrRef(10 + story, "t", $"story/app-{story}", DateTimeOffset.UtcNow, "acme/app", "sha", story == 3 ? "main" : "release/depot/1.3");
        }
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergedInto"] = _ => Task.FromResult<IReadOnlyList<(int, PrRef)>>([.. new[] { 1, 2, 4, 5, 6, 7 }.Select(s => (s, Of(s)))]),
            ["PrsOf"] = a => Task.FromResult<IReadOnlyList<PrRef>>([Of((int)a[0]!)]),
            ["Login"] = _ => Task.FromResult("harness"),
            ["get_DefaultBranch"] = _ => "main",
        });
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        var board = new MemoryBoard();
        board.Add(6, "closed", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow);
        board.Add(7, "closed, not to be carried", stage: Stages.Closed, labels: [Labels.NoCarry], closedAt: DateTimeOffset.UtcNow);
        var reader = new SnapshotReader(board, repos, null!, options);
        var issues = new Fixture().Story(1).Story(2, "Ready", Labels.NoCarry).Story(3).Story(4, "Merged").Story(5, "Ready", subs: 2).Build().Issues;

        var read = await reader.ReadOwesMain(issues, ["release/depot/1.3"]);

        Assert.Equal(owes, string.Join(",", read.Keys.Order()));
        Assert.All(read.Values, line => Assert.Equal("release/depot/1.3", line));
    }

    // Story 1 wears `no-carry` over a merge into a line nothing settled; 2 the same, settled by the harness's word; 3 wears
    // it over a merge onto main; 4 merged into a line and wears no label; 5 is not in Ready.
    [Fact]
    public async Task TheStoriesNoCarryLandsAreTheOnesInReadyThatWearItOverAMergeIntoALineNothingSettled()
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Board.ReleaseLabel = "release";
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["PrsOf"] = a => Task.FromResult<IReadOnlyList<PrRef>>([new PrRef(10 + (int)a[0]!, "t", $"story/app-{a[0]}", DateTimeOffset.UtcNow, "acme/app", "sha", (int)a[0]! == 3 ? "main" : "release/depot/1.3")]),
            ["Login"] = _ => Task.FromResult("harness"),
            ["get_DefaultBranch"] = _ => "main",
        });
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        repos.Lines();
        var board = new MemoryBoard();
        board.Add(2, "a story");
        await board.Comment(2, $"Nothing to carry.\n{Markers.Carried([12])}");
        var issues = new Fixture().Story(1, "Ready", Labels.NoCarry).Story(2, "Ready", Labels.NoCarry).Story(3, "Ready", Labels.NoCarry).Story(4).Story(5, "In-Progress", Labels.NoCarry).Build().Issues;

        var read = await new SnapshotReader(board, repos, null!, options).ReadWaived(issues);

        Assert.Equal([1], read);
    }

    // `no-carry` on a closed story waives its debt only while it is worn: taken off, the pass reads the debt again,
    // and so does the job that cuts.
    [Fact]
    public async Task ADebtWaivedByNoCarryOnAClosedStoryIsOwedAgainOnceTheLabelIsTakenOff()
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Board.ReleaseLabel = "release";
        IReadOnlyList<PrRef> merged = [new PrRef(17, "t", "story/app-7", DateTimeOffset.UtcNow, "acme/app", "sha", "release/depot/1.3")];
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergedInto"] = _ => Task.FromResult<IReadOnlyList<(int, PrRef)>>([(7, merged[0])]),
            ["PrsOf"] = _ => Task.FromResult(merged),
            ["Login"] = _ => Task.FromResult("harness"),
            ["get_DefaultBranch"] = _ => "main",
        });
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        var board = new MemoryBoard();
        board.Add(7, "closed, not to be carried", stage: Stages.Closed, labels: [Labels.NoCarry], closedAt: DateTimeOffset.UtcNow);
        var reader = new SnapshotReader(board, repos, null!, options);

        var waived = await reader.ReadOwesMain([], ["release/depot/1.3"]);
        await board.RemoveLabel(7, Labels.NoCarry);
        var owed = await reader.ReadOwesMain([], ["release/depot/1.3"]);
        var debts = await Carries.Debts(repos, board, new Markers("review"), options.Names());

        Assert.Empty(waived);
        Assert.Equal("release/depot/1.3", owed[7]);
        Assert.Equal([7], debts.Select(d => d.Story));
    }

    // A story that owes main the fixes of two lines holds the versions past each: it is read with the earliest.
    [Fact]
    public async Task AStoryThatOwesTwoLinesIsReadWithTheEarliest()
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Board.ReleaseLabel = "release";
        IReadOnlyList<PrRef> merged = [new PrRef(11, "t", "story/app-1", DateTimeOffset.UtcNow.AddHours(-2), "acme/app", "old", "release/depot/1.2"),
            new PrRef(12, "t", "story/app-1", DateTimeOffset.UtcNow.AddHours(-1), "acme/app", "new", "release/depot/1.4")];
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergedInto"] = _ => Task.FromResult<IReadOnlyList<(int, PrRef)>>([.. merged.Select(pr => (1, pr))]),
            ["PrsOf"] = _ => Task.FromResult(merged),
            ["Login"] = _ => Task.FromResult("harness"),
            ["get_DefaultBranch"] = _ => "main",
        });
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        var board = new MemoryBoard();
        board.Add(1, "a story");

        var read = await new SnapshotReader(board, repos, null!, options).ReadOwesMain(new Fixture().Story(1).Build().Issues, ["release/depot/1.2", "release/depot/1.4"]);
        var debts = await Carries.Debts(repos, board, new Markers("review"), options.Names());

        Assert.Equal("release/depot/1.2", read[1]);
        Assert.Equal(["release/depot/1.2", "release/depot/1.4"], debts.Select(d => d.Line));
    }

    // A pass over a repository with no line's branch asks it for no merge; with one, for the merges into lines once.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task APassAsksForWhatOwesMainOnlyWhereTheCodeHostHasALinesBranch(bool branch, int asked)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Board.ReleaseLabel = "release";
        var reads = 0;
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergedInto"] = _ => { reads++; return Task.FromResult<IReadOnlyList<(int, PrRef)>>([]); },
            ["get_DefaultBranch"] = _ => "main",
        });
        var repos = new RepositorySet([(repo, options.Repositories[0])]);

        var read = await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadOwesMain(new Fixture().Story(1).Story(2).Build().Issues, branch ? ["release/depot/1.3"] : []);

        Assert.Empty(read);
        Assert.Equal(asked, reads);
        Assert.Equal(branch, repos.Lined);
    }

    // The code host fails the read of what main is owed: the pass goes on, says so, and keeps the last answer —
    // never an empty one, which would read as nothing owed.
    [Fact]
    public async Task APassTheCodeHostFailsTheDebtsOfKeepsTheLastAnswerAndSaysSo()
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Board.ReleaseLabel = "release";
        options.Products["depot"] = new ProductOptions { Name = "Depot", Labels = ["area:depot"] };
        options.Workers["release-depot"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Depot", Workflow = "release-depot.yml" };
        var down = false;
        var onLine = new PrRef(81, "app#1: fix", "story/app-1", DateTimeOffset.UtcNow, "acme/app", "abc", "release/depot/1.3");
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Branches"] = _ => Task.FromResult<IReadOnlyList<string>>(["release/depot/1.3"]),
            ["MergedInto"] = _ => down ? Task.FromException<IReadOnlyList<(int, PrRef)>>(new ProviderException("the read failed", 502)) : Task.FromResult<IReadOnlyList<(int, PrRef)>>([(1, onLine)]),
            ["PrsOf"] = _ => Task.FromResult<IReadOnlyList<PrRef>>([onLine]),
            ["Login"] = _ => Task.FromResult("harness"),
            ["get_DefaultBranch"] = _ => "main",
        });
        var reader = new SnapshotReader(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), null!, options);
        var issues = new Fixture().Story(1).Build().Issues;
        var unread = new List<string>();

        var first = await reader.ReadOwes(issues, unread);
        down = true;
        var second = await reader.ReadOwes(issues, unread);

        Assert.False(first.Unread);
        Assert.True(second.Unread);
        Assert.Equal([1], second.Owes.Keys);
        Assert.Equal(["release/depot/1.3"], second.Lines);
        Assert.Equal("what the default branch is owed of the lines' fixes could not be read (the read failed): no release that opens a line is cut, and no story is read as merged or as not, until it is", Assert.Single(unread));
    }

    // The code host fails the listing of the lines' branches alone: the last list stands, and what main is owed is
    // read on it — nothing, where there is no line.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedListingOfTheLinesAloneLeavesTheLastListAndWhatMainIsOwedRead(bool line)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Board.ReleaseLabel = "release";
        options.Board.MilestonesMinutes = 0;
        options.Products["depot"] = new ProductOptions { Name = "Depot", Labels = ["area:depot"] };
        options.Workers["release-depot"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Depot", Workflow = "release-depot.yml" };
        var down = false;
        var onLine = new PrRef(81, "app#1: fix", "story/app-1", DateTimeOffset.UtcNow, "acme/app", "abc", "release/depot/1.3");
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Branches"] = _ => down ? Task.FromException<IReadOnlyList<string>>(new ProviderException("the read failed", 502)) : Task.FromResult<IReadOnlyList<string>>(line ? ["release/depot/1.3"] : []),
            ["MergedInto"] = _ => Task.FromResult<IReadOnlyList<(int, PrRef)>>([(1, onLine)]),
            ["PrsOf"] = _ => Task.FromResult<IReadOnlyList<PrRef>>([onLine]),
            ["Login"] = _ => Task.FromResult("harness"),
            ["get_DefaultBranch"] = _ => "main",
        });
        var reader = new SnapshotReader(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), null!, options);
        var issues = new Fixture().Story(1).Build().Issues;
        var unread = new List<string>();

        await reader.ReadOwes(issues, unread);
        down = true;
        var second = await reader.ReadOwes(issues, unread);

        Assert.False(second.Unread);
        Assert.Empty(unread);
        Assert.Equal(line ? [1] : [], second.Owes.Keys);
    }

    // A product idle past the newest page of releases is asked for by its prefix once, and a read the code host fails
    // fails no pass: the product reads as having no release to walk.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AProductIdlePastTheNewestReleasesIsAskedForOnceAndAFailedReadFailsNoPass(bool down)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Workers["release-depot"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Depot", Workflow = "release-depot.yml" };
        var asked = 0;
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["LatestRelease"] = _ =>
            {
                asked++;
                return down ? Task.FromException<Release?>(new ProviderException("the read failed", 502)) : Task.FromResult<Release?>(new Release("depot/v1.2.0", DateTimeOffset.UtcNow.AddDays(-9)));
            },
        });
        var reader = new SnapshotReader(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), null!, options);

        var first = await reader.ReadUnshipped([], CancellationToken.None);
        var second = await reader.ReadUnshipped([], CancellationToken.None);

        Assert.Equal(down ? null : "depot/v1.2.0", first.GetValueOrDefault("depot"));
        Assert.Equal(first.GetValueOrDefault("depot"), second.GetValueOrDefault("depot"));
        Assert.Equal(1, asked);
    }

    // A release of the product on the newest page drops the answer kept while it was idle: idle past the page
    // again, the product is asked for anew.
    [Fact]
    public async Task AProductBackOnTheNewestPageIsAskedForAnewOnceIdlePastItAgain()
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Workers["release-quay"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Quay", Workflow = "release-quay.yml" };
        var asked = 0;
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["LatestRelease"] = _ => Task.FromResult<Release?>(new Release(++asked == 1 ? "quay/v1.2.0" : "quay/v1.3.0", DateTimeOffset.UtcNow.AddDays(-9))),
        });
        var reader = new SnapshotReader(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), null!, options);

        var first = await reader.ReadUnshipped([], CancellationToken.None);
        await reader.ReadUnshipped([new Release("quay/v1.3.0", DateTimeOffset.UtcNow)], CancellationToken.None);
        var third = await reader.ReadUnshipped([], CancellationToken.None);

        Assert.Equal("quay/v1.2.0", first.GetValueOrDefault("quay"));
        Assert.Equal("quay/v1.3.0", third.GetValueOrDefault("quay"));
        Assert.Equal(2, asked);
    }

    // Nothing is merged back from a release branch: a story or a PR about one holds no cut.
    [Fact]
    public void ADaysCutWaitsForNoFixCarriedBackToMain()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(7, "Ready", "p1", title: "fix: carry release/shop/20261221's fixes to the default branch").Due("release-shop.yml").Build(), new PlannerOptions(Gate: true));

        Assert.Contains(plan.Items, i => i.Kind == WorkKind.Release && i.Product == "shop");
    }
}
