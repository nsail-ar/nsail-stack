// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// Which stories a release walk reads: the ones its commits name, and the ones no other product's
// release is owed — and the milestone each one wears once it shipped.
public sealed class ShipTests : IDisposable
{
    const string ShopRed = "Regression red on main (Shop)";
    const string ClinicRed = "Regression red on main (Clinic)";

    static readonly HashSet<string> Products = ["shop", "clinic", "admin"];

    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-ship-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    [Theory]
    [InlineData("area:shop,area:sales", false)]
    [InlineData("area:shop,area:clinic", false)]
    [InlineData("area:clinic", true)]
    [InlineData("area:stack,area:accounting", false)]
    [InlineData("", false)]
    public void AStoryWaitsOnlyForTheProductsItWearsAndThisIsNotOne(string labels, bool waits)
    {
        var worn = labels.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

        Assert.Equal(waits, ShipJob.Waits(worn, "shop", Products));
    }

    [Fact]
    public void TheStoriesNamedAreReadOnceEachAndNoOtherKeyCounts()
    {
        var log = "app#12: feat: one (#40)\n\nfrom app#7's ruling\n\napp#12: fix (#41)\nother#3 and xapp#9";

        Assert.Equal([7, 12], ShipJob.Named(log, "app"));
    }

    // A product's red story carried two reds. The first fix merged on yesterday's release branch,
    // shipped in shop/v1.0.0 and went back to main inside the branch's squashed merge-back, so its
    // merge is in no later tag; the second merged on today's branch, cut from main after that, and
    // shop/v1.1.0 is cut from it. `cutBeforeFix` tags today's branch before the second fix merged.
    // `clinicHere` off leaves Clinic's Release worker configured and not enabled on this machine;
    // `secondOnly` links the story to the second fix alone, which the cut holds. `releases`: an issue may be
    // a release; `arrange` lays the board before the walk.
    // The repository of the last walk, and how many times it was asked for a story's merged PRs.
    DevJobRunTests.FileRepository? _repo;

    async Task<(MemoryBoard Board, string Log)> Walk(string title, bool cutBeforeFix = false, bool unlinked = false, int walks = 1, bool clinicHere = true, bool secondOnly = false, string[]? labels = null,
        bool releases = false, Action<MemoryBoard>? arrange = null, bool lined = false, bool ships = false, string? alsoTagged = null)
    {
        Directory.CreateDirectory(_root);
        var remote = Path.Combine(_root, "remote.git");
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", remote, seed);
        await Commit(seed, "first");
        await Shell.Git(seed, "checkout", "-q", "-b", "release/shop/1");
        var first = await Commit(seed, "app#7: fix the first red (#11)");
        await Shell.Git(seed, "tag", "shop/v1.0.0");
        await Shell.Git(seed, "checkout", "-q", "main");
        await Commit(seed, "Merge back release/shop/1 (#12)");
        await Shell.Git(seed, "checkout", "-q", "-b", "release/shop/2");
        if (cutBeforeFix) await Shell.Git(seed, "tag", "shop/v1.1.0");
        var second = await Commit(seed, "app#7: fix the second red (#13)");
        if (!cutBeforeFix) await Shell.Git(seed, "tag", "shop/v1.1.0");
        if (alsoTagged is not null) await Shell.Git(seed, "tag", alsoTagged, first);
        await Shell.Git(seed, "push", "-q", "origin", "--all");
        await Shell.Git(seed, "push", "-q", "origin", "--tags");

        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }, new RepositoryOptions { Name = "acme/framework", BranchPrefix = "stack", Label = "area:stack" }],
            Workers =
            {
                ["release-shop"] = ships ? new WorkerOptions { Type = "Release", Product = "Shop", Image = new ImageOptions() } : new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml" },
                ["release-clinic"] = new WorkerOptions { Type = "Release", Product = "Clinic", Workflow = "release-clinic.yml", Enabled = clinicHere },
            },
        };
        if (releases)
        {
            options.Board.ReleaseLabel = "release";
            options.Products["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"] };
        }
        var at = DateTimeOffset.UtcNow.AddHours(-3);
        var repo = new DevJobRunTests.FileRepository(remote) { Landed = new Merge(second, at.AddHours(2)) };
        repo.Merged.Add(new PrRef(11, "app#7: fix the first red", "story/app-7", at, "acme/app", first));
        repo.Merged.Add(new PrRef(13, "app#7: fix the second red", "story/app-7", at.AddHours(2), "acme/app", second));
        if (unlinked) repo.Merged.Clear();
        if (secondOnly) repo.Merged.RemoveAt(0);
        var board = new MemoryBoard();
        board.Add(7, title, stage: "Merged", labels: labels ?? []);
        _cut = second;
        arrange?.Invoke(board);
        var workspace = new Workspace(Path.Combine(_root, "ws"), remote, null, 1, "Gru", "gru@example.com");
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        if (lined) repos.Lines();
        _repo = repo;
        var ctx = new JobContext(board, repos, new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var log = Path.Combine(_root, "ship.log");
        for (var i = 0; i < walks; i++)
        {
            _walked = await new ShipJob(new WorkItem(WorkKind.Ship, null, null, "release", "shop/v1.1.0 published", "release-shop.yml", Worker: "release-shop", ProductName: "Shop", Tag: "shop/v1.1.0"), ctx)
                .Run(1, log, CancellationToken.None);
        }
        return (board, await File.ReadAllTextAsync(log));
    }

    // What the last walk said of itself.
    JobOutcome? _walked;

    // The commit the walked tag stands at.
    string _cut = "";

    // An open release issue of Shop that wears the milestone titled so.
    static MemoryBoard.Card ReleaseOf(MemoryBoard board, string milestone)
    {
        var release = board.Add(9, $"Release {milestone}", stage: Stages.Qa, labels: ["release", "area:shop"]);
        release.Milestone = board.Titled(milestone).Number;
        return release;
    }

    static string? Worn(MemoryBoard board, int story)
    {
        return board.Cards[story].Milestone is { } n ? board.Plans[n].Title : null;
    }

    // The stamp of an issue's release is its own milestone, by its number and whatever its title: it
    // stays open until the issue closes, and the word on the issue says the tag was walked, once.
    [Fact]
    public async Task WhatAnIssuesReleaseShipsWearsItsMilestoneWhichStaysOpenAndTheIssueSaysTheWalkOnce()
    {
        var (board, _) = await Walk("a story", secondOnly: true, walks: 2, releases: true, arrange: b => ReleaseOf(b, "shop/v1.1"));

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Equal("shop/v1.1", Worn(board, 7));
        Assert.True(Assert.Single(board.Plans).Value.Open);
        var said = Assert.Single(board.Cards[9].Comments).Body;
        Assert.Contains("The walk of `shop/v1.1.0` is done: what shipped in it wears this release's milestone.", said);
        Assert.Contains(Markers.ReleaseStamped, said);
        Assert.Equal("shop/v1.1.0 walked: no Merged story it holds", _walked!.Summary);
    }

    // An open milestone is somebody's plan, whatever its title: a story that ships wearing one keeps it,
    // and the walk names it. A closed one is another cut's stamp: the story ships now, in this release.
    [Theory]
    [InlineData("shop/v2.0", true, true)]
    [InlineData("clinic/v0.3", true, true)]
    [InlineData("Sprint 12", true, true)]
    [InlineData("1.0", true, true)]
    [InlineData("shop/v0.9", false, false)]
    [InlineData("Sprint 11", false, false)]
    public async Task AStoryThatShipsWearingAnOpenMilestoneKeepsItAndIsNamedAndAClosedOneGivesWayToTheReleases(string worn, bool open, bool keeps)
    {
        var (board, log) = await Walk("a story", secondOnly: true, releases: true, arrange: b =>
        {
            ReleaseOf(b, "shop/v1.1.0");
            b.Cards[7].Milestone = b.Plan(worn, open).Number;
        });

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Equal(keeps ? worn : "shop/v1.1.0", Worn(board, 7));
        Assert.Equal(keeps, _walked!.Summary.EndsWith("; #7 shipped in it and keeps another open milestone", StringComparison.Ordinal));
        Assert.Equal(keeps, log.Contains("app#7: shipped in shop/v1.1.0 and keeps the open milestone it wears", StringComparison.Ordinal));
        Assert.Equal(keeps, Assert.Single(board.Cards[9].Comments).Body.Contains("Shipped in it and left in the open milestone each wears: #7.", StringComparison.Ordinal));
        Assert.Equal(2, board.Plans.Count);
        // What kept another milestone holds this release no longer; what took its own does until it is closed.
        Assert.Equal(keeps, await ReleaseIssueTests.Closes(board, 9));
    }

    // A day's cut and a preview's ship under the milestone titled as their tag, closed once walked: a story
    // that wears an open milestone keeps it, whatever it is, and one that wears a closed one ships in this tag.
    [Theory]
    [InlineData(null, true, "shop/v1.1.0", false)]
    [InlineData("shop/v2.0", true, "shop/v2.0", true)]
    [InlineData("Sprint 12", true, "Sprint 12", true)]
    [InlineData("shop/v0.9", false, "shop/v1.1.0", false)]
    public async Task ACutNoIssueAskedForNeverWritesOverAnOpenMilestoneAStoryWears(string? worn, bool open, string stamped, bool named)
    {
        var (board, _) = await Walk("a story", secondOnly: true, releases: true, arrange: b =>
        {
            ReleaseOf(b, "shop/v1.2");
            if (worn is not null) b.Cards[7].Milestone = b.Plan(worn, open).Number;
        });

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Equal(stamped, Worn(board, 7));
        Assert.False(Assert.Single(board.Plans.Values, m => m.Title == "shop/v1.1.0").Open);
        Assert.True(Assert.Single(board.Plans.Values, m => m.Title == "shop/v1.2").Open);
        Assert.Empty(board.Cards[9].Comments);
        Assert.Equal(named, _walked!.Summary.EndsWith("; #7 shipped in it and keeps another open milestone", StringComparison.Ordinal));
    }

    // A commit's mention ships nothing: of the stories the range only names, the stamp is for one that
    // landed, is this product's or no product's, and wears no milestone. An open story merely named is
    // left where it stands, another product's waits for its own cut, and a plan is never written over.
    [Theory]
    [InlineData("In-Progress", false, "area:shop", null, null, "it has not landed")]
    [InlineData("Ready", false, "area:shop", "shop/v2.0", "shop/v2.0", "it has not landed")]
    [InlineData("Released", false, "area:clinic", null, null, "it is another product's")]
    [InlineData("Released", false, "area:clinic", "clinic/v0.3", "clinic/v0.3", "it wears a milestone")]
    [InlineData("Released", false, "area:shop", "Sprint 12", "Sprint 12", "it wears a milestone")]
    [InlineData("Closed", true, "area:clinic", null, null, "it is another product's")]
    [InlineData("Closed", true, "", "shop/v2.0", "shop/v2.0", "it wears a milestone")]
    [InlineData("Released", false, "area:shop", null, "shop/v1.1", null)]
    [InlineData("QA", false, "", null, "shop/v1.1", null)]
    [InlineData("Closed", true, "area:shop,area:clinic", null, "shop/v1.1", null)]
    public async Task AStoryTheRangeOnlyNamesIsStampedOnlyLandedOfThisProductAndWearingNoMilestone(string stage, bool closed, string labels, string? worn, string? stamped, string? why)
    {
        var (board, log) = await Walk("a story", releases: true, labels: labels.Split(',', StringSplitOptions.RemoveEmptyEntries), arrange: b =>
        {
            ReleaseOf(b, "shop/v1.1");
            b.Cards[7].Stage = stage;
            if (closed) b.Cards[7].ClosedAt = DateTimeOffset.UtcNow;
            if (worn is not null) b.Cards[7].Milestone = b.Plan(worn).Number;
        });

        Assert.Equal(stage, board.Cards[7].Stage);
        Assert.Equal(stamped, Worn(board, 7));
        Assert.Equal(why is not null, log.Contains($"app#7 named, not stamped: {why}", StringComparison.Ordinal));
        Assert.DoesNotContain(board.Plans.Values, m => m.Title == "shop/v1.1.0");
        Assert.Equal("shop/v1.1.0 walked: no Merged story it holds", _walked!.Summary);
    }

    // The stories main carried into the cut with no milestone are walked too, and the release waits for
    // them: the stamp gives each the release's milestone, which holds the release open until it is closed.
    // Another product's story the range names is not this cut's, and holds nothing.
    [Theory]
    [InlineData("", true)]
    [InlineData("area:shop", true)]
    [InlineData("area:clinic", false)]
    public async Task AReleaseWaitsForTheStoriesThatShippedInItWithNoMilestoneAndForNoOtherProducts(string labels, bool ships)
    {
        var (board, _) = await Walk("a story", secondOnly: true, releases: true, labels: labels.Split(',', StringSplitOptions.RemoveEmptyEntries), arrange: b => ReleaseOf(b, "shop/v1.1"));

        Assert.Equal(ships ? "shop/v1.1" : null, Worn(board, 7));
        Assert.Equal(ships ? "Released" : "Merged", board.Cards[7].Stage);
        Assert.Contains(Markers.ReleaseStamped, Assert.Single(board.Cards[9].Comments).Body);
        Assert.Equal(!ships, await ReleaseIssueTests.Closes(board, 9));

        board.Cards[7].ClosedAt = DateTimeOffset.UtcNow;

        Assert.True(await ReleaseIssueTests.Closes(board, 9));
    }

    // From its cut on a release goes by what the cut recorded: the walk finds it by the tag its published
    // word names and stamps the milestone that word names, renamed or taken off the issue since, and the
    // release waits for the stories that wear it.
    [Theory]
    [InlineData("renamed")]
    [InlineData("removed")]
    public async Task TheWalkOfAReleaseWhoseMilestoneWasRenamedOrTakenOffStampsTheOneItsCutRecorded(string how)
    {
        var (board, _) = await Walk("a story", secondOnly: true, releases: true, arrange: b =>
        {
            var release = ReleaseOf(b, "shop/v1.1");
            var worn = release.Milestone!.Value;
            release.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}\n{Markers.ReleaseCut(_cut)}\n{Markers.ReleaseTag("shop/v1.1.0")}\n{Markers.ReleaseMilestone(worn)}", "harness"));
            if (how == "renamed") b.Plans[worn] = b.Plans[worn] with { Title = "Sprint 12" };
            else release.Milestone = null;
        });

        Assert.Equal(1, board.Cards[7].Milestone);
        Assert.Single(board.Plans);
        Assert.True(board.Plans[1].Open);
        var said = board.Cards[9].Comments[1].Body;
        Assert.Equal(2, board.Cards[9].Comments.Count);
        Assert.Contains(Markers.ReleaseStamped, said);
        Assert.Equal(1, Markers.ReleaseMilestoneOf(said));
        Assert.Equal("shop/v1.1.0", Markers.ReleaseTagOf(said));
        Assert.False(await ReleaseIssueTests.Closes(board, 9));

        board.Cards[7].ClosedAt = DateTimeOffset.UtcNow;

        Assert.True(await ReleaseIssueTests.Closes(board, 9));
    }

    // A preview a workflow cuts may still stand In-Progress when its tag is walked: the commit it pressed
    // the workflow at ties it to the tag as the one it published at would.
    [Fact]
    public async Task APreviewThatPressedItsWorkflowIsToldTheWalkOfTheTagThatHoldsItsCommit()
    {
        var (board, _) = await Walk("a story", secondOnly: true, releases: true, arrange: b =>
        {
            b.Add(9, "Shop, as it is", stage: Stages.InProgress, labels: ["release", "area:shop"])
                .Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Pressed.\n{Markers.ReleaseDispatched(_cut, null, "shop/v1.0.0")}", "harness"));
            b.Add(10, "Shop, its cut started and nothing pressed", stage: Stages.InProgress, labels: ["release", "area:shop"])
                .Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Cutting.\n{Markers.ReleaseStarted(_cut)}", "harness"));
        });

        Assert.Equal("shop/v1.1.0", Markers.ReleaseTagOf(board.Cards[9].Comments[1].Body));
        Assert.Contains(Markers.ReleaseStamped, board.Cards[9].Comments[1].Body);
        Assert.Single(board.Cards[10].Comments);
    }

    // A build published with a suffix is no release: the walk of a version reads what shipped since the version
    // before it, whatever pre-release stands between them.
    [Fact]
    public async Task TheWalkOfAVersionReadsSinceTheVersionBeforeItAndNoPreRelease()
    {
        var (board, log) = await Walk("a story", secondOnly: true, alsoTagged: "shop/v1.0.5-rc.1");

        Assert.Contains("== ship shop/v1.1.0 (since shop/v1.0.0)", log);
        Assert.Equal("Released", board.Cards[7].Stage);
    }

    // A machine's own cut died between the release's page and its word: the tag is walked with the preview still
    // In-Progress and nothing said but that its cut started. The tag stands on that commit, so the walk tells the
    // preview, and once the release job says its word it closes with what shipped in it.
    [Fact]
    public async Task APreviewWhoseCutDiedBeforeItsWordIsToldTheWalkOfTheTagThatStandsWhereItStarted()
    {
        var (board, _) = await Walk("a story", secondOnly: true, releases: true, ships: true, arrange: b =>
        {
            b.Add(9, "Shop, as it is", stage: Stages.InProgress, labels: ["release", "area:shop"])
                .Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Cutting.\n{Markers.ReleaseStarted(_cut)}", "harness"));
            b.Add(10, "Shop, started elsewhere", stage: Stages.InProgress, labels: ["release", "area:shop"])
                .Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Cutting.\n{Markers.ReleaseStarted(new string('1', 40))}", "harness"));
        });

        Assert.Equal("shop/v1.1.0", Markers.ReleaseTagOf(board.Cards[9].Comments[1].Body));
        Assert.Contains(Markers.ReleaseStamped, board.Cards[9].Comments[1].Body);
        Assert.Single(board.Cards[10].Comments);

        board.Cards[9].Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}\n{Markers.ReleaseCut(_cut)}\n{Markers.ReleaseTag("shop/v1.1.0")}", "harness"));
        board.Cards[9].Stage = Stages.Qa;
        board.Cards[7].ClosedAt = DateTimeOffset.UtcNow;

        Assert.True(await ReleaseIssueTests.Closes(board, 9));
    }

    // A preview wears no milestone and its cut numbers it: the commit it said it published at ties it to
    // the tag that holds it. The walk tells it the tag, and it waits for the stories that wear that tag's
    // milestone, which the walk gave to what shipped wearing none.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APreviewTheTagIsTheCutOfIsToldTheWalkAndItsTagAndWaitsForWhatShippedInIt(bool held)
    {
        var (board, _) = await Walk("a story", secondOnly: true, walks: 2, releases: true, arrange: b =>
        {
            var preview = b.Add(9, "Shop, as it is", stage: Stages.Qa, labels: ["release", "area:shop"]);
            preview.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}\n{Markers.ReleaseCut(held ? _cut : new string('1', 40))}", "harness"));
            b.Add(10, "Shop, armed and not cut", stage: Stages.Ready, labels: ["release", "area:shop"]);
        });

        Assert.Equal("shop/v1.1.0", Worn(board, 7));
        Assert.False(Assert.Single(board.Plans).Value.Open);
        Assert.Empty(board.Cards[10].Comments);
        Assert.Equal(held ? 2 : 1, board.Cards[9].Comments.Count);
        if (!held) return;
        var said = board.Cards[9].Comments[1].Body;
        Assert.Contains("The walk of `shop/v1.1.0`, this preview's cut, is done: what shipped in it and wore no milestone wears `shop/v1.1.0`'s.", said);
        Assert.Contains(Markers.ReleaseStamped, said);
        Assert.Equal("shop/v1.1.0", Markers.ReleaseTagOf(said));
        Assert.False(await ReleaseIssueTests.Closes(board, 9));

        board.Cards[7].ClosedAt = DateTimeOffset.UtcNow;

        Assert.True(await ReleaseIssueTests.Closes(board, 9));
    }

    // The read of the open stories is older than the write: a story a person planned in between keeps its plan.
    [Fact]
    public async Task AStoryPlannedBetweenTheWalksReadAndItsWriteKeepsItsPlan()
    {
        var (board, _) = await Walk("a story", secondOnly: true, releases: true, arrange: b =>
        {
            var plan = b.Plan("shop/v2.0").Number;
            b.MilestoneAsked = n =>
            {
                if (n == 7) b.Cards[7].Milestone = plan;
            };
        });

        Assert.Equal("shop/v2.0", Worn(board, 7));
        Assert.Contains("#7 shipped in it and keeps another open milestone", _walked!.Summary);
    }

    [Fact]
    public async Task WithNoReleaseLabelAStoryShipsUnderItsTagsMilestoneWhateverItWore()
    {
        var (board, _) = await Walk("a story", secondOnly: true, arrange: b => b.Cards[7].Milestone = b.Plan("Sprint 12").Number);

        Assert.Equal("shop/v1.1.0", Worn(board, 7));
        Assert.False(Assert.Single(board.Plans.Values, m => m.Title == "shop/v1.1.0").Open);
    }

    static async Task<string> Commit(string seed, string message)
    {
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", message);
        return (await Shell.Git(seed, "rev-parse", "HEAD")).Trim();
    }

    [Fact]
    public async Task ARedStoryIsReleasedByTheCutThatHoldsItsNewestFix()
    {
        var (board, log) = await Walk(ShopRed);

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Contains("app#7: held by shop/v1.1.0", log);
    }

    [Fact]
    public async Task ARedStoryWhoseNewestFixTheCutDoesNotHoldStaysMerged()
    {
        var (board, log) = await Walk(ShopRed, cutBeforeFix: true);

        Assert.Equal("Merged", board.Cards[7].Stage);
        Assert.Contains("app#7: not held by shop/v1.1.0", log);
    }

    [Fact]
    public async Task AnyOtherStoryStaysMergedWhileTheCutDoesNotHoldEveryMergedPr()
    {
        var (board, log) = await Walk("a story");

        Assert.Equal("Merged", board.Cards[7].Stage);
        Assert.Contains("app#7: not held by shop/v1.1.0 (acme/app#11, acme/app#13)", log);
    }

    [Fact]
    public async Task AnotherProductsRedStoryIsNotWalkedByThisCut()
    {
        var (board, log) = await Walk(ClinicRed);

        Assert.Equal("Merged", board.Cards[7].Stage);
        Assert.DoesNotContain("app#7:", log);
    }

    // Clinic is cut on another machine: its Release worker is configured and off here. Its red story, and a
    // story wearing only its area, still wait for Clinic's own release, though this cut's history holds their
    // work; a story of no product ships with it.
    [Theory]
    [InlineData(ClinicRed, "", "Merged")]
    [InlineData("a story", "area:clinic", "Merged")]
    [InlineData("a story", "", "Released")]
    public async Task AProductCutOnAnotherMachineIsNotReleasedUnderThisCutsTag(string title, string labels, string stage)
    {
        var (board, log) = await Walk(title, clinicHere: false, secondOnly: true, labels: labels.Split(',', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(stage, board.Cards[7].Stage);
        Assert.Equal(stage == "Released", log.Contains("app#7: held by shop/v1.1.0", StringComparison.Ordinal));
    }

    // main: `first` (shop/v1.3.0), then story 7's carry (#15), cut as shop/v1.4.0. The line 1.3, off
    // shop/v1.3.0, holds story 7's own merge (#14), cut as shop/v1.3.1. The releases are walked in the order given.
    Task<(MemoryBoard Board, string Log)> WalkALine(params string[] tags)
    {
        return WalkALine(null, tags);
    }

    // `arrange`: an issue may be a release, and this lays the board before the walks.
    async Task<(MemoryBoard Board, string Log)> WalkALine(Action<MemoryBoard>? arrange, params string[] tags)
    {
        Directory.CreateDirectory(_root);
        var remote = Path.Combine(_root, "remote.git");
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", remote, seed);
        await Commit(seed, "first");
        await Shell.Git(seed, "tag", "shop/v1.3.0");
        await Shell.Git(seed, "checkout", "-q", "-b", "release/shop/1.3");
        var onLine = await Commit(seed, "app#7: fix: the price (#14)");
        await Shell.Git(seed, "tag", "shop/v1.3.1");
        await Shell.Git(seed, "checkout", "-q", "main");
        var carry = await Commit(seed, "app#7: fix: the price (#15)");
        await Shell.Git(seed, "tag", "shop/v1.4.0");
        await Shell.Git(seed, "push", "-q", "origin", "--all");
        await Shell.Git(seed, "push", "-q", "origin", "--tags");

        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml" } },
        };
        if (arrange is not null)
        {
            options.Board.ReleaseLabel = "release";
            options.Products["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"] };
        }
        var at = DateTimeOffset.UtcNow.AddHours(-3);
        var repo = new DevJobRunTests.FileRepository(remote) { Landed = new Merge(carry, at.AddHours(1)) };
        repo.Merged.Add(new PrRef(14, "app#7: fix: the price", "story/app-7", at, "acme/app", onLine, "release/shop/1.3"));
        repo.Merged.Add(new PrRef(15, "app#7: fix: the price", "story/app-7-carry", at.AddHours(1), "acme/app", carry));
        var board = new MemoryBoard();
        board.Add(7, "a story", stage: "Merged");
        arrange?.Invoke(board);
        var workspace = new Workspace(Path.Combine(_root, "ws"), remote, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var log = Path.Combine(_root, "ship.log");
        foreach (var tag in tags)
        {
            await new ShipJob(new WorkItem(WorkKind.Ship, null, null, "release", $"{tag} published", "release-shop.yml", Worker: "release-shop", ProductName: "Shop", Tag: tag), ctx)
                .Run(1, log, CancellationToken.None);
        }
        return (board, await File.ReadAllTextAsync(log));
    }

    // The walk asks for a story's merged PRs once, whether or not a line's work is known: what a tag holds of a story
    // fixed on a line is read off those.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWalkAsksForAStorysMergesOnceWhetherOrNotALinesWorkIsKnown(bool lined)
    {
        await Walk("a story", lined: lined);

        Assert.Equal(1, _repo!.MergedReads);
    }

    // The fix's release issue, published and waiting for its walk, and the story in its milestone.
    static void AFix(MemoryBoard board)
    {
        board.Add(9, "Release shop/v1.3.1", stage: Stages.Qa, labels: ["release", "area:shop"]).Milestone = board.Titled("shop/v1.3.1").Number;
        board.Cards[7].Milestone = board.Cards[9].Milestone;
    }

    // The patch holds the story's merge into its line, and never its carry to main.
    [Fact]
    public async Task AStoryFixedOnALineIsReleasedByThePatchThatHoldsItsMergeThere()
    {
        var (board, log) = await WalkALine(AFix, "shop/v1.3.1");

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Contains("app#7: held by shop/v1.3.1", log);
        Assert.Equal("shop/v1.3.1", Worn(board, 7));
    }

    // The tag is walked before the issue says it published, and its milestone was renamed, or taken off the issue,
    // since the press: the press recorded it, and that is the milestone that stamps what shipped.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWalkBeforeThePublishedWordStampsWithTheMilestoneThePressRecorded(bool worn)
    {
        var (board, _) = await WalkALine(b =>
        {
            var renamed = b.Titled("shop/the fix").Number;
            var release = b.Add(9, "Release shop/v1.3.1", stage: Stages.InProgress, labels: ["release", "area:shop"]);
            if (worn) release.Milestone = renamed;
            release.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Pressed.\n{Markers.ReleaseDispatched("abcdef0", "1.3.1", "shop/v1.3.0")}\n{Markers.ReleaseMilestone(renamed)}", b.Actor));
        }, "shop/v1.3.1");

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Equal("shop/the fix", Worn(board, 7));
        Assert.Contains(board.Cards[9].Comments, c => c.Body.Contains(Markers.ReleaseStamped, StringComparison.Ordinal) && c.Body.Contains(Markers.ReleaseMilestone(board.Titled("shop/the fix").Number), StringComparison.Ordinal));
        Assert.DoesNotContain("shop/v1.3.1", board.ClosedVersions);
    }

    // Nothing reads under a walked release: one whose own walk was given up is closed by the walk that goes past it.
    [Fact]
    public async Task AWalkThatGoesPastAReleaseGivenUpClosesItsVersionToo()
    {
        SnapshotReader.Overtakes("shop/v1.4.0", ["shop/v1.3.1"]);

        var (board, log) = await WalkALine("shop/v1.4.0", "shop/v1.4.0");

        Assert.Equal(["shop/v1.3.1", "shop/v1.4.0"], board.ClosedVersions.Order());
        Assert.Single(log.Split('\n'), l => l.StartsWith("shop/v1.3.1: its own walk never finished here", StringComparison.Ordinal));
    }

    // The walk that goes past a release an issue published says that release's walk on its issue, as its own walk
    // would have: the issue is not left waiting for a walk that never comes.
    [Fact]
    public async Task AWalkThatGoesPastAnIssuesReleaseGivenUpSaysItsWalkOnThatIssue()
    {
        SnapshotReader.Overtakes("shop/v1.4.0", ["shop/v1.3.1"]);

        var (board, _) = await WalkALine(b => b.Add(9, "Release shop/v1.3.1", stage: Stages.Qa, labels: ["release", "area:shop"]).Milestone = b.Titled("shop/v1.3.1").Number, "shop/v1.4.0");

        var said = Assert.Single(board.Cards[9].Comments).Body;
        Assert.Contains(Markers.ReleaseStamped, said);
        Assert.Contains(Markers.ReleaseTag("shop/v1.3.1"), said);
        Assert.True(board.Plans.Values.Single(m => m.Title == "shop/v1.3.1").Open);
        Assert.Contains("shop/v1.4.0", board.ClosedVersions);
    }

    // The later version's commits name the story by its carry: its range is main's since the line left it. A story
    // the range only names keeps the milestone it wears, which is its fix's.
    [Fact]
    public async Task ALaterVersionThatNamesTheCarryLeavesTheStoryInItsFixsMilestone()
    {
        var (board, log) = await WalkALine(AFix, "shop/v1.3.1", "shop/v1.4.0");

        Assert.Contains("== ship shop/v1.4.0 (since shop/v1.3.1)", log);
        Assert.Contains("app#7 named, not stamped: it wears a milestone", log);
        Assert.Equal("shop/v1.3.1", Worn(board, 7));
        Assert.Contains("shop/v1.4.0", board.ClosedVersions);
    }

    // The later version holds the carry and is walked first: the story ships in it and keeps its fix's milestone,
    // which is open and another's plan; the fix's walk then finds it Released, and named.
    [Fact]
    public async Task AVersionWalkedBeforeTheFixReleasesTheStoryByItsCarryAndLeavesItInItsFixsMilestone()
    {
        var (board, log) = await WalkALine(AFix, "shop/v1.4.0", "shop/v1.3.1");

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Contains("app#7: held by shop/v1.4.0", log);
        Assert.Contains("app#7: shipped in shop/v1.4.0 and keeps the open milestone it wears", log);
        Assert.Equal("shop/v1.3.1", Worn(board, 7));
        Assert.Contains(Markers.ReleaseTag("shop/v1.3.1"), Assert.Single(board.Cards[9].Comments).Body);
    }

    [Fact]
    public async Task AMergedStoryWithNoLinkedPrIsSaidInTheLogAndOnItsThreadOnce()
    {
        var (board, log) = await Walk("a story", unlinked: true, walks: 2);

        Assert.Equal("Merged", board.Cards[7].Stage);
        Assert.Equal(2, Regex.Count(log, "app#7: no linked merged PR and no named commits"));
        var said = Assert.Single(board.Cards[7].Comments);
        Assert.Contains("`story/app-N` or `stack/app-N`", said.Body);
        Assert.Contains(Markers.Unlinked, said.Body);
    }
}
