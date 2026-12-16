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
