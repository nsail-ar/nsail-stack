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

    [Fact]
    public async Task TheCapsTriageIsTheNewestRedsSort()
    {
        const string sha = "abcdef0123456789abcdef0123456789abcdef01";
        var sorted = Said(TimeSpan.FromHours(4), $"Ready.\n<!-- harness:triage Shop.E2E.A=complex:{sha} -->");
        bool Trusted(StoryComment c)
        {
            return c.Author == "harness";
        }

        Assert.Equal([sha], ReleaseJob.ComplexOf([sorted], ["Shop.E2E.A"], Trusted)!.Culprits);
        // A red after the sort, or tests it never named, are another red's.
        Assert.Null(ReleaseJob.ComplexOf([sorted, Said(TimeSpan.FromHours(1), "Red again.\n<!-- harness:failed Shop.E2E.A -->")], ["Shop.E2E.A"], Trusted));
        Assert.Null(ReleaseJob.ComplexOf([sorted], ["Shop.E2E.B"], Trusted));
    }

    static async Task<List<ReleaseCandidate>> Candidates(Issue story, params StoryComment[] comments)
    {
        return await Candidates(new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml", Suite = "test/Apps/{Product}/NSail.{Product}.E2E" }, story, comments);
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
    public async Task TheTwoHoursRunFromTheNewestRed()
    {
        var again = await Candidates(Red(Stages.Analyze, TimeSpan.FromHours(6)), Said(TimeSpan.FromMinutes(10), "Red again.\n<!-- harness:failed Shop.E2E.A -->"));
        var past = await Candidates(Red(Stages.Analyze, TimeSpan.FromHours(6)), Said(TimeSpan.FromMinutes(121), "Red again.\n<!-- harness:failed Shop.E2E.A -->"));
        var forged = await Candidates(Red(Stages.Analyze, TimeSpan.FromHours(6)), Said(TimeSpan.FromMinutes(10), "Red again.\n<!-- harness:failed Shop.E2E.A -->", "someone"));

        Assert.Empty(again);
        Assert.Single(past);
        Assert.Single(forged);
    }

    [Fact]
    public async Task TheCapActsOncePerRed()
    {
        var candidates = await Candidates(Red(Stages.Ready, TimeSpan.FromHours(9)),
            Said(TimeSpan.FromHours(6), $"Reverted.\n{Markers.Capped}"),
            Said(TimeSpan.FromHours(3), "Red again.\n<!-- harness:failed Shop.E2E.A -->"));

        Assert.Equal(ReleaseJob.Capped, Assert.Single(candidates).Why);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("packages")]
    [InlineData("no suite")]
    public async Task OnlyACutThatCarriesFixesIsCappedOrHalved(string kind)
    {
        var release = kind switch
        {
            "check" => new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Integration = true },
            "packages" => new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Suite = "s", Packages = new PackagesOptions() },
            _ => new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml" },
        };

        var lit = new Dictionary<int, DateTimeOffset>();

        Assert.Empty(await Candidates(release, Red(Stages.Review, TimeSpan.FromHours(3)), lit));
        Assert.Empty(await Candidates(release, Red(Stages.Ready, TimeSpan.FromMinutes(5), Labels.Halving), lit));
        // No cut of it would revert: the andon counts nothing down.
        Assert.Empty(lit);
    }

    [Fact]
    public async Task ARedACutCarriesFixesForCountsDown()
    {
        var lit = new Dictionary<int, DateTimeOffset>();
        var red = Red(Stages.Review, TimeSpan.FromMinutes(30));

        await Candidates(new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml", Suite = "test/Apps/{Product}/NSail.{Product}.E2E" }, red, lit);

        Assert.Equal(red.CreatedAt, lit[1]);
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
