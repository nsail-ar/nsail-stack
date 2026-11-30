// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// The release's page right after its tag's push: the releases API does not see a tag pushed a moment ago.
public class GitHubCreateReleaseTests
{
    const string NotYet = """{"message":"Validation Failed","errors":[{"resource":"Release","code":"custom","message":"Published releases must have a valid tag"}]}""";

    sealed class Releases(int notYet, string refusal = NotYet) : HttpMessageHandler
    {
        public int Posts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Posts++;
            var (status, body) = Posts <= notYet ? (HttpStatusCode.UnprocessableEntity, refusal) : (HttpStatusCode.Created, "{}");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static (GitHubRepository Repo, List<TimeSpan> Waits) Repo(HttpMessageHandler handler)
    {
        var waits = new List<TimeSpan>();
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") })
        {
            Delay = (span, _) => { waits.Add(span); return Task.CompletedTask; },
        };
        return (new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t"), waits);
    }

    [Fact]
    public async Task ATagTheApiDoesNotSeeYetIsWaitedFor()
    {
        var handler = new Releases(notYet: 2);
        var (repo, waits) = Repo(handler);

        await repo.CreateRelease("ops/v0.41.0");

        Assert.Equal(3, handler.Posts);
        Assert.Equal([GitHubRepository.TagSettleWait, GitHubRepository.TagSettleWait], waits);
    }

    [Fact]
    public async Task ATagThatNeverAppearsFailsTheCut()
    {
        var handler = new Releases(notYet: int.MaxValue);
        var (repo, _) = Repo(handler);

        var e = await Assert.ThrowsAsync<GitHubException>(() => repo.CreateRelease("ops/v0.41.0"));

        Assert.Contains("must have a valid tag", e.Message);
        Assert.Equal(GitHubRepository.TagSettleAttempts, handler.Posts);
    }

    [Fact]
    public async Task AnyOtherRefusalIsNotWaitedOut()
    {
        var handler = new Releases(notYet: int.MaxValue, refusal: """{"message":"Validation Failed","errors":[{"resource":"Release","code":"invalid","field":"name"}]}""");
        var (repo, waits) = Repo(handler);

        await Assert.ThrowsAsync<GitHubException>(() => repo.CreateRelease("ops/v0.41.0"));

        Assert.Equal(1, handler.Posts);
        Assert.Empty(waits);
    }
}
