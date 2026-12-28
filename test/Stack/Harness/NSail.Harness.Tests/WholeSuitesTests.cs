// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A pin's gate (GateSuites.Whole) runs every browser suite whole, each in its worker's environment,
// past a red one, and its log ends naming each suite and its result. The dotnet it runs is a script
// first on the child's PATH that writes each line it was given and fails what the test names.
public sealed class WholeSuitesTests : IDisposable
{
    const string Red = "test/Red.E2E/Red.E2E.csproj";
    const string Unbuilt = "test/Unbuilt.E2E/Unbuilt.E2E.csproj";
    const string Green = "test/Green.E2E/Green.E2E.csproj";
    const string Gone = "test/Gone.E2E/Gone.E2E.csproj";

    readonly string _root = Directory.CreateTempSubdirectory().FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    [FactOn("unix")]
    public async Task EverySuiteRunsPastARedOneAndTheLogNamesEachWithItsResult()
    {
        var result = await Gate($"\"test {Red}\") echo '  Failed Red.E2E.Pages.Opens [1 s]'; echo '  Failed Red.E2E.Pages.Saves [1 s]'; exit 1;;\n  \"build {Unbuilt}\") exit 1;;", Red, Unbuilt, Green);

        Assert.NotEqual(0, result.ExitCode);
        Assert.EndsWith($"Browser suites:\n{Red}: red, 2 test(s) failed\n{Unbuilt}: red, it does not build\n{Green}: green", result.Output.TrimEnd());
        var said = Said();
        Assert.DoesNotContain(said, l => l.StartsWith($"test {Unbuilt}", StringComparison.Ordinal));
        Assert.Contains($"test {Green} --configuration Release --no-build --verbosity minimal --blame-hang-timeout 10m --blame-hang-dump-type none --filter FullyQualifiedName!=Green.E2E.Old.Broken suite={Green} reached=", said);
        Assert.Contains($"test {Red} --configuration Release --no-build --verbosity minimal --blame-hang-timeout 10m --blame-hang-dump-type none suite={Red} reached=", said);
    }

    // A pin's PR is no story's: a list handed to its gate is not read, and it runs what it runs with none.
    [FactOn("unix")]
    public async Task APinsGateRunsTheSameWhateverTheListItIsHanded()
    {
        var none = await Gate("", Red, Green);
        var said = Said();
        File.Delete(Path.Combine(_root, "said"));
        _listed = [new StoryTest("test/Green.E2E", "Pages"), new StoryTest("test/Red.E2E")];

        var listed = await Gate("", Red, Green);

        Assert.Equal(none.Output, listed.Output);
        Assert.Equal(said, Said());
    }

    // The runner names a hung test under its abort and writes no `Failed` line: the gate does, so the
    // red is that test's and not the clock's.
    [FactOn("unix")]
    public async Task AHungTestIsARedByItsName()
    {
        const string abort = """
            The active test run was aborted. Reason: Test host process crashed
            Data collector 'Blame' message: The specified inactivity time of 10 minutes has elapsed. Collecting hang dumps from testhost and its child processes.

            Test Run Aborted.

            The test running when the crash occurred: 
            Red.E2E.Pages.Hangs

            This test may, or may not be the source of the crash.
            """;
        var result = await Gate($"\"test {Red}\") cat <<'ABORT'\n{abort}\nABORT\n  exit 1;;", Red, Green);

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.EndsWith($"Browser suites:\n{Red}: red, 1 test(s) failed\n{Green}: green", result.Output.TrimEnd());
        Assert.Equal("Failed Red.E2E.Pages.Hangs", Assert.Single(GateJob.FailureSet(result.Output, _root)));
        Assert.Contains("Hung: ", GateJob.Detail(result.Output, _root));
        Assert.Equal(["Red.E2E: it broke before its end"], _every.Short);
    }

    [FactOn("unix")]
    public async Task EverySuiteGreenIsAGreenGate()
    {
        var result = await Gate("", Red, Green);

        Assert.Equal(0, result.ExitCode);
        Assert.EndsWith($"Browser suites:\n{Red}: green\n{Green}: green", result.Output.TrimEnd());
    }

    [FactOn("unix")]
    public async Task ASuiteTheTreeNoLongerHasIsSaidAndNotRed()
    {
        var result = await Gate("", Gone, Green);

        Assert.Equal(0, result.ExitCode);
        Assert.EndsWith($"Browser suites:\n{Gone}: not in the tree, its cut's record is older than it\n{Green}: green", result.Output.TrimEnd());
        Assert.DoesNotContain(Said(), l => l.Contains(Gone, StringComparison.Ordinal));
    }

    // What the gate reads of the run past its log: the suites that ran, and the ones that did not end.
    [FactOn("unix")]
    public async Task TheRunSaysWhichSuitesDidNotReachTheirEndAndWhy()
    {
        const string summary = "echo 'Failed!  - Failed: 1, Passed: 3, Skipped: 0, Total: 4, Duration: 1 s - X.dll (net11.0)'";
        await Gate($"\"test {Red}\") echo '  Failed Red.E2E.Pages.Opens [1 s]'; {summary}; exit 1;;\n  \"build {Unbuilt}\") exit 1;;\n  \"test {Green}\") exit 134;;", Red, Unbuilt, Green, Gone);

        Assert.True(_every.Reached);
        Assert.Equal(["Red.E2E", "Green.E2E"], _every.Ran);
        Assert.Equal(["Unbuilt.E2E: it does not build", "Green.E2E: it ended with no failed test"], _every.Short);

        await Gate($"\"test {Red}\") echo '  Failed Red.E2E.Pages.Opens [1 s]'; echo 'The active test run was aborted. Reason: Test host process crashed'; {summary}; exit 1;;", Red);
        Assert.Equal(["Red.E2E: it broke before its end"], _every.Short);

        await Gate("\"build S.slnx\"|\"build gate.slnf\") exit 1;;\n  build*) exit 1;;", Red);
        Assert.False(_every.Reached);
    }

    [FactOn("unix")]
    public async Task ASuiteWhoseCutLeftMoreRedsThanAWholeRunLeavesOutIsNotRunAndTheRunIsShortOfIt()
    {
        _old = Reds(DotNetBuilder.WholeLeavesOutMost + 1);

        var result = await Gate("", Red, Green);

        Assert.Equal(0, result.ExitCode);
        Assert.EndsWith($"Browser suites:\n{Red}: green\n{Green}: not run, {_old.Length} tests red at the cut's cafe1234 would be left out", result.Output.TrimEnd());
        Assert.DoesNotContain(Said(), l => l.StartsWith($"test {Green}", StringComparison.Ordinal));
        Assert.Equal(["Red.E2E"], _every.Ran);
        Assert.Equal([$"Green.E2E: {_old.Length} tests red at the cut's cafe1234 would be left out"], _every.Short);
        Assert.Empty(_every.LeftOut);
    }

    [FactOn("unix")]
    public async Task ASuiteWhoseCutLeftNoMoreRedsThanAWholeRunLeavesOutRunsWithoutThemAndTheRunCountsThem()
    {
        _old = Reds(DotNetBuilder.WholeLeavesOutMost);

        var result = await Gate("", Red, Green);

        Assert.Equal(0, result.ExitCode);
        Assert.EndsWith($"Browser suites:\n{Red}: green\n{Green}: green", result.Output.TrimEnd());
        Assert.Contains(Said(), l => l.StartsWith($"test {Green}", StringComparison.Ordinal) && l.Contains($"FullyQualifiedName!={_old[^1]}", StringComparison.Ordinal));
        Assert.Equal(["Red.E2E", "Green.E2E"], _every.Ran);
        Assert.Empty(_every.Short);
        Assert.Equal(("Green.E2E", _old.Length), Assert.Single(_every.LeftOut.Select(l => (l.Key, l.Value))));
    }

    static string[] Reds(int count)
    {
        return [.. Enumerable.Range(1, count).Select(i => $"Green.E2E.Old.Broken{i}")];
    }

    // The tests the cut left red on Green's record.
    string[] _old = ["Green.E2E.Old.Broken"];

    EveryRun _every = new();
    StoryTest[] _listed = [];

    async Task<ShellResult> Gate(string fails, params string[] suites)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var said = Path.Combine(_root, "said");
        Executable.Write(Path.Combine(bin, "dotnet"), $"#!/bin/sh\necho \"$* suite=${{SUITE-}} reached=${{HARNESS_SUITE_REACHED-}}\" >> '{said}'\ncase \"$1 $2\" in\n  {fails}\nesac\nexit 0\n");
        var repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        foreach (var suite in suites.Where(s => s != Gone))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(repo, suite))!);
            File.WriteAllText(Path.Combine(repo, suite), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        }
        File.WriteAllText(Path.Combine(repo, "S.slnx"), $"<Solution>\n  <Project Path=\"{Red}\" />\n  <Project Path=\"{Green}\" />\n</Solution>\n");
        var path = $"{bin}:{Environment.GetEnvironmentVariable("PATH")}";
        var browser = suites.Select(s => new GateSuite(
            new SuiteRecord { Worker = "w", Suite = s, Sha = "cafe1234", Red = s == Green ? _old : [] },
            new Dictionary<string, string> { ["PATH"] = path, ["SUITE"] = s })).ToList();
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx" }, 1);
        var asked = new GateSuites(null, browser, Whole: true) { Listed = _listed };
        _every = asked.Every;
        return await builder.Gate(repo, null, new Dictionary<string, string> { ["PATH"] = path }, TimeSpan.FromMinutes(1), TextWriter.Null, suites: asked);
    }

    List<string> Said()
    {
        return File.ReadAllLines(Path.Combine(_root, "said")).ToList();
    }
}
