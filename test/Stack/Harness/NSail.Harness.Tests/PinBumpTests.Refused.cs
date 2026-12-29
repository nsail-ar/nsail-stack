// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A green pin's merge refused because main moved during the call is sent again, a few times; any other
// refusal ends the job, and the green stands either way.
public partial class PinBumpTests
{
    const string Moved = "Base branch was modified. Review and try the merge again.";

    // GitHub over HTTP: its merges are refused with these answers in turn, then accepted.
    sealed class MergeHost(params (HttpStatusCode Status, string Message)[] refusals) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        public GitHubRepository Repository()
        {
            var gh = new GitHubClient(new HttpClient(this) { BaseAddress = new Uri("https://api.github.com/") });
            return new GitHubRepository(gh, new RepositoryOptions { Name = "acme/app" }, new StoryNames("nsail", ["story"]), "t");
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var status = HttpStatusCode.OK;
            var body = """{"title":"stack: v1","state":"open","head":{"ref":"stack/v1","sha":"abc","repo":{"full_name":"acme/app"}}}""";
            if (request.Method == HttpMethod.Put)
            {
                Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
                body = """{"merged":true}""";
                if (Bodies.Count <= refusals.Length)
                {
                    (status, var message) = refusals[Bodies.Count - 1];
                    body = $$"""{"message":"{{message}}","status":"{{(int)status}}"}""";
                }
            }
            return new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    static (HttpStatusCode, string)[] MovedTimes(int times)
    {
        return [.. Enumerable.Repeat((HttpStatusCode.MethodNotAllowed, Moved), times)];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AGreenPinRefusedBecauseMainMovedIsMergedOnALaterSend(int refused)
    {
        var host = new MergeHost(MovedTimes(refused));
        var repo = Judged(green: true);
        repo.Merging = host.Repository().Merge;

        var outcome = await Run(Gate(repo, new MemoryBoard()));

        Assert.Equal($"pin to {Version} landed", outcome.Summary);
        Assert.Equal((Pr, Sha), Assert.Single(repo.Merges));
        Assert.Equal(refused + 1, host.Bodies.Count);
        Assert.All(host.Bodies, b => Assert.Contains($"\"sha\":\"{Sha}\"", b));
        Assert.Equal(Enumerable.Range(1, refused).Select(s => TimeSpan.FromSeconds(s)), repo.Waits);
    }

    [Fact]
    public async Task AWholeRunRefusedOnceBecauseMainMovedLandsAndRunsItsSuitesOnce()
    {
        using var bench = await Bench.Of(new SaidBuilder(Green(), AllRan, OnMain()));
        var host = new MergeHost(MovedTimes(1));
        bench.Repo.Merging = host.Repository().Merge;

        var outcome = await bench.Run();

        Assert.Equal($"pin to {Version} landed", outcome.Summary);
        Assert.Equal(2, host.Bodies.Count);
        Assert.Equal((Pr, bench.Sha), Assert.Single(bench.Repo.Merges));
        Assert.Equal(1, bench.Builder.Gates);
    }

    [Fact]
    public async Task AWholeGreenRefusedOnEverySendStandsAndTheNextPassMergesIt()
    {
        using var bench = await Bench.Of(new SaidBuilder(Green(), AllRan, OnMain()));
        var host = new MergeHost(MovedTimes(3));
        bench.Repo.Merging = host.Repository().Merge;

        var refused = await bench.Run();

        Assert.True(refused.Idle);
        Assert.Equal($"pin to {Version} green, not merged: main kept moving, tried 3 times", refused.Summary);
        Assert.Equal(3, host.Bodies.Count);
        Assert.Equal(2, bench.Repo.Waits.Count);
        Assert.Empty(bench.Repo.Merges);
        Assert.Empty(bench.Repo.Closed);
        Assert.True(Markers.WholeGreenAt(bench.Bodies, bench.Sha));

        var landed = await bench.Run();

        Assert.Equal($"pin to {Version} landed", landed.Summary);
        Assert.Equal(4, host.Bodies.Count);
        Assert.Equal((Pr, bench.Sha), Assert.Single(bench.Repo.Merges));
        Assert.Equal(1, bench.Builder.Gates);
    }

    [Theory]
    [InlineData(HttpStatusCode.MethodNotAllowed, "Pull Request is not mergeable")]
    [InlineData(HttpStatusCode.MethodNotAllowed, "Required status check is expected.")]
    [InlineData(HttpStatusCode.Conflict, "Head branch was modified. Review and try the merge again.")]
    [InlineData(HttpStatusCode.Conflict, Moved)]
    public async Task AGreenPinRefusedForAnotherReasonIsSentOnceAndSaysIt(HttpStatusCode status, string message)
    {
        var host = new MergeHost((status, message));
        var repo = Judged(green: true);
        repo.Merging = host.Repository().Merge;

        var outcome = await Run(Gate(repo, new MemoryBoard()));

        Assert.True(outcome.Idle);
        Assert.StartsWith($"pin to {Version} green, not merged: {(int)status} PUT /repos/acme/app/pulls/{Pr}/merge: ", outcome.Summary);
        Assert.Contains(message, outcome.Summary);
        Assert.Single(host.Bodies);
        Assert.Empty(repo.Waits);
        Assert.Empty(repo.Merges);
    }
}
