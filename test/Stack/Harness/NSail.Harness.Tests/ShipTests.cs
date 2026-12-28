// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// Which stories a release walk reads: the ones its commits name, and the ones no other product's
// release is owed.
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
    // `secondOnly` links the story to the second fix alone, which the cut holds.
    // The repository of the last walk, and how many times it was asked for a story's merged PRs.
    DevJobRunTests.FileRepository? _walked;

    async Task<(MemoryBoard Board, string Log)> Walk(string title, bool cutBeforeFix = false, bool unlinked = false, int walks = 1, bool clinicHere = true, bool secondOnly = false, string[]? labels = null, bool lined = false)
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
        await Shell.Git(seed, "push", "-q", "origin", "--all");
        await Shell.Git(seed, "push", "-q", "origin", "--tags");

        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }, new RepositoryOptions { Name = "acme/framework", BranchPrefix = "stack", Label = "area:stack" }],
            Workers =
            {
                ["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml" },
                ["release-clinic"] = new WorkerOptions { Type = "Release", Product = "Clinic", Workflow = "release-clinic.yml", Enabled = clinicHere },
            },
        };
        var at = DateTimeOffset.UtcNow.AddHours(-3);
        var repo = new DevJobRunTests.FileRepository(remote) { Landed = new Merge(second, at.AddHours(2)) };
        repo.Merged.Add(new PrRef(11, "app#7: fix the first red", "story/app-7", at, "acme/app", first));
        repo.Merged.Add(new PrRef(13, "app#7: fix the second red", "story/app-7", at.AddHours(2), "acme/app", second));
        if (unlinked) repo.Merged.Clear();
        if (secondOnly) repo.Merged.RemoveAt(0);
        var board = new MemoryBoard();
        board.Add(7, title, stage: "Merged", labels: labels ?? []);
        var workspace = new Workspace(Path.Combine(_root, "ws"), remote, null, 1, "Gru", "gru@example.com");
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        if (lined) repos.Lines();
        _walked = repo;
        var ctx = new JobContext(board, repos, new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var log = Path.Combine(_root, "ship.log");
        for (var i = 0; i < walks; i++)
        {
            await new ShipJob(new WorkItem(WorkKind.Ship, null, null, "release", "shop/v1.1.0 published", "release-shop.yml", Worker: "release-shop", ProductName: "Shop", Tag: "shop/v1.1.0"), ctx)
                .Run(1, log, CancellationToken.None);
        }
        return (board, await File.ReadAllTextAsync(log));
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
    async Task<(MemoryBoard Board, string Log)> WalkALine(params string[] tags)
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
        var at = DateTimeOffset.UtcNow.AddHours(-3);
        var repo = new DevJobRunTests.FileRepository(remote) { Landed = new Merge(carry, at.AddHours(1)) };
        repo.Merged.Add(new PrRef(14, "app#7: fix: the price", "story/app-7", at, "acme/app", onLine, "release/shop/1.3"));
        repo.Merged.Add(new PrRef(15, "app#7: fix: the price", "story/app-7-carry", at.AddHours(1), "acme/app", carry));
        var board = new MemoryBoard();
        board.Add(7, "a story", stage: "Merged");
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

    // A walk in a repository with no line's work known asks for a story's merges no more than the walk itself does.
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task AWalkAsksForAStorysMergesIntoALineOnlyWhereALinesWorkIsKnown(bool lined, int asked)
    {
        await Walk("a story", lined: lined);

        Assert.Equal(asked, _walked!.MergedReads);
    }

    // The patch holds the story's merge into its line, and never its carry to main.
    [Fact]
    public async Task AStoryFixedOnALineIsReleasedByThePatchThatHoldsItsMergeThere()
    {
        var (board, log) = await WalkALine("shop/v1.3.1");

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Contains("app#7: held by shop/v1.3.1", log);
        Assert.Equal((7, "shop/v1.3.1"), board.Stamps[^1]);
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

    // The later version's commits name the story by its carry: its range is main's since the line left it.
    [Fact]
    public async Task ALaterVersionThatNamesTheCarryLeavesTheStoryInItsPatchsVersion()
    {
        var (board, log) = await WalkALine("shop/v1.3.1", "shop/v1.4.0");

        Assert.Contains("== ship shop/v1.4.0 (since shop/v1.3.1)", log);
        Assert.All(board.Stamps, s => Assert.Equal((7, "shop/v1.3.1"), s));
        Assert.Contains("shop/v1.4.0", board.ClosedVersions);
    }

    [Fact]
    public async Task AVersionWalkedBeforeThePatchReleasesTheStoryByItsCarryAndThePatchNamesItsVersion()
    {
        var (board, log) = await WalkALine("shop/v1.4.0", "shop/v1.3.1");

        Assert.Equal("Released", board.Cards[7].Stage);
        Assert.Contains("app#7: held by shop/v1.4.0", log);
        Assert.Equal([(7, "shop/v1.4.0"), (7, "shop/v1.3.1")], board.Stamps);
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
