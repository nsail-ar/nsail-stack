// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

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

    // The service index is read once a feed, an answer that names no publish address too.
    [Fact]
    public async Task TheServiceIndexIsReadOnce()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("push-").FullName, "Acme.Stack.0.2.0.nupkg");
        await File.WriteAllBytesAsync(file, [1]);
        var bare = new Feed(HttpStatusCode.Created, """{ "version": "3.0.0", "resources": [] }""");
        var feed = new NuGetFeed(new HttpClient(bare), "https://feed.example/index.json", "acme-bot", "s3cret");

        Assert.Equal("https://feed.example/index.json names no PackagePublish/2.0.0", await feed.Push(file));
        Assert.Equal("https://feed.example/index.json names no PackagePublish/2.0.0", await feed.Push(file));
        Assert.Single(bare.Seen);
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

    // The Stack's cut from its own checkout: `0.1.N` past the newest `v` tag whatever the commits, the
    // NuGet packages pushed, `v{version}` tagged on the remote, the page carrying every package, the
    // pin's PR opened in the default repository over an older one, naming the released story — and a
    // line in the log for each. With the older pin's whole run under way everything ships the same, and the
    // pin's PR alone is not opened: that run is left to its verdict.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheStacksCutShipsItsLineAndMovesThePin(bool tested)
    {
        var root = Directory.CreateTempSubdirectory("stack-cut-").FullName;
        try
        {
            var remote = Path.Combine(root, "stack.git");
            var dir = Path.Combine(root, "checkout");
            await Shell.Git(root, "init", "-q", "--bare", "-b", "main", remote);
            await Shell.Git(root, "clone", "-q", remote, dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "release.paths"), "src\n");
            await Shell.Git(dir, "add", "release.paths");
            await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "fix: a lookup's width");
            await Shell.Git(dir, "tag", "v0.1.1774");
            await Shell.Git(dir, "tag", "v0.1.1775");
            await Shell.Git(dir, "tag", "optical/v0.130.0");
            Directory.CreateDirectory(Path.Combine(dir, "src"));
            await File.WriteAllTextAsync(Path.Combine(dir, "src", "Lookup.cs"), "class Lookup;\n");
            await Shell.Git(dir, "add", "src");
            await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "app#12: feat(harness): a pinned header");
            await Shell.Git(dir, "push", "-q", "origin", "HEAD:main");
            var sha = (await Shell.GitOut(dir, "rev-parse", "HEAD")).Trim();

            var token = Path.Combine(root, "token");
            await File.WriteAllTextAsync(token, "s3cret\n");
            var options = new HarnessOptions
            {
                Machine = "box",
                WorkRoot = Path.Combine(root, "work"),
                Registry = new RegistryOptions { User = "acme-bot", TokenFile = token },
                Repositories =
                [
                    new RepositoryOptions { Name = "acme/app" },
                    new RepositoryOptions
                    {
                        Name = "acme/stack",
                        Label = "area:stack",
                        Build = new BuildOptions { Solution = "Stack.sln" },
                        Pin = new PinOptions { File = "Directory.Build.props", Pattern = "<StackVersion>([^<]+)</StackVersion>", Ref = "v{version}", Branch = "stack/v{version}" },
                    },
                ],
                Workers =
                {
                    ["stack"] = new WorkerOptions
                    {
                        Type = "Release",
                        Product = "Stack",
                        Repository = "acme/stack",
                        TagPrefix = "",
                        Paths = "release.paths",
                        Suite = "Stack.sln",
                        When = new WhenOptions { Schedule = new ScheduleCondition { Start = "*/20 * * * *" } },
                        Packages = new PackagesOptions { Pack = "NSail.sln", Feed = "https://feed.example/index.json" },
                    },
                },
            };
            var home = new Home("<Project><StackVersion>0.1.1775</StackVersion></Project>");
            home.Open.Add(new PrRef(7, "stack: v0.1.1775", "stack/v0.1.1775", null, "acme/app"));
            home.Open.Add(new PrRef(8, "a story", "story/nsail-12", null, "acme/app"));
            var stack = new Stack(remote);
            var workspaces = new Dictionary<string, Workspace>
            {
                ["acme/app"] = new(Path.Combine(root, "ws-app"), remote, null, 1, "Gru", "gru@example.com"),
                ["acme/stack"] = new(Path.Combine(root, "ws-stack"), remote, null, 1, "Gru", "gru@example.com"),
            };
            var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(home, options.Repositories[0]), (stack, options.Repositories[1])]), workspaces,
                new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1))
            {
                Locks = tested ? new PinBumpTests.PinLocks(PinOffers.LockOf(7)) : null,
            };
            var feed = new Feed(HttpStatusCode.Created);
            var job = new ReleaseJob(new WorkItem(WorkKind.Release, null, null, "stack", ReleaseJob.DaysCut, null, Worker: "stack", ProductName: "stack"), ctx)
            {
                Feeds = new HttpClient(feed),
            };
            var output = Path.Combine(root, "publish");
            Directory.CreateDirectory(Path.Combine(output, "npm"));
            string[] packed = ["NSail.Data.0.1.1776.nupkg", "NSail.Data.0.1.1776.snupkg", "NSail.Messaging.0.1.1776.nupkg", "NSail.Messaging.0.1.1776.snupkg"];
            foreach (var file in packed) await File.WriteAllBytesAsync(Path.Combine(output, file), [1]);
            string[] tarballs = ["nsail-client-0.1.1776.tgz", "nsail-react-0.1.1776.tgz"];
            foreach (var file in tarballs) await File.WriteAllBytesAsync(Path.Combine(output, "npm", file), [1]);
            using var log = new StringWriter();

            var version = await job.NextVersion("stack", dir, ctx.StepOf(job.Item), log, CancellationToken.None);
            var tag = ReleaseVersion.TagOf(options.Workers["stack"].TagPrefixOf("stack"), version);
            var failed = await job.Deliver(options.Workers["stack"].Packages!, output, version, tag, sha, dir, log, CancellationToken.None);

            Assert.Null(failed);
            Assert.Equal(("0.1.1776", "v0.1.1776"), (version, tag));
            Assert.Equal(2, feed.Seen.Count(s => s.Method == HttpMethod.Put));
            Assert.Contains($"{sha}\trefs/tags/v0.1.1776^{{}}", await Shell.GitOut(dir, "ls-remote", "--tags", remote));
            Assert.Equal(["v0.1.1776"], stack.Released);
            Assert.Equal([.. packed.Concat(tarballs).Select(f => ("v0.1.1776", f))], stack.Attached.OrderBy(a => a.File, StringComparer.Ordinal));
            var lines = log.ToString();
            if (tested)
            {
                Assert.Empty(home.Opened);
                Assert.Empty(home.Committed);
                Assert.Empty(home.Closed);
                Assert.Contains("pin PR #7 (to 0.1.1775) is under test: no PR for 0.1.1776", lines);
            }
            else
            {
                var opened = Assert.Single(home.Opened);
                Assert.Equal("stack/v0.1.1776", opened.Branch);
                Assert.Contains("Story: app#12.", opened.Body);
                Assert.Equal(12, PinBumps.StoryOf(opened.Body, "app"));
                Assert.Equal(("stack/v0.1.1776", "Directory.Build.props", "<Project><StackVersion>0.1.1776</StackVersion></Project>"), Assert.Single(home.Committed));
                Assert.Equal(7, Assert.Single(home.Closed).Pr);
                Assert.Contains("opened PR #101: the pin from 0.1.1775 to 0.1.1776", lines);
            }
            Assert.Contains("version 0.1.1776 (v0.1.1776): after v0.1.1775", lines);
            Assert.Contains("pushed 2 package(s) to https://feed.example/index.json", lines);
            Assert.Contains($"tagged v0.1.1776 at {sha[..8]}", lines);
            Assert.Contains($"published v0.1.1776 at {sha[..8]}: 6 file(s) on its page", lines);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    // A red suite at the head ships nothing: no package on the feed, no tag, no page, no pin's PR.
    [Fact]
    public async Task ARedSuitePublishesNothing()
    {
        var root = Directory.CreateTempSubdirectory("stack-red-").FullName;
        try
        {
            var remote = Path.Combine(root, "stack.git");
            var seed = Path.Combine(root, "seed");
            await Shell.Git(root, "init", "-q", "--bare", "-b", "main", remote);
            await Shell.Git(root, "clone", "-q", remote, seed);
            await File.WriteAllTextAsync(Path.Combine(seed, "release.paths"), "src\n");
            await Shell.Git(seed, "add", "release.paths");
            await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "fix: the paths");
            await Shell.Git(seed, "tag", "v0.1.1775");
            Directory.CreateDirectory(Path.Combine(seed, "src"));
            await File.WriteAllTextAsync(Path.Combine(seed, "src", "Lookup.cs"), "class Lookup;\n");
            await Shell.Git(seed, "add", "src");
            await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "app#12: feat: a pinned header");
            await Shell.Git(seed, "push", "-q", "--tags", "origin", "HEAD:main");

            var token = Path.Combine(root, "token");
            await File.WriteAllTextAsync(token, "s3cret\n");
            var options = new HarnessOptions
            {
                Machine = "box",
                WorkRoot = Path.Combine(root, "work"),
                Registry = new RegistryOptions { User = "acme-bot", TokenFile = token },
                Repositories =
                [
                    new RepositoryOptions { Name = "acme/app" },
                    new RepositoryOptions
                    {
                        Name = "acme/stack",
                        Label = "area:stack",
                        Build = new BuildOptions { Solution = "Stack.sln" },
                        Pin = new PinOptions { File = "Directory.Build.props", Pattern = "<StackVersion>([^<]+)</StackVersion>", Ref = "v{version}", Branch = "stack/v{version}" },
                    },
                ],
                Workers =
                {
                    ["stack"] = new WorkerOptions
                    {
                        Type = "Release",
                        Product = "Stack",
                        Repository = "acme/stack",
                        TagPrefix = "",
                        Paths = "release.paths",
                        Suite = "Stack.sln",
                        When = new WhenOptions { Schedule = new ScheduleCondition { Start = "*/20 * * * *" } },
                        Packages = new PackagesOptions { Pack = "NSail.sln", Feed = "https://feed.example/index.json" },
                    },
                },
            };
            var home = new Home("<Project><StackVersion>0.1.1775</StackVersion></Project>");
            var stack = new Stack(remote) { Published = [new Release("v0.1.1775", DateTimeOffset.UtcNow.AddDays(-1))] };
            var workspaces = new Dictionary<string, Workspace>
            {
                ["acme/app"] = new(Path.Combine(root, "ws-app"), remote, null, 1, "Gru", "gru@example.com"),
                ["acme/stack"] = new(Path.Combine(root, "ws-stack"), remote, null, 1, "Gru", "gru@example.com"),
            };
            var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(home, options.Repositories[0]), (stack, options.Repositories[1])]), workspaces,
                new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
            var feed = new Feed(HttpStatusCode.Created);
            var job = new ReleaseJob(new WorkItem(WorkKind.Release, null, null, "stack", ReleaseJob.DaysCut, null, Worker: "stack", ProductName: "stack"), ctx)
            {
                Feeds = new HttpClient(feed),
            };

            var outcome = await job.Run(1, Path.Combine(root, "job.log"), CancellationToken.None);

            Assert.True(outcome.Failed, outcome.Summary);
            Assert.StartsWith("suite red at", outcome.Summary);
            Assert.Contains("No suite at Stack.sln.", await File.ReadAllTextAsync(Path.Combine(root, "job.log")));
            Assert.Empty(feed.Seen);
            Assert.DoesNotContain("v0.1.1776", await Shell.GitOut(seed, "ls-remote", "--tags", remote));
            Assert.Empty(stack.Released);
            Assert.Empty(home.Opened);
            Assert.Empty(home.Committed);
            Assert.Contains(stack.Marks, m => m.Context == Markers.SuiteContext("stack") && m.State == "failure");
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    // The default repository, holding the pin's file.
    sealed class Home(string pinFile) : DevJobRunTests.FileRepository(""), IRepository
    {
        public override Task<string?> FileAt(string path, string reference, CancellationToken ct = default)
        {
            return Task.FromResult<string?>(path == "Directory.Build.props" ? pinFile : null);
        }
    }

    // The repository the cut releases, keeping the pages it publishes.
    sealed class Stack(string remote) : DevJobRunTests.FileRepository(remote), IRepository
    {
        public new string Name => "acme/stack";

        public List<string> Released { get; } = [];

        public List<Release> Published { get; init; } = [];

        public List<(string Sha, string Context, string State)> Marks { get; } = [];

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Marks.Add((sha, context, state));
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<StatusMark>>([]);
        }

        public new Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<Release>>(Published);
        }

        public new Task PublishRelease(string tag, IReadOnlyList<string> files, CancellationToken ct = default, bool latest = true)
        {
            Released.Add(tag);
            Attached.AddRange(files.Select(f => (tag, Path.GetFileName(f))));
            return Task.CompletedTask;
        }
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

    sealed class Feed(HttpStatusCode answer, string index = """{ "version": "3.0.0", "resources": [ { "@id": "https://feed.example/push", "@type": "PackagePublish/2.0.0" } ] }""") : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string? Key, string? Auth)> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.Method, request.RequestUri!.ToString(), request.Headers.TryGetValues("X-NuGet-ApiKey", out var keys) ? keys.Single() : null, request.Headers.Authorization?.ToString()));
            var (status, body) = request.Method == HttpMethod.Get
                ? (HttpStatusCode.OK, index)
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
