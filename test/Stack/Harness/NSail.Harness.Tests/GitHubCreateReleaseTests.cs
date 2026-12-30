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

    sealed class Notes : HttpMessageHandler
    {
        public List<(string Path, string Body)> Posts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Posts.Add((request.RequestUri!.AbsolutePath, await request.Content!.ReadAsStringAsync(ct)));
            var body = request.RequestUri.AbsolutePath.EndsWith("/generate-notes", StringComparison.Ordinal) ? """{"name":"shop/v1.3.2","body":"What changed since 1.3.1"}""" : "{}";
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    // The release's own call picks the tag its notes start from, by date: a fix's notes are asked for since its line's last version.
    [Fact]
    public async Task AReleaseThatFollowsAGivenTagTakesItsNotesFromThatTagOn()
    {
        var handler = new Notes();
        var (repo, _) = Repo(handler);

        await repo.CreateRelease("shop/v1.3.2", previous: "shop/v1.3.1");

        Assert.Equal(["/repos/o/r/releases/generate-notes", "/repos/o/r/releases"], handler.Posts.Select(p => p.Path));
        Assert.Equal("""{"tag_name":"shop/v1.3.2","previous_tag_name":"shop/v1.3.1"}""", handler.Posts[0].Body);
        Assert.Equal("""{"tag_name":"shop/v1.3.2","name":"shop/v1.3.2","body":"What changed since 1.3.1"}""", handler.Posts[1].Body);
    }

    // The code host makes each release it is sent the repository's latest unless told not to.
    [Theory]
    [InlineData(null, """{"tag_name":"shop/v1.3.2","name":"shop/v1.3.2","generate_release_notes":true,"make_latest":"false"}""")]
    [InlineData("shop/v1.3.1", """{"tag_name":"shop/v1.3.2","name":"shop/v1.3.2","body":"What changed since 1.3.1","make_latest":"false"}""")]
    public async Task AReleaseThatIsNotTheLatestIsSentSo(string? previous, string page)
    {
        var handler = new Notes();
        var (repo, _) = Repo(handler);

        await repo.CreateRelease("shop/v1.3.2", previous: previous, latest: false);

        Assert.Equal(page, handler.Posts[^1].Body);
    }

    [Fact]
    public async Task AReleaseThatFollowsNoGivenTagLeavesItsNotesToTheCodeHost()
    {
        var handler = new Notes();
        var (repo, _) = Repo(handler);

        await repo.CreateRelease("shop/v1.4.0");

        Assert.Equal(("/repos/o/r/releases", """{"tag_name":"shop/v1.4.0","name":"shop/v1.4.0","generate_release_notes":true}"""), Assert.Single(handler.Posts));
    }

    // A build published before its version is a pre-release, and never the repository's latest.
    [Theory]
    [InlineData(null, """{"tag_name":"shop/v1.4.0-rc.1","name":"shop/v1.4.0-rc.1","generate_release_notes":true,"prerelease":true,"make_latest":"false"}""")]
    [InlineData("shop/v1.3.0", """{"tag_name":"shop/v1.4.0-rc.1","name":"shop/v1.4.0-rc.1","body":"What changed since 1.3.1","prerelease":true,"make_latest":"false"}""")]
    public async Task ABuildWithASuffixIsPublishedAsAPreRelease(string? previous, string page)
    {
        var handler = new Notes();
        var (repo, _) = Repo(handler);

        await repo.CreateRelease("shop/v1.4.0-rc.1", previous: previous);

        Assert.Equal(page, handler.Posts[^1].Body);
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
