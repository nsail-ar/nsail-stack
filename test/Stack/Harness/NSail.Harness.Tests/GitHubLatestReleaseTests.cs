// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// A product's newest release is found by its tag prefix however many releases of others were published since.
public class GitHubLatestReleaseTests
{
    sealed class Pages(int matchOn, int pages = int.MaxValue) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.Query);
            var page = int.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["page"] ?? "1");
            var items = Enumerable.Range(0, page >= pages ? 3 : 100).Select(i =>
                $$"""{"tag_name":"{{(page == matchOn && i == 7 ? "shop/v1.0.0" : "web/v" + page + "." + i)}}","draft":false,"published_at":"2026-11-{{28 - page % 20:00}}T00:00:00Z","body":""}""");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"[{string.Join(',', items)}]", Encoding.UTF8, "application/json") });
        }
    }

    sealed class Answers(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static string Published(string tag, int day)
    {
        return $$"""{"tag_name":"{{tag}}","draft":false,"prerelease":{{(tag.Contains('-') ? "true" : "false")}},"published_at":"2026-11-{{day:00}}T00:00:00Z","body":""}""";
    }

    // A build published with a suffix stands beside the versions: it is not the product's last release, and not
    // among its releases.
    [Fact]
    public async Task APreReleaseIsNoReleaseOfItsProduct()
    {
        var repo = Repo(new Answers($"[{Published("shop/v1.4.0-rc.1", 20)},{Published("shop/v1.3.0", 10)},{Published("shop/v1.3.0-preview.2", 5)}]"));

        Assert.Equal("shop/v1.3.0", (await repo.LatestRelease("shop/v"))?.Tag);
        Assert.Equal(["shop/v1.3.0"], (await repo.Releases()).Select(r => r.Tag));
    }

    sealed class OneTag(string tag, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var known = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath) == $"/repos/o/r/releases/tags/{tag}";
            return Task.FromResult(new HttpResponseMessage(known ? HttpStatusCode.OK : HttpStatusCode.NotFound) { Content = new StringContent(known ? body : """{"message":"Not Found"}""", Encoding.UTF8, "application/json") });
        }
    }

    // A commit or a reference the repository does not know is no word that the history lacks it.
    [Theory]
    [InlineData("ahead", true)]
    [InlineData("identical", true)]
    [InlineData("behind", false)]
    [InlineData("diverged", false)]
    [InlineData(null, null)]
    public async Task ACommitTheRepositoryDoesNotKnowIsNotOneItsHistoryLacks(string? status, bool? reaches)
    {
        var repo = Repo(status is null ? new OneTag("none", "") : new Answers($$"""{"status":"{{status}}"}"""));

        Assert.Equal(reaches, await repo.Reaches("v1.0.1", "abcdef12"));
        Assert.Equal(reaches == true, await repo.Holds("v1.0.1", "abcdef12"));
    }

    // Asked for by its very tag it is there, and a tag with no release is none.
    [Fact]
    public async Task APreReleaseIsFoundByItsTag()
    {
        var repo = Repo(new OneTag("shop/v1.4.0-rc.1", Published("shop/v1.4.0-rc.1", 20)));

        Assert.Equal("shop/v1.4.0-rc.1", (await repo.ReleaseAt("shop/v1.4.0-rc.1"))?.Tag);
        Assert.Null(await repo.ReleaseAt("shop/v1.4.0-rc.2"));
    }

    // Nor is its tag the newest of a line.
    [Fact]
    public async Task APreReleasesTagIsNotTheNewestOfItsLine()
    {
        var repo = Repo(new Answers("""{"data":{"repository":{"refs":{"nodes":[{"name":"shop/v1.3.2-rc.1"},{"name":"shop/v1.3.1"},{"name":"shop/v1.3.0"}]}}}}"""));

        Assert.Equal("shop/v1.3.1", await repo.NewestTag("shop/v1.3."));
    }

    static GitHubRepository Repo(HttpMessageHandler handler)
    {
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        return new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");
    }

    [Fact]
    public async Task AReleaseOnTheThirdPageIsFound()
    {
        var handler = new Pages(matchOn: 3);

        var found = await Repo(handler).LatestRelease("shop/v");

        Assert.Equal("shop/v1.0.0", found?.Tag);
        Assert.Equal(3, handler.Asked.Count);
    }

    [Fact]
    public async Task AWalkThatHitsItsLimitThrowsRatherThanAnswerNone()
    {
        var handler = new Pages(matchOn: -1);

        await Assert.ThrowsAsync<GitHubPageLimitException>(() => Repo(handler).LatestRelease("shop/v"));
        Assert.Equal(GitHubRepository.MaxReleasePages, handler.Asked.Count);
    }

    [Fact]
    public async Task AHistoryThatEndsWithoutTheProductIsNone()
    {
        var handler = new Pages(matchOn: -1, pages: 2);

        Assert.Null(await Repo(handler).LatestRelease("shop/v"));
        Assert.Equal(2, handler.Asked.Count);
    }
}
