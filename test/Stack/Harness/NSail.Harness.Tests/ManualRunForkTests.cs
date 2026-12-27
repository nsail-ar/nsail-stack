// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using NSail.Harness.Api;
using NSail.Harness.GitHub;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Problems;

namespace NSail.Harness.Tests;

// A job a hand sends takes the crew rule the planner applies: a PR whose head lives in another repository is never gated or reviewed.
public class ManualRunForkTests
{
    sealed class Pulls(string headRepo) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = $$$$"""{"title":"app#1: x","state":"open","head":{"ref":"story/app-1","sha":"abc","repo":{"full_name":"{{{{headRepo}}}}"}}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static HarnessHandler Handler(string headRepo)
    {
        var options = new RepositoryOptions { Name = "o/r" };
        var gh = new GitHubClient(new HttpClient(new Pulls(headRepo)) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, options, new StoryNames("app", ["story"]), "t");
        return new HarnessHandler(null!, new HarnessOptions(), null!, null!, null!, null!, null!, new RepositorySet([(repo, options)]), null!, null!, null!);
    }

    // A second repository, Gated or not, whose PRs answer with this head.
    static HarnessHandler Handler(string headRepo, bool gated)
    {
        var home = new RepositoryOptions { Name = "o/r" };
        var other = new RepositoryOptions { Name = "o/stack", Label = "area:stack", Gated = gated, Build = new BuildOptions { Solution = "S.sln" } };
        var gh = new GitHubClient(new HttpClient(new Pulls(headRepo)) { BaseAddress = new Uri("https://api.github.com/") });
        var names = new StoryNames("app", ["story"]);
        var set = new RepositorySet([(new GitHubRepository(gh, home, names, "t"), home), (new GitHubRepository(gh, other, names, "t"), other)]);
        return new HarnessHandler(null!, new HarnessOptions(), null!, null!, null!, null!, null!, set, null!, null!, null!);
    }

    // A hand reaches a Gated repository's PR by naming it; the crew rule reads that repository's heads.
    [Fact]
    public async Task AGatedRepositorysPrIsGatedByHandWhenNamed()
    {
        await Assert.ThrowsAsync<NullReferenceException>(() => Handler("o/stack", gated: true).Handle(new RunJob { Kind = WorkKind.Gate, Story = 1, Pr = 1, Repository = "o/stack" }));
        var fork = await Assert.ThrowsAsync<BusinessException>(() => Handler("o/r", gated: true).Handle(new RunJob { Kind = WorkKind.Review, Story = 1, Pr = 1, Repository = "o/stack" }));
        Assert.Equal("harness.run.fork", Assert.Single(fork.Issues).Source);
    }

    [Fact]
    public async Task ARepositoryNotGatedOrNotKnownOrADevNamingOneIsRefused()
    {
        var ungated = await Assert.ThrowsAsync<BusinessException>(() => Handler("o/stack", gated: false).Handle(new RunJob { Kind = WorkKind.Gate, Story = 1, Pr = 1, Repository = "o/stack" }));
        Assert.Equal("harness.run.ungated", Assert.Single(ungated.Issues).Source);
        await Assert.ThrowsAsync<BusinessException>(() => Handler("o/x", gated: true).Handle(new RunJob { Kind = WorkKind.Gate, Story = 1, Pr = 1, Repository = "o/x" }));
        var dev = await Assert.ThrowsAsync<BusinessException>(() => Handler("o/stack", gated: true).Handle(new RunJob { Kind = WorkKind.Dev, Story = 1, Repository = "o/stack" }));
        Assert.Equal("harness.run.shape", Assert.Single(dev.Issues).Source);
    }

    [Theory]
    [InlineData(WorkKind.Gate)]
    [InlineData(WorkKind.Review)]
    public async Task AForksPrIsNotGatedOrReviewedByHand(WorkKind kind)
    {
        var e = await Assert.ThrowsAsync<BusinessException>(() => Handler("fork/r").Handle(new RunJob { Kind = kind, Story = 1, Pr = 1 }));

        Assert.Equal("harness.run.fork", Assert.Single(e.Issues).Source);
    }

    [Fact]
    public async Task AnOwnHeadPassesTheCrewRuleAndReachesTheLoop()
    {
        await Assert.ThrowsAsync<NullReferenceException>(() => Handler("O/R").Handle(new RunJob { Kind = WorkKind.Gate, Story = 1, Pr = 1 }));
    }
}
