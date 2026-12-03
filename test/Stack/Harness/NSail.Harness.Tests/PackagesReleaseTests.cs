// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;

namespace NSail.Harness.Tests;

// A cut that ships packages: packed from the tested build at the cut's version, the npm workspaces
// moved to it together, and pushed to the feed over its own protocol.
public class PackagesReleaseTests
{
    [Fact]
    public void ThePackIsTheTestedBuildAtTheVersion()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln" }, 4);

        Assert.Equal(["pack", "S.sln", "--configuration", "Release", "--no-build", "--output", "/work/publish/stack", "-p:Version=0.2.0", "-p:InformationalVersion=0.2.0"],
            builder.PackArgs("S.sln", "0.2.0", "/work/publish/stack"));
    }

    [Fact]
    public void EachWorkspaceIsBuiltThenAllArePackedTogether()
    {
        Assert.Equal(
            [["run", "build", "--workspace=src/stack"], ["run", "build", "--workspace=src/ui"], ["pack", "--workspace=src/stack", "--workspace=src/ui", "--pack-destination", "/out/npm"]],
            ReleaseJob.NpmPack(["src/stack", "src/ui"], "/out/npm"));
        Assert.Empty(ReleaseJob.NpmPack([], "/out/npm"));
    }

    // Only a dependency a workspace already declares on another moves; a third party's stays as written.
    [Fact]
    public void TheWorkspacesMoveToTheVersionTogether()
    {
        var dir = Directory.CreateTempSubdirectory("versioned-").FullName;
        try
        {
            Write(dir, "src/stack", """{ "name": "@acme/stack", "version": "0.0.0", "dependencies": { "react": "^19.0.0" } }""");
            Write(dir, "src/ui", """{ "name": "@acme/ui", "version": "0.0.0", "peerDependencies": { "@acme/stack": "*", "react": "^19.0.0" } }""");

            Assert.Null(ReleaseJob.Versioned(dir, ["src/stack", "src/ui"], "0.2.0"));

            var stack = Read(dir, "src/stack");
            var ui = Read(dir, "src/ui");
            Assert.Equal(("0.2.0", "^19.0.0"), (stack["version"]!.GetValue<string>(), stack["dependencies"]!["react"]!.GetValue<string>()));
            Assert.Equal(("0.2.0", "0.2.0", "^19.0.0"), (ui["version"]!.GetValue<string>(), ui["peerDependencies"]!["@acme/stack"]!.GetValue<string>(), ui["peerDependencies"]!["react"]!.GetValue<string>()));
            Assert.Null(stack["dependencies"]!["@acme/ui"]);
            Assert.Equal("no npm package at src/gone/package.json".Replace('/', Path.DirectorySeparatorChar), ReleaseJob.Versioned(dir, ["src/stack", "src/gone"], "0.2.0"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TheServiceIndexNamesWherePackagesGo()
    {
        using var index = JsonDocument.Parse("""{ "version": "3.0.0", "resources": [ { "@id": "https://feed.example/query", "@type": "SearchQueryService" }, { "@id": "https://feed.example/push", "@type": "PackagePublish/2.0.0" } ] }""");
        using var none = JsonDocument.Parse("""{ "version": "3.0.0", "resources": [] }""");

        Assert.Equal("https://feed.example/push", NuGetFeed.Publish(index.RootElement));
        Assert.Null(NuGetFeed.Publish(none.RootElement));
    }

    // The token rides the request's headers; a version the feed already holds stands.
    [Theory]
    [InlineData(HttpStatusCode.Created, null)]
    [InlineData(HttpStatusCode.Conflict, null)]
    [InlineData(HttpStatusCode.Forbidden, "Acme.Stack.0.2.0.nupkg refused by the feed: 403 no write")]
    public async Task APushIsOneAuthorizedPut(HttpStatusCode answer, string? expected)
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("push-").FullName, "Acme.Stack.0.2.0.nupkg");
        await File.WriteAllBytesAsync(file, [1, 2, 3]);
        var feed = new Feed(answer);

        var refused = await new NuGetFeed(new HttpClient(feed), "https://feed.example/index.json", "acme-bot", "s3cret").Push(file);

        Assert.Equal(expected, refused);
        var put = Assert.Single(feed.Seen, s => s.Method == HttpMethod.Put);
        Assert.Equal(("https://feed.example/push", "s3cret", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("acme-bot:s3cret"))), (put.Uri, put.Key, put.Auth));
        Assert.DoesNotContain("s3cret", put.Uri);
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }

    // A feed that cannot be reached is the cut's red, not an exception out of it.
    [Fact]
    public async Task AFeedThatFailsToAnswerRefusesInsteadOfThrowing()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("push-").FullName, "Acme.Stack.0.2.0.nupkg");
        await File.WriteAllBytesAsync(file, [1]);

        var refused = await new NuGetFeed(new HttpClient(new Down()), "https://feed.example/index.json", "acme-bot", "s3cret").Push(file);

        Assert.Contains("not pushed", refused);
        Assert.DoesNotContain("s3cret", refused);
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }

    [Fact]
    public async Task AFeedThatTimesOutRefusesInsteadOfThrowing()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("push-").FullName, "Acme.Stack.0.2.0.nupkg");
        await File.WriteAllBytesAsync(file, [1]);

        var refused = await new NuGetFeed(new HttpClient(new Hung()), "https://feed.example/index.json", "acme-bot", "s3cret").Push(file);

        Assert.Contains("not pushed", refused);
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }

    sealed class Hung : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            throw new TaskCanceledException("timed out", new TimeoutException());
        }
    }

    sealed class Down : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    sealed class Feed(HttpStatusCode answer) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string? Key, string? Auth)> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method, request.RequestUri!.ToString(), request.Headers.TryGetValues("X-NuGet-ApiKey", out var keys) ? keys.Single() : null, request.Headers.Authorization?.ToString()));
            var (status, body) = request.Method == HttpMethod.Get
                ? (HttpStatusCode.OK, """{ "version": "3.0.0", "resources": [ { "@id": "https://feed.example/push", "@type": "PackagePublish/2.0.0" } ] }""")
                : (answer, answer == HttpStatusCode.Forbidden ? "no write" : "");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static void Write(string dir, string workspace, string json)
    {
        Directory.CreateDirectory(Path.Combine(dir, workspace));
        File.WriteAllText(Path.Combine(dir, workspace, "package.json"), json);
    }

    static JsonObject Read(string dir, string workspace)
    {
        return JsonNode.Parse(File.ReadAllText(Path.Combine(dir, workspace, "package.json")))!.AsObject();
    }
}
