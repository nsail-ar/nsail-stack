// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A release red with no fix merged is the release job's own: halved for its culprit when the analysis
// named none, and its culprit reverted on main at the andon's two hours.
public sealed partial class RedCulpritTests
{
    const string ShopRed = "Regression red on main (Shop)";

    [Theory]
    [InlineData(1, 0)]
    [InlineData(8, 0)]
    [InlineData(8, 3)]
    [InlineData(8, 7)]
    [InlineData(9, 4)]
    public async Task TheHalvingFindsTheFirstRedCommit(int count, int first)
    {
        var probed = new List<int>();

        var found = await ReleaseJob.FirstRed(count, i =>
        {
            probed.Add(i);
            return Task.FromResult(i >= first);
        });

        Assert.Equal(first, found);
        Assert.True(probed.Count <= Math.Ceiling(Math.Log2(Math.Max(count, 2))), $"{probed.Count} runs for {count} commits");
    }

    [Fact]
    public async Task TheHalvingAsksTheTipFirst()
    {
        Assert.Equal((5, false), await ReleaseJob.Probe(8, i => Task.FromResult<bool?>(i >= 5)));
        Assert.Equal((null, true), await ReleaseJob.Probe(8, _ => Task.FromResult<bool?>(false)));
        // Older than the tests counts green; a tip that runs none of them says nothing, and is no race.
        Assert.Equal((6, false), await ReleaseJob.Probe(8, i => Task.FromResult<bool?>(i < 3 ? null : i >= 6)));
        Assert.Equal((null, false), await ReleaseJob.Probe(8, _ => Task.FromResult<bool?>(null)));
    }

    static StoryComment Said(TimeSpan ago, string body, string author = "harness")
    {
        return new StoryComment(DateTimeOffset.UtcNow - ago, body, author);
    }

    static WorkerOptions Shop => new() { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml", Suite = "test/Apps/{Product}/NSail.{Product}.E2E" };

    static async Task<List<ReleaseCandidate>> Candidates(Issue story, params StoryComment[] comments)
    {
        return await Candidates(Shop, story, comments);
    }

    static async Task<List<ReleaseCandidate>> Candidates(WorkerOptions release, Issue story, params StoryComment[] comments)
    {
        return await Candidates(release, story, null, comments);
    }

    static async Task<List<ReleaseCandidate>> Candidates(WorkerOptions release, Issue story, Dictionary<int, DateTimeOffset>? lit, params StoryComment[] comments)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Workers["release-shop"] = release;
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
            ["PrsOf"] = _ => Task.FromResult<IReadOnlyList<PrRef>>([]),
            ["RunsSince"] = _ => Task.FromResult(0),
            ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
            ["Login"] = _ => Task.FromResult("harness"),
        });
        var board = new MemoryBoard();
        var card = board.Add(story.Number, title: story.Title, stage: story.Stage, labels: [.. story.Labels]);
        card.Comments.AddRange(comments);
        var reader = new SnapshotReader(board, new RepositorySet([(repo, options.Repositories[0])]), null!, options);
        return (await reader.ReadRedFixes([story], Flight.Empty, [], CancellationToken.None, lit: lit)).Candidates;
    }

    static Issue Red(string stage, TimeSpan age, params string[] labels)
    {
        return new Issue(1, ShopRed, labels.ToHashSet(), stage, 0, [], -1, false, 0, 0) { CreatedAt = DateTimeOffset.UtcNow - age };
    }

    // Every open red of a product this harness cuts goes to its next release job, wherever the last one left it.
    [Theory]
    [InlineData(Stages.Analyze, "")]
    [InlineData(Stages.Ready, "")]
    [InlineData(Stages.Ready, Labels.Halving)]
    [InlineData(Stages.InProgress, Labels.Claimed)]
    [InlineData(Stages.Review, Labels.Review)]
    [InlineData(Stages.Analyze, Labels.Stalled)]
    public async Task AnOpenRedIsItsProductsNextReleaseJobs(string stage, string label)
    {
        var candidates = await Candidates(Red(stage, TimeSpan.FromMinutes(10), label.Length == 0 ? [] : [label]));

        Assert.Equal(new ReleaseCandidate(1, "release-shop.yml", null), Assert.Single(candidates));
    }

    [Theory]
    [InlineData(Labels.Hand)]
    [InlineData(Labels.Ruling)]
    [InlineData(Labels.Blocked)]
    [InlineData(Labels.Unwalkable)]
    public async Task ARedThatWaitsForAHandIsNoJobs(string hold)
    {
        Assert.Empty(await Candidates(Red(Stages.Ready, TimeSpan.FromHours(3), hold)));
    }

    [Fact]
    public async Task TheTwoHoursRunFromTheNewestRed()
    {
        var lit = new Dictionary<int, DateTimeOffset>();
        var forged = new Dictionary<int, DateTimeOffset>();
        var again = Said(TimeSpan.FromMinutes(10), "Red again.\n<!-- harness:failed Shop.E2E.A -->");
        var red = Red(Stages.Analyze, TimeSpan.FromHours(6));

        await Candidates(Shop, red, lit, again);
        await Candidates(Shop, red, forged, Said(TimeSpan.FromMinutes(10), "Red again.\n<!-- harness:failed Shop.E2E.A -->", "someone"));

        Assert.Equal(again.At, lit[1]);
        Assert.Equal(red.CreatedAt, forged[1]);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("packages")]
    [InlineData("no suite")]
    public async Task ARedOfACutThatCarriesNoFixIsItsReleaseJobsTooAndCountsDown(string kind)
    {
        var release = kind switch
        {
            "check" => new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Integration = true },
            "packages" => new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Suite = "s", Packages = new PackagesOptions() },
            _ => new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml" },
        };

        var lit = new Dictionary<int, DateTimeOffset>();

        Assert.Single(await Candidates(release, Red(Stages.Review, TimeSpan.FromHours(3)), lit));
        Assert.Single(lit);
    }

    [Fact]
    public void NoBuilderTakesARedWhileItIsHalved()
    {
        Assert.Contains("!halving", WorkerTypes.Of(WorkKind.Dev)!.Filter.Labels);
        Assert.Contains("Halve", WorkerTypes.Of(WorkKind.Analyze)!.Events);
    }
}
