// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// The provider's own promises: merge names the head the review read, never deletes a branch the base repository does
// not own, and a PR of another repository or an unlisted author is no story's PR.
public class GitHubMergeTests
{
    sealed class Recorder(string headRepo) : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            var body = request.Method == HttpMethod.Get
                ? $$$$"""{"title":"app#1: x","state":"open","head":{"ref":"story/app-1","sha":"abc","repo":{"full_name":"{{{{headRepo}}}}"}}}"""
                : "{}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static async Task<List<string>> Merge(string headRepo)
    {
        var handler = new Recorder(headRepo);
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        await repo.Merge(1, "abc");

        return handler.Sent;
    }

    [Fact]
    public async Task AnOwnHeadIsDeletedAfterTheMerge()
    {
        var sent = await Merge("o/r");

        Assert.Contains("DELETE /repos/o/r/git/refs/heads/story/app-1", sent);
    }

    [Fact]
    public async Task AForkHeadIsMergedAndNeverDeletedInTheBase()
    {
        var sent = await Merge("fork/r");

        Assert.Contains("PUT /repos/o/r/pulls/1/merge", sent);
        Assert.DoesNotContain(sent, s => s.StartsWith("DELETE"));
    }

    // A branch's PRs are asked for in every state, by the branch as the repository's own.
    [Fact]
    public async Task TheBranchsPrsAreAskedForInEveryState()
    {
        var handler = new Listing("""[{"number":6913,"state":"closed"},{"number":6926,"state":"open"}]""");
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        var prs = await repo.PrsFrom("stack/v0.1.5");

        Assert.Equal([6913, 6926], prs);
        Assert.StartsWith("/repos/o/r/pulls?state=all&head=o%3Astack%2Fv0.1.5&per_page=100", Assert.Single(handler.Asked));
    }

    // A retarget sends the PR its new base, and nothing else of it.
    [Fact]
    public async Task ARetargetSendsThePrItsNewBase()
    {
        var handler = new Sends();
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        await repo.Retarget(7, "stack/v0.1.6");

        Assert.Equal(("PATCH /repos/o/r/pulls/7", """{"base":"stack/v0.1.6"}"""), Assert.Single(handler.Seen));
    }

    sealed class Sends : HttpMessageHandler
    {
        public List<(string Call, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(($"{request.Method} {request.RequestUri!.AbsolutePath}", request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        }
    }

    // A PR tells how many commits its head holds over its base.
    [Fact]
    public async Task APrTellsItsCommits()
    {
        var handler = new Listing("""{"title":"stack: v1","state":"open","head":{"ref":"stack/v1","sha":"abc","repo":{"full_name":"o/r"}},"commits":2}""");
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        Assert.Equal(2, (await repo.Pr(7)).Commits);
    }

    // A branch cut at a commit is created there, the default branch's head never asked for.
    [Fact]
    public async Task ABranchCutAtACommitStartsThere()
    {
        var handler = new Cuts();
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        var sha = await repo.Commit("stack/v2", "Directory.Build.props", "<Project />", "stack: v2", from: "abc123");

        Assert.Equal("c1", sha);
        Assert.Equal(("POST /repos/o/r/git/refs", """{"ref":"refs/heads/stack/v2","sha":"abc123"}"""), handler.Seen[0]);
        Assert.DoesNotContain(handler.Seen, c => c.Call.Contains("/commits/", StringComparison.Ordinal));
    }

    sealed class Cuts : HttpMessageHandler
    {
        public List<(string Call, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(($"{request.Method} {request.RequestUri!.AbsolutePath}", request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            var body = request.Method == HttpMethod.Put ? """{"commit":{"sha":"c1"}}""" : """{"sha":"f1"}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    sealed class Listing(string body) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    sealed class MovedHead : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            if (request.Method == HttpMethod.Put)
            {
                var sent = await request.Content!.ReadAsStringAsync(ct);
                var status = sent.Contains("\"sha\":\"reviewed\"") ? HttpStatusCode.Conflict : HttpStatusCode.OK;
                return new HttpResponseMessage(status) { Content = new StringContent("""{"message":"Head branch was modified."}""", Encoding.UTF8, "application/json") };
            }
            var pr = """{"title":"app#1: x","state":"open","head":{"ref":"story/app-1","sha":"moved","repo":{"full_name":"o/r"}}}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.Method == HttpMethod.Get ? pr : "{}", Encoding.UTF8, "application/json") };
        }
    }

    // A PR whose head is the release branch itself: its cut and later fixes still use it.
    sealed class ReleaseHead : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            var pr = """{"title":"chore: the release's docs","state":"open","head":{"ref":"release/shop/20261203","sha":"abc","repo":{"full_name":"o/r"}},"base":{"ref":"main"}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.Method == HttpMethod.Get ? pr : "{}", Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task AReleaseBranchAPrMergedIsKeptAndThePrNamesItsBase()
    {
        var handler = new ReleaseHead();
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        await repo.Merge(1, "abc");

        Assert.Contains("PUT /repos/o/r/pulls/1/merge", handler.Sent);
        Assert.DoesNotContain(handler.Sent, s => s.StartsWith("DELETE"));
        Assert.Equal("main", (await repo.Pr(1)).Base);
    }

    [Fact]
    public async Task AMergeNamesTheReviewedHeadAndIsRefusedWhenTheHeadMoved()
    {
        var handler = new MovedHead();
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        await Assert.ThrowsAsync<GitHubException>(() => repo.Merge(1, "reviewed"));

        Assert.DoesNotContain(handler.Sent, s => s.StartsWith("DELETE"));
    }

    sealed class Reads(string headRepo, string user) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var pr = $$$$"""{"number":1,"title":"app#1: x","state":"open","user":{"login":"{{{{user}}}}"},"head":{"ref":"story/app-1","sha":"abc","repo":{"full_name":"{{{{headRepo}}}}"}}}""";
            var body = path.EndsWith("/pulls") ? $"[{pr}]" : pr;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static async Task<int> Found(string headRepo, string user)
    {
        var gh = new GitHubClient(new HttpClient(new Reads(headRepo, user)) { BaseAddress = new Uri("https://api.github.com/") });
        var options = new RepositoryOptions { Name = "o/r", Authors = ["crew"] };
        var repo = new GitHubRepository(gh, options, new StoryNames("app", ["story"]), "t");

        return (await repo.PrsOf(1, "open")).Count;
    }

    [Fact]
    public async Task AnOwnPrByAListedAuthorIsTheStorys()
    {
        Assert.Equal(1, await Found("o/r", "crew"));
    }

    [Fact]
    public async Task AnOwnPrByAnUnlistedAuthorIsNotTheStorys()
    {
        Assert.Equal(0, await Found("o/r", "stranger"));
    }

    [Fact]
    public async Task AForkPrIsNotTheStorys()
    {
        Assert.Equal(0, await Found("fork/r", "crew"));
    }

    sealed class RepoSettings(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var found = request.RequestUri!.AbsolutePath == "/repos/o/r";
            return Task.FromResult(new HttpResponseMessage(found ? HttpStatusCode.OK : HttpStatusCode.NotFound) { Content = new StringContent(found ? body : "{}", Encoding.UTF8, "application/json") });
        }
    }

    [Theory]
    [InlineData("""{"full_name":"o/r","delete_branch_on_merge":true}""", true)]
    [InlineData("""{"full_name":"o/r","delete_branch_on_merge":false}""", false)]
    [InlineData("""{"full_name":"o/r"}""", false)]
    public async Task TheRepositorySaysWhetherItDeletesMergedHeads(string body, bool deletes)
    {
        var gh = new GitHubClient(new HttpClient(new RepoSettings(body)) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        Assert.Equal(deletes, await repo.DeletesMergedHeads());
    }

    sealed class Runs(string runs) : HttpMessageHandler
    {
        public List<string> Posted { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post) Posted.Add(request.RequestUri!.AbsolutePath);
            var body = request.Method == HttpMethod.Get ? runs : "{}";
            return Task.FromResult(new HttpResponseMessage(request.Method == HttpMethod.Post ? HttpStatusCode.Created : HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static string Run(long id, long workflow, string conclusion, int attempt, string started, string sha = "abc")
    {
        return $$"""{"id":{{id}},"workflow_id":{{workflow}},"head_sha":"{{sha}}","event":"pull_request","status":"completed","conclusion":"{{conclusion}}","run_attempt":{{attempt}},"run_started_at":"{{started}}"}""";
    }

    // A head's failed jobs run once more in each workflow whose newest run is red, and only once: a red run
    // already run again, or a run of another head, buys nothing.
    [Theory]
    [InlineData(1, "failure", "/repos/o/r/actions/runs/2/rerun-failed-jobs")]
    [InlineData(2, "failure", null)]
    [InlineData(1, "startup_failure", null)]
    public async Task AHeadsFailedJobsRunOnceMore(int attempt, string conclusion, string? posted)
    {
        var runs = $$"""{"workflow_runs":[{{Run(1, 10, "failure", 1, "2026-12-11T08:00:00Z")}},{{Run(2, 10, conclusion, attempt, "2026-12-11T09:00:00Z")}},{{Run(3, 20, "success", 1, "2026-12-11T09:00:00Z")}},{{Run(4, 30, "failure", 1, "2026-12-11T09:00:00Z", "other")}}]}""";
        var handler = new Runs(runs);
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });
        var repo = new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");

        var sent = await repo.RerunFailed("abc");

        Assert.Equal(posted is null ? 0 : 1, sent);
        Assert.Equal(posted is null ? [] : [posted], handler.Posted);
    }
}
