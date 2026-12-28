// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Api;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Watching;
using NSail.Problems;

namespace NSail.Harness.Tests;

// What a lane's work affects, asked of the harness: the checkout is the slot of the running job its
// holder names, the change is everything since the merge-base with the default branch (uncommitted
// work included), and the answer is the gate's two filters written into that slot.
public sealed class AffectedTests : IDisposable
{
    const string Solution = "S.slnx";
    const string Kit = "src/Kit/Kit.csproj";
    const string App = "src/App/App.csproj";
    const string KitTests = "test/Kit.Tests/Kit.Tests.csproj";
    const string KitDataTests = "test/Kit.Data.Tests/Kit.Data.Tests.csproj";
    const string Suite = "test/App.E2E/App.E2E.csproj";

    readonly string _root = Directory.CreateTempSubdirectory("affected").FullName;

    static BuildOptions Build => new() { Solution = Solution, Roots = ["src", "test"], Integration = ["Acme.Data.Testing"] };

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    // The browser suite's last cut: a class that fits a PR's ten minutes, one that does not, and one that
    // opened no page of the app.
    static readonly SuiteRecord Record = new()
    {
        Worker = "release-app",
        Suite = Suite,
        Sha = "cafe1234",
        Red = ["App.E2E.Pages.Old"],
        Classes = new Dictionary<string, SuiteClass>
        {
            ["App.E2E.Pages"] = new() { Seconds = 120, Projects = ["App"] },
            ["App.E2E.Slow"] = new() { Seconds = 700, Projects = ["App"] },
            ["App.E2E.Api"] = new() { Seconds = 30, Projects = [] },
        },
    };

    static GateSuites Suites()
    {
        return new GateSuites(null, [new GateSuite(Record, new Dictionary<string, string>())]);
    }

    // A repository of a kit, an app over it, its unit tests and its database tests, on main; with a
    // browser suite over the app when asked.
    async Task<string> Origin(bool suite = false)
    {
        var dir = Path.Combine(_root, "origin");
        if (suite) Write(dir, Suite, Referencing("..\\..\\src\\App\\App.csproj"));
        Write(dir, Solution, $"<Solution>{string.Concat(new[] { Kit, App, KitTests, KitDataTests }.Concat(suite ? [Suite] : []).Select(p => $"<Project Path=\"{p}\" />"))}</Solution>");
        Write(dir, Kit, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        Write(dir, "src/Kit/Thing.cs", "class Thing {}");
        Write(dir, App, Referencing("..\\Kit\\Kit.csproj"));
        Write(dir, "src/App/Page.cs", "class Page {}");
        Write(dir, KitTests, Referencing("..\\..\\src\\Kit\\Kit.csproj"));
        Write(dir, KitDataTests, "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Acme.Data.Testing\" Version=\"1.0.0\" /><ProjectReference Include=\"..\\..\\src\\Kit\\Kit.csproj\" /></ItemGroup></Project>");
        Write(dir, "docs/guide.md", "# Guide");
        await Shell.Git(dir, "init", "-q", "-b", "main");
        await Commit(dir, "base");
        return dir;
    }

    async Task<string> Clone(string origin, string at)
    {
        await Shell.Git(_root, "clone", "-q", origin, at);
        return at;
    }

    [Fact]
    public async Task UncommittedWorkInAKitBuildsTheKitAndWhatIsAboveItAndTestsWithoutTheDatabase()
    {
        var dir = await Clone(await Origin(), Path.Combine(_root, "slot"));
        Write(dir, "src/Kit/Thing.cs", "class Thing { int x; }");

        var work = await new DotNetBuilder(Build, 4).Work(dir, await Head(dir));

        Assert.Equal("affected.slnf", work.Build);
        Assert.Equal("affected-tests.slnf", work.Test);
        Assert.Equal((4, 4, 1), (work.Projects, work.Of, work.Integration));
        Assert.Contains($"\"{KitTests}\"", File.ReadAllText(Path.Combine(dir, "affected-tests.slnf")));
        Assert.DoesNotContain(KitDataTests, File.ReadAllText(Path.Combine(dir, "affected-tests.slnf")));
    }

    // No gate runs a database suite any more: the builder runs the affected ones before it pushes,
    // from a third filter of their own.
    [Fact]
    public async Task TheAffectedDatabaseSuitesAreTheirOwnFilter()
    {
        var dir = await Clone(await Origin(), Path.Combine(_root, "slot"));
        Write(dir, "src/Kit/Thing.cs", "class Thing { int x; }");

        var work = await new DotNetBuilder(Build, 4).Work(dir, await Head(dir));
        var suites = File.ReadAllText(Path.Combine(dir, "affected-integration.slnf"));

        Assert.Equal("affected-integration.slnf", work.IntegrationTest);
        Assert.Contains($"\"{KitDataTests}\"", suites);
        Assert.DoesNotContain(KitTests, suites);
        Assert.Equal("", (await Shell.Git(dir, "status", "--porcelain", "--", "*.slnf")).Trim());
    }

    [Fact]
    public async Task CommittedWorkOnTheBranchCountsAndTheFiltersNeverRideACommit()
    {
        var dir = await Clone(await Origin(), Path.Combine(_root, "slot"));
        var mergeBase = await Head(dir);
        Write(dir, "src/App/Page.cs", "class Page { int y; }");
        await Commit(dir, "the app");

        var builder = new DotNetBuilder(Build, 4);
        var first = await builder.Work(dir, mergeBase);
        var again = await builder.Work(dir, mergeBase);

        Assert.Equal((1, (string?)null, (string?)null), (first.Projects, first.Test, first.IntegrationTest));
        Assert.Equal("affected.slnf", again.Build);
        Assert.Equal(1, again.Projects);
        Assert.Equal("", (await Shell.Git(dir, "status", "--porcelain")).Trim());
    }

    [Fact]
    public async Task NothingABuildReadsChangedBuildsNothing()
    {
        var dir = await Clone(await Origin(), Path.Combine(_root, "slot"));
        Write(dir, "docs/guide.md", "# Guide, again");

        var work = await new DotNetBuilder(Build, 4).Work(dir, await Head(dir));
        var untouched = await new DotNetBuilder(Build, 4).Work(await Clone(Path.Combine(_root, "origin"), Path.Combine(_root, "other")), await Head(dir));

        Assert.Null(work.Build);
        Assert.Null(work.Test);
        Assert.Null(untouched.Build);
        Assert.False(File.Exists(Path.Combine(dir, "affected.slnf")));
    }

    [Fact]
    public async Task WhatCannotBeProvenNarrowerBuildsTheSolutionItselfAndTestsWithoutTheDatabase()
    {
        var dir = await Clone(await Origin(), Path.Combine(_root, "slot"));
        Write(dir, "Directory.Build.props", "<Project />");

        var builder = new DotNetBuilder(Build, 4);
        var unprovable = await builder.Work(dir, await Head(dir));
        var unread = await builder.Work(dir, "");

        Assert.Equal(Solution, unprovable.Build);
        Assert.Equal("affected-tests.slnf", unprovable.Test);
        Assert.Equal("affected-integration.slnf", unprovable.IntegrationTest);
        Assert.Equal((4, 4, 1), (unprovable.Projects, unprovable.Of, unprovable.Integration));
        Assert.Equal(Solution, unread.Build);
    }

    // A fourth file, hidden as the filters are: per browser suite the classes a PR's gate would run for
    // the work, the ones that fit its minutes, as the filter the gate passes for them. None for a
    // repository that gives a selected run no minutes, or work no class is selected for.
    [Fact]
    public async Task TheClassesAGateWouldRunOfEachBrowserSuiteAreAFileOfTheirOwn()
    {
        var dir = await Clone(await Origin(suite: true), Path.Combine(_root, "slot"));
        var at = await Head(dir);
        Write(dir, "src/App/Page.cs", "class Page { int y; }");
        var minutes = Build;
        minutes.GateMinutes = 10;

        var work = await new DotNetBuilder(minutes, 4).Work(dir, at, suites: Suites());
        var none = await new DotNetBuilder(Build, 4).Work(dir, at, suites: Suites());
        var unasked = await new DotNetBuilder(minutes, 4).Work(dir, at);

        Assert.Equal("affected-suites.txt", work.BrowserTest);
        Assert.Equal($"{Suite}\t{SuiteRecords.Filter(["App.E2E.Pages."], Record.Red)}\n", File.ReadAllText(Path.Combine(dir, "affected-suites.txt")));
        Assert.Equal($"{Suite}\t(FullyQualifiedName~App.E2E.Pages.)&FullyQualifiedName!=App.E2E.Pages.Old\n", File.ReadAllText(Path.Combine(dir, "affected-suites.txt")));
        Assert.Equal(("affected.slnf", 2), (work.Build, work.Projects));
        Assert.Equal("M src/App/Page.cs", (await Shell.Git(dir, "status", "--porcelain")).Trim());
        Assert.Null(none.BrowserTest);
        Assert.Null(unasked.BrowserTest);

        await Shell.Git(dir, "checkout", "-q", "--", "src/App/Page.cs");
        Write(dir, "test/Kit.Tests/Sums.cs", "class Sums {}");
        Assert.Null((await new DotNetBuilder(minutes, 4).Work(dir, at, suites: Suites())).BrowserTest);
    }

    // The handler reads the records a PR's gate would select by: this disk's, and the fleet's when the
    // remote holds any.
    [Fact]
    public async Task TheHarnessAnswersWithTheSuitesFileByTheRecordsAGateSelectsBy()
    {
        var origin = await Origin(suite: true);
        var minutes = Build;
        minutes.GateMinutes = 10;
        var (handler, running, workspace) = Harness(origin, minutes);
        var dir = await Clone(origin, workspace.SlotPath(2));
        Write(dir, "src/App/Page.cs", "class Page { int y; }");
        running["job-dev"] = new RunningJob("job-dev", new WorkItem(WorkKind.Dev, 5, null, "rest", "rest", Worker: "dev"), 2, DateTimeOffset.UtcNow, Path.Combine(_root, "dev.log"));

        var unrecorded = await handler.Handle(new GetAffected { Holder = "dev-5", Repository = "acme/app" });
        SuiteRecords.Save(Path.Combine(_root, "work"), "acme/app", Record);
        var work = await handler.Handle(new GetAffected { Holder = "dev-5", Repository = "acme/app" });

        Assert.Null(unrecorded.BrowserTest);
        Assert.Equal("affected-suites.txt", work.BrowserTest);
        Assert.StartsWith($"{Suite}\t(FullyQualifiedName~App.E2E.Pages.)", File.ReadAllText(Path.Combine(dir, "affected-suites.txt")));
    }

    // The handler finds the checkout from the holder alone: the running job's slot in the
    // repository's own slots, the merge-base read against the remote's default branch.
    [Fact]
    public async Task TheHarnessAnswersForTheSlotOfTheJobTheHolderNames()
    {
        var origin = await Origin();
        var (handler, running, workspace) = Harness(origin);
        var dir = await Clone(origin, workspace.SlotPath(2));
        Write(dir, "src/App/Page.cs", "class Page { int y; }");
        running["job-dev"] = new RunningJob("job-dev", new WorkItem(WorkKind.Dev, 5, null, "rest", "rest", Worker: "dev"), 2, DateTimeOffset.UtcNow, Path.Combine(_root, "dev.log"));

        var work = await handler.Handle(new GetAffected { Holder = "dev-5", Repository = "acme/app" });

        Assert.Equal(("affected.slnf", 1), (work.Build, work.Projects));
        Assert.True(File.Exists(Path.Combine(dir, "affected.slnf")));
        Assert.False(File.Exists(Path.Combine(workspace.SlotPath(1), "affected.slnf")));
    }

    [Fact]
    public async Task AHolderNoRunningJobHoldsOrARepositoryTheHarnessDoesNotKnowIsRefused()
    {
        var (handler, running, _) = Harness(await Origin());
        running["job-dev"] = new RunningJob("job-dev", new WorkItem(WorkKind.Dev, 5, null, "rest", "rest", Worker: "dev"), 2, DateTimeOffset.UtcNow, Path.Combine(_root, "dev.log"));

        await Assert.ThrowsAsync<BusinessException>(() => handler.Handle(new GetAffected { Holder = "dev-6" }));
        await Assert.ThrowsAsync<BusinessException>(() => handler.Handle(new GetAffected { Holder = "dev-5", Repository = "acme/other" }));
        await Assert.ThrowsAsync<BusinessException>(() => handler.Handle(new GetAffected { Holder = "dev-5" }));
    }

    (HarnessHandler Handler, ConcurrentDictionary<string, RunningJob> Running, Workspace Workspace) Harness(string origin, BuildOptions? build = null)
    {
        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app", Build = build ?? Build }],
            Workers = { [Record.Worker] = new WorkerOptions { Type = "Release", Product = "App", Enabled = false } },
        };
        var workspace = new Workspace(Path.Combine(_root, "ws"), origin, null, 2, "Gru", "gru@example.com");
        var repo = new DevJobRunTests.FileRepository("unused");
        var repos = new Repositories.RepositorySet([(repo, options.Repositories[0])]);
        var ctx = new JobContext(new MemoryBoard(), repos, new Dictionary<string, Workspace> { [repo.Name] = workspace }, new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var loop = new HarnessLoop(null!, new MemoryBoard(), new JobLimitTests.Locks(), workspace,
            new JobHistory(Path.Combine(_root, "history")), new JobStats(null), ctx, new BuildLeases(1), null!, Options.Create(options), new Lifetime(), new HarnessMetrics(),
            new WatchState(null), new HarnessState(Path.Combine(_root, "state")), NullLogger<HarnessLoop>.Instance);
        var running = (ConcurrentDictionary<string, RunningJob>)typeof(HarnessLoop).GetField("_running", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(loop)!;
        return (new HarnessHandler(loop, options, null!, null!, null!, null!, null!, repos, null!, ctx, null!), running, workspace);
    }

    static string Referencing(string project)
    {
        return $"<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"{project}\" /></ItemGroup></Project>";
    }

    static async Task<string> Head(string dir)
    {
        return (await Shell.Git(dir, "rev-parse", "HEAD")).Trim();
    }

    static async Task Commit(string dir, string message)
    {
        await Shell.Git(dir, "add", ".");
        await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
    }

    static void Write(string dir, string path, string text)
    {
        var full = Path.Combine(dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;

        public void StopApplication()
        {
        }
    }
}
