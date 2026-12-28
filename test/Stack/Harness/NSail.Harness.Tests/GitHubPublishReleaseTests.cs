// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// A packages' release page: a draft until its last file is on it, so a refused upload publishes nothing.
public sealed class GitHubPublishReleaseTests : IDisposable
{
    const string Upload = "https://uploads.github.com/repos/o/r/releases/9/assets";

    readonly string _dir = Directory.CreateTempSubdirectory("page-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, true);
    }

    sealed class Releases(string? published = null, string? refuse = null) : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri!.Host == "api.github.com" && request.Content is not null ? await request.Content.ReadAsStringAsync(ct) : "";
            var uri = request.RequestUri!.ToString();
            Seen.Add($"{request.Method} {uri} {body}".Trim());
            var (status, json) = (request.Method.Method, uri) switch
            {
                ("GET", _) when published is null => (HttpStatusCode.NotFound, """{"message":"Not Found"}"""),
                ("GET", _) => (HttpStatusCode.OK, published),
                ("POST", _) when uri.StartsWith(Upload, StringComparison.Ordinal) && refuse is not null && uri.EndsWith(refuse, StringComparison.Ordinal) => (HttpStatusCode.BadGateway, """{"message":"upload failed"}"""),
                ("POST", _) when uri.StartsWith(Upload, StringComparison.Ordinal) => (HttpStatusCode.Created, "{}"),
                ("POST", _) => (HttpStatusCode.Created, $$"""{"id":9,"draft":true,"assets":[],"upload_url":"{{Upload}}{?name,label}"}"""),
                _ => (HttpStatusCode.OK, "{}"),
            };
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    static GitHubRepository Repo(HttpMessageHandler handler)
    {
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") })
        {
            Delay = (_, _) => Task.CompletedTask,
        };
        return new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");
    }

    string[] Files(params string[] names)
    {
        return [.. names.Select(n =>
        {
            var file = Path.Combine(_dir, n);
            File.WriteAllBytes(file, [1]);
            return file;
        })];
    }

    [Fact]
    public async Task ThePageIsPublishedOnceEveryFileIsOnIt()
    {
        var handler = new Releases();

        await Repo(handler).PublishRelease("v0.1.1776", Files("A.0.1.1776.nupkg", "a-0.1.1776.tgz"));

        Assert.Equal(
        [
            "GET https://api.github.com/repos/o/r/releases/tags/v0.1.1776",
            """POST https://api.github.com/repos/o/r/releases {"tag_name":"v0.1.1776","name":"v0.1.1776","draft":true,"generate_release_notes":true}""",
            $"POST {Upload}?name=A.0.1.1776.nupkg",
            $"POST {Upload}?name=a-0.1.1776.tgz",
            """PATCH https://api.github.com/repos/o/r/releases/9 {"draft":false}""",
        ], handler.Seen);
    }

    // A draft is never the latest: a page that is not to be is told so as it is published.
    [Fact]
    public async Task APageThatIsNotTheLatestIsPublishedSo()
    {
        var handler = new Releases();

        await Repo(handler).PublishRelease("v0.1.1776", Files("A.0.1.1776.nupkg"), latest: false);

        Assert.Equal("""PATCH https://api.github.com/repos/o/r/releases/9 {"draft":false,"make_latest":"false"}""", handler.Seen[^1]);
        Assert.DoesNotContain(handler.Seen[1], "make_latest", StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedFileLeavesTheDraftUnpublished()
    {
        var handler = new Releases(refuse: "a-0.1.1776.tgz");

        await Assert.ThrowsAsync<GitHubException>(() => Repo(handler).PublishRelease("v0.1.1776", Files("A.0.1.1776.nupkg", "a-0.1.1776.tgz")));

        Assert.Contains(handler.Seen, s => s.Contains("\"draft\":true", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Seen, s => s.StartsWith("PATCH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APublishedPageTakesOnlyWhatItLacks()
    {
        var handler = new Releases(published: $$"""{"id":9,"draft":false,"assets":[{"name":"A.0.1.1776.nupkg"}],"upload_url":"{{Upload}}{?name,label}"}""");

        await Repo(handler).PublishRelease("v0.1.1776", Files("A.0.1.1776.nupkg", "a-0.1.1776.tgz"));

        Assert.Equal(["GET https://api.github.com/repos/o/r/releases/tags/v0.1.1776", $"POST {Upload}?name=a-0.1.1776.tgz"], handler.Seen);
    }
}
