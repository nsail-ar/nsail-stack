// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A PR's selected run on a machine that cannot run what its change selects: an integration project whose
// database does not answer here and a browser suite whose Chromium does not launch here are left to the
// cut because of the machine, out of what runs, and a browser suite the change affects that no record
// names is left with "no record". None of them makes the PR red. The dotnet it runs is a script first on
// the child's PATH that writes each line it was given.
public sealed class FleetGateTests : IDisposable
{
    const string App = "src/App/App.csproj";
    const string Testing = "src/Data.Testing/Data.Testing.csproj";
    const string WebTests = "test/App.Web.Tests/App.Web.Tests.csproj";
    const string E2E = "test/App.E2E/App.E2E.csproj";
    const string Other = "test/Other.E2E/Other.E2E.csproj";
    const string LibTests = "test/Lib.Tests/Lib.Tests.csproj";
    const string LibDataTests = "test/Lib.Data.Tests/Lib.Data.Tests.csproj";

    readonly string _root = Directory.CreateTempSubdirectory().FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    [FactOn("unix")]
    public async Task WhatThisMachineCannotRunAndWhatNoRecordNamesAreLeftToTheCutOnAGreenGate()
    {
        var (repo, baseSha, env, said) = await Fixture();
        var integration = new SuiteRecord { Worker = "integration", Sha = "cafe1234", Projects = new Dictionary<string, double> { ["App.Web.Tests"] = 30 } };
        var suites = new GateSuites(integration, [new GateSuite(E2ERecord(20), env)]) { Unrecorded = [Other], IntegrationUnable = "localhost:5434 does not answer" };
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx", Integration = ["Data.Testing"], GateIntegration = true, GateMinutes = 10 }, 1);

        var result = await builder.Gate(repo, baseSha, env, TimeSpan.FromMinutes(1), TextWriter.Null, suites: suites);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(suites.Selected.Ran);
        Assert.Equal([(WebTests, LeftWhy.Machine), (Other, LeftWhy.NoRecord), (E2E, LeftWhy.Machine)], suites.Selected.Left.Select(l => (l.Piece.Name, l.Why)));
        Assert.Equal("Selected run: nothing ran, 0 min. Left to the cut: `App.Web.Tests` (this machine cannot run it: localhost:5434 does not answer, ~0.5 min), "
            + "`Other.E2E` (no record), "
            + "`App.E2E` 1 class(es): `Pages` (this machine cannot run it: the browser does not launch here: exit 1: Error: Executable doesn't exist at /home/gate/chrome, ~0.3 min).", GateJob.Covered(suites.Selected, new HarnessTexts(), 10));
        var lines = File.ReadAllLines(said);
        Assert.Contains(lines, l => l.StartsWith("exec ", StringComparison.Ordinal) && l.Contains("App.E2E.runtimeconfig.json", StringComparison.Ordinal) && l.EndsWith("install chromium", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("test ", StringComparison.Ordinal));
    }

    // With no record of the integration suite anywhere and no minute budget, the integration projects
    // would run unplanned: a machine whose database does not answer leaves them to the cut all the same.
    [FactOn("unix")]
    public async Task IntegrationProjectsWithNoRecordAndNoBudgetAreLeftByAMachineThatCannotRunThem()
    {
        var (repo, baseSha, env, said) = await Fixture();
        var suites = new GateSuites(null, []) { IntegrationUnable = "localhost:5434 does not answer" };
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx", Integration = ["Data.Testing"], GateIntegration = true }, 1);

        var result = await builder.Gate(repo, baseSha, env, TimeSpan.FromMinutes(1), TextWriter.Null, suites: suites);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([(WebTests, LeftWhy.Machine)], suites.Selected.Left.Select(l => (l.Piece.Name, l.Why)));
        Assert.DoesNotContain(File.ReadAllLines(said), l => l.StartsWith("test ", StringComparison.Ordinal));
    }

    // A browser suite past the PR's minutes is not checked to launch: the cut runs it, and the gate spends
    // nothing on its browser.
    [FactOn("unix")]
    public async Task ABrowserSuitePastTheBudgetIsNotCheckedToLaunch()
    {
        var (repo, baseSha, env, said) = await Fixture();
        var suites = new GateSuites(null, [new GateSuite(E2ERecord(20 * 60), env)]);
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx", GateMinutes = 10 }, 1);

        var result = await builder.Gate(repo, baseSha, env, TimeSpan.FromMinutes(1), TextWriter.Null, suites: suites);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([(E2E, LeftWhy.Budget)], suites.Selected.Left.Select(l => (l.Piece.Name, l.Why)));
        Assert.DoesNotContain(File.ReadAllLines(said), l => l.StartsWith("exec ", StringComparison.Ordinal));
    }

    // One class of the suite fits and one does not: the browser is asked once, neither class runs, and the
    // minutes the first would have taken go to the integration project that was past them.
    [FactOn("unix")]
    public async Task ABrowserThatDoesNotLaunchLeavesEveryClassOfItsSuiteAndItsMinutesToTheNext()
    {
        var (repo, baseSha, env, said) = await Fixture();
        var classes = new Dictionary<string, SuiteClass>
        {
            ["App.E2E.Pages"] = new() { Seconds = 400, Projects = ["App"] },
            ["App.E2E.Slow"] = new() { Seconds = 550, Projects = ["App"] },
        };
        var integration = new SuiteRecord { Worker = "integration", Sha = "cafe1234", Projects = new Dictionary<string, double> { ["App.Web.Tests"] = 500 } };
        var suites = new GateSuites(integration, [new GateSuite(E2ERecord(0) with { Classes = classes }, env)]);
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx", Integration = ["Data.Testing"], GateIntegration = true, GateMinutes = 10 }, 1);

        var result = await builder.Gate(repo, baseSha, env, TimeSpan.FromMinutes(45), TextWriter.Null, suites: suites);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([WebTests], suites.Selected.Ran.Select(r => r.Piece.Name));
        Assert.Equal([("Pages", LeftWhy.Machine), ("Slow", LeftWhy.Machine)], suites.Selected.Left.Select(l => (l.Piece.Short!, l.Why)));
        var lines = File.ReadAllLines(said);
        Assert.Single(lines, l => l.Contains("screenshot", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith($"test {E2E}", StringComparison.Ordinal));
    }

    // A change to the whole solution still runs what a suite always runs: not where its endpoint does not
    // answer, and not for a suite no record names, whose classes are unknown.
    [FactOn("unix")]
    public async Task AWholeSolutionChangeLeavesWhatAlwaysRunsWhereThisMachineCannotRunIt()
    {
        var (repo, _, env, said) = await Fixture();
        var classes = new Dictionary<string, SuiteClass>
        {
            ["App.E2E.Drawer"] = new() { Seconds = 20, Always = true },
            ["App.E2E.Pages"] = new() { Seconds = 20, Projects = ["App"] },
        };
        var suites = new GateSuites(null, [new GateSuite(E2ERecord(0) with { Classes = classes }, env, "localhost:5434 does not answer")]) { Unrecorded = [Other] };
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx", GateMinutes = 10 }, 1);

        var result = await builder.Gate(repo, null, env, TimeSpan.FromMinutes(45), TextWriter.Null, suites: suites);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(suites.Selected.Ran);
        Assert.Equal([("Pages", LeftWhy.Whole), ("Drawer", LeftWhy.Machine), (Other, LeftWhy.NoRecord)], suites.Selected.Left.Select(l => (l.Piece.Short ?? l.Piece.Name, l.Why)));
        Assert.DoesNotContain(File.ReadAllLines(said), l => l.StartsWith($"test {E2E}", StringComparison.Ordinal));
    }

    // Neither listed project builds on the app the change touches: the integration one is built and runs
    // first under the budget, and the plain one joins the unit tests.
    [FactOn("unix")]
    public async Task AListedIntegrationProjectRunsFirstAndAListedUnitProjectJoinsTheUnitTestsThoughTheChangeReachesNeither()
    {
        var (repo, baseSha, env, said) = await Fixture();
        var integration = new SuiteRecord { Worker = "integration", Sha = "cafe1234", Projects = new Dictionary<string, double> { ["App.Web.Tests"] = 30, ["Lib.Data.Tests"] = 400 } };
        StoryTest[] listed = [new("test/Lib.Data.Tests"), new("test/Lib.Tests", "Sums"), new("src/App")];
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx", Integration = ["Data.Testing"], GateIntegration = true, GateMinutes = 10 }, 1);

        var unlisted = new GateSuites(integration, []);
        await builder.Gate(repo, baseSha, env, TimeSpan.FromMinutes(45), TextWriter.Null, suites: unlisted);
        Assert.Equal([WebTests], unlisted.Selected.Ran.Select(r => r.Piece.Name));
        Assert.DoesNotContain("Lib.", File.ReadAllText(Path.Combine(repo, "affected.slnf")));
        Assert.False(File.Exists(Path.Combine(repo, "affected-tests.slnf")));

        var suites = new GateSuites(integration, []) { Listed = listed };
        var result = await builder.Gate(repo, baseSha, env, TimeSpan.FromMinutes(45), TextWriter.Null, suites: suites);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([(LibDataTests, PieceRank.Listed), (WebTests, PieceRank.Reached)], suites.Selected.Ran.Select(r => (r.Piece.Name, r.Piece.Rank)));
        Assert.Contains($"\"{LibDataTests}\"", File.ReadAllText(Path.Combine(repo, "affected.slnf")));
        Assert.Contains($"\"{LibDataTests}\"", File.ReadAllText(Path.Combine(repo, "affected-integration.slnf")));
        Assert.Contains($"\"{LibTests}\"", File.ReadAllText(Path.Combine(repo, "affected-tests.slnf")));
        Assert.DoesNotContain(LibTests, File.ReadAllText(Path.Combine(repo, "affected-integration.slnf")));
    }

    // A listed integration project is left as any other is: past the budget, and by a machine that cannot run it.
    [FactOn("unix")]
    public async Task AListedIntegrationProjectIsLeftPastTheBudgetOrByAMachineThatCannotRunIt()
    {
        var (repo, baseSha, env, _) = await Fixture();
        var integration = new SuiteRecord { Worker = "integration", Sha = "cafe1234", Projects = new Dictionary<string, double> { ["App.Web.Tests"] = 30, ["Lib.Data.Tests"] = 700 } };
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx", Integration = ["Data.Testing"], GateIntegration = true, GateMinutes = 10 }, 1);

        var past = new GateSuites(integration, []) { Listed = [new StoryTest("test/Lib.Data.Tests")] };
        await builder.Gate(repo, baseSha, env, TimeSpan.FromMinutes(45), TextWriter.Null, suites: past);
        var unable = new GateSuites(integration, []) { Listed = [new StoryTest("test/Lib.Data.Tests")], IntegrationUnable = "localhost:5434 does not answer" };
        await builder.Gate(repo, baseSha, env, TimeSpan.FromMinutes(45), TextWriter.Null, suites: unable);

        Assert.Equal([WebTests], past.Selected.Ran.Select(r => r.Piece.Name));
        Assert.Equal([(LibDataTests, LeftWhy.Budget)], past.Selected.Left.Select(l => (l.Piece.Name, l.Why)));
        Assert.Equal([(WebTests, LeftWhy.Machine), (LibDataTests, LeftWhy.Machine)], unable.Selected.Left.Select(l => (l.Piece.Name, l.Why)));
    }

    static SuiteRecord E2ERecord(double seconds)
    {
        return new SuiteRecord
        {
            Worker = "release-app",
            Suite = E2E,
            Sha = "cafe1234",
            Classes = new Dictionary<string, SuiteClass> { ["App.E2E.Pages"] = new() { Seconds = seconds, Projects = ["App"] } },
        };
    }

    // A repository whose one commit changes the app every suite reaches and two test projects of a library do not, App.E2E built with Playwright and
    // its runtime files, and a dotnet whose browser does not launch.
    async Task<(string Repo, string BaseSha, Dictionary<string, string> Env, string Said)> Fixture()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        Project(repo, App);
        Project(repo, Testing);
        Project(repo, WebTests, App, Testing);
        Project(repo, E2E, App);
        Project(repo, Other, App);
        Project(repo, LibTests);
        Project(repo, LibDataTests, Testing);
        File.WriteAllText(Path.Combine(repo, "S.slnx"), $"<Solution>\n{string.Concat(new[] { App, Testing, WebTests, E2E, Other, LibTests, LibDataTests }.Select(p => $"  <Project Path=\"{p}\" />\n"))}</Solution>\n");
        File.WriteAllText(Path.Combine(repo, "src/App/Page.cs"), "class Page { }\n");
        await Shell.Git(repo, "init", "-q");
        await Shell.Git(repo, "add", "-A");
        await Shell.Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "base");
        var baseSha = await Shell.GitOut(repo, "rev-parse", "HEAD");
        File.WriteAllText(Path.Combine(repo, "src/App/Page.cs"), "class Page { int Changed; }\n");
        await Shell.Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-am", "change");
        var bin = Directory.CreateDirectory(Path.Combine(repo, "test/App.E2E/bin/Release/net11.0")).FullName;
        foreach (var file in new[] { "Microsoft.Playwright.dll", "App.E2E.dll", "App.E2E.deps.json", "App.E2E.runtimeconfig.json" }) File.WriteAllText(Path.Combine(bin, file), "");

        var tools = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var said = Path.Combine(_root, "said");
        File.WriteAllText(said, "");
        Executable.Write(Path.Combine(tools, "dotnet"), $"#!/bin/sh\necho \"$*\" >> '{said}'\ncase \"$*\" in\n  *screenshot*) echo \"Error: Executable doesn't exist at /home/gate/chrome\"; exit 1;;\nesac\nexit 0\n");
        return (repo, baseSha, new Dictionary<string, string> { ["PATH"] = $"{tools}:{Environment.GetEnvironmentVariable("PATH")}" }, said);
    }

    static void Project(string repo, string path, params string[] references)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(repo, path))!);
        var folder = Path.GetDirectoryName(path)!;
        var refs = string.Concat(references.Select(r => $"    <ProjectReference Include=\"{Path.GetRelativePath(folder, r)}\" />\n"));
        File.WriteAllText(Path.Combine(repo, path), $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n{refs}  </ItemGroup>\n</Project>\n");
    }
}
