// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A release red with no fix merged is the release job's own: halved for its culprit when the analysis
// named none, and reverted at the andon's two hours.
public sealed class RedCulpritTests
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

    static async Task<List<ReleaseCandidate>> Candidates(Issue story, params StoryComment[] comments)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        options.Workers["release-shop"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml" };
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
            ["RunsSince"] = _ => Task.FromResult(0),
            ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
            ["Login"] = _ => Task.FromResult("harness"),
        });
        var board = new MemoryBoard();
        var card = board.Add(story.Number, title: story.Title, stage: story.Stage, labels: [.. story.Labels]);
        card.Comments.AddRange(comments);
        var reader = new SnapshotReader(board, new RepositorySet([(repo, options.Repositories[0])]), null!, options);
        return (await reader.ReadRedFixes([story], Flight.Empty, [], CancellationToken.None)).Candidates;
    }

    static Issue Red(string stage, TimeSpan age, params string[] labels)
    {
        return new Issue(1, ShopRed, labels.ToHashSet(), stage, 0, [], -1, false, 0, 0) { CreatedAt = DateTimeOffset.UtcNow - age };
    }

    [Fact]
    public async Task ARedWearingHalvingIsTheCutsToHalve()
    {
        var candidates = await Candidates(Red(Stages.Ready, TimeSpan.FromMinutes(10), Labels.Halving));

        Assert.Equal(new ReleaseCandidate(1, "release-shop.yml", null, ReleaseJob.Halving), Assert.Single(candidates));
    }

    [Fact]
    public async Task ARedPastTwoHoursWithNoFixMergedIsCapped()
    {
        var young = await Candidates(Red(Stages.Review, TimeSpan.FromMinutes(119)));
        var old = await Candidates(Red(Stages.Review, TimeSpan.FromMinutes(121)));

        Assert.Empty(young);
        Assert.Equal(new ReleaseCandidate(1, "release-shop.yml", null, ReleaseJob.Capped), Assert.Single(old));
    }

    [Fact]
    public async Task TheCapActsOnce()
    {
        var acted = await Candidates(Red(Stages.Ready, TimeSpan.FromHours(3)), new StoryComment(DateTimeOffset.UtcNow, $"Reverted.\n{Markers.Capped}", "harness"));
        var forged = await Candidates(Red(Stages.Ready, TimeSpan.FromHours(3)), new StoryComment(DateTimeOffset.UtcNow, $"Reverted.\n{Markers.Capped}", "someone"));

        Assert.Empty(acted);
        Assert.Single(forged);
    }

    [Fact]
    public async Task AFixMergedIsNoCap()
    {
        var candidates = await Candidates(Red(Stages.Merged, TimeSpan.FromHours(3)));

        Assert.Empty(candidates);
    }

    [Fact]
    public void TheCandidatesWhyIsTheCutsWhy()
    {
        var board = new Fixture().Story(1, "Ready", "halving", title: ShopRed).Build() with
        {
            Releases = [new ReleaseCandidate(1, "release-shop.yml", null, ReleaseJob.Halving)],
        };

        var plan = SampleWorkers.Plan(board, new PlannerOptions(Gate: true));

        var cut = Assert.Single(plan.Items, i => i.Kind == WorkKind.Release && i.Story == 1);
        Assert.Equal(ReleaseJob.Halving, cut.Why);
        Assert.Null(cut.Sha);
    }

    [Fact]
    public void NoBuilderTakesARedWhileItIsHalved()
    {
        Assert.Contains("!halving", WorkerTypes.Of(WorkKind.Dev)!.Filter.Labels);
        Assert.Contains("Halve", WorkerTypes.Of(WorkKind.Analyze)!.Events);
    }
}
