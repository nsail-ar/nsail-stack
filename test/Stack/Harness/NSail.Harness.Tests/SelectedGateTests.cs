// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A PR's gate over a repository in git, its dotnet a script that writes each line it was given: what
// it selects of a browser suite whose map marks a walk (one row per page) and a class that always runs.
public sealed class SelectedGateTests : IDisposable
{
    const string Suite = "test/Apps/Optical/Optical.E2E/Optical.E2E.csproj";
    const string App = "src/Apps/Optical/Optical.Web/Optical.Web.csproj";
    const string Sales = "src/Kits/Sales/Sales.Shared/Sales.Shared.csproj";
    const string Accounting = "src/Kits/Accounting/Accounting.Shared/Accounting.Shared.csproj";
    const string Uruguay = "src/Kits/Accounting/Accounting.Uruguay.Shared/Accounting.Uruguay.Shared.csproj";
    const string Shared = "test/Shared/Ui/KnownReds.cs";

    readonly string _root = Directory.CreateTempSubdirectory().FullName;

    string Repo => Path.Combine(_root, "repo");

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    // nsail#6534's shape: a kit's country, in the tree before, is composed into the product, and no class
    // of its suite ever opened a page of it.
    [FactOn("unix")]
    public async Task AKitNewlyComposedIsWalkedInThatProductsSuite()
    {
        var selected = await Gate(() => Write(App, Project(Sales, Uruguay)));

        Assert.Contains("reached=Accounting.Uruguay.Shared", Tested());
        Assert.Contains("Optical.E2E.WalkTests.", Tested());
        Assert.Contains("Optical.E2E.DrawerTests.", Tested());
        Assert.DoesNotContain("SalesTests", Tested());
        Assert.True(selected.Ran.Sum(r => r.Piece.Seconds) <= 600);
    }

    // nsail#6545's shape: a page new to a kit the product already had, beside a shared file the suite links.
    [FactOn("unix")]
    public async Task APageNewToAKitIsWalkedWithASharedFileChanged()
    {
        var selected = await Gate(() =>
        {
            Write("src/Kits/Sales/Sales.Shared/Quotes/CreateQuotePage.razor", "@page \"/sales/quotes/new\"\n");
            Write(Shared, "class KnownReds { int two; }");
        });

        Assert.Contains("reached=Sales.Shared", Tested());
        Assert.Contains("Optical.E2E.WalkTests.", Tested());
        Assert.Contains("Optical.E2E.DrawerTests.", Tested());
        Assert.Contains("Optical.E2E.SalesTests.", Tested());
        Assert.Contains("FullyQualifiedName!=Optical.E2E.WalkTests.Old", Tested());
        Assert.True(selected.Ran.Sum(r => r.Piece.Seconds) <= 600);
        Assert.Equal(["SlowTests"], selected.Left.Where(l => l.Why == LeftWhy.Budget).Select(l => l.Piece.Short));
    }

    [FactOn("unix")]
    public async Task AWholeSolutionChangeRunsWhatAlwaysRunsAndNamesTheRest()
    {
        var selected = await Gate(() => Write("Directory.Build.props", "<Project><PropertyGroup /></Project>"));

        Assert.Contains("(FullyQualifiedName~Optical.E2E.DrawerTests.)&", Tested());
        Assert.EndsWith("reached=", Tested());
        Assert.Equal(["SalesTests", "SlowTests", "WalkTests"], selected.Left.Where(l => l.Why == LeftWhy.Whole).Select(l => l.Piece.Short));
    }

    // 14 minutes left hold the hang cut and four minutes of classes: the drawer and the sales class.
    [FactOn("unix")]
    public async Task AClassThatWouldLeaveNoTimeToCutAHungTestIsLeftToTheCut()
    {
        var selected = await Gate(() => Write("src/Kits/Sales/Sales.Shared/Quotes/CreateQuotePage.razor", "@page \"/sales/quotes/new\"\n"), clock: 14);

        Assert.Contains("--blame-hang-timeout 10m ", Tested());
        Assert.Contains("Optical.E2E.DrawerTests.", Tested());
        Assert.Contains("Optical.E2E.SalesTests.", Tested());
        Assert.DoesNotContain("WalkTests.|", Tested());
        Assert.Equal([("WalkTests", LeftWhy.Clock)], selected.Left.Select(l => (l.Piece.Short!, l.Why)));
    }

    [FactOn("unix")]
    public async Task WithNoTimeToCutAHungTestNoClassStarts()
    {
        var selected = await Gate(() => Write(App, Project(Sales, Uruguay)), clock: 10);

        Assert.DoesNotContain(Said(), l => l.StartsWith($"test {Suite}", StringComparison.Ordinal));
        Assert.Empty(selected.Ran);
        Assert.All(selected.Left, l => Assert.Equal(LeftWhy.Clock, l.Why));
        Assert.Contains(selected.Left, l => l.Piece.Short == "DrawerTests");
    }

    [FactOn("unix")]
    public async Task WithNoMinutesNoBrowserClassRuns()
    {
        var selected = await Gate(() => Write(App, Project(Sales, Uruguay)), minutes: 0);

        Assert.DoesNotContain(Said(), l => l.StartsWith($"test {Suite}", StringComparison.Ordinal));
        Assert.Empty(selected.Ran);
        Assert.Empty(selected.Left);
    }

    // The suite builds on nothing an accounting change reaches: the listed class is built and run all the
    // same, alone, not even beside the class the suite always runs.
    [FactOn("unix")]
    public async Task AClassTheStorysAnalysisListedRunsInASuiteTheChangeDoesNotReach()
    {
        var selected = await Gate(() => Write("src/Kits/Accounting/Accounting.Shared/Ledger.cs", "class Ledger { }"), listed: [new StoryTest("test/Apps/Optical/Optical.E2E", "SalesTests")]);

        Assert.Contains($"\"{Suite}\"", File.ReadAllText(Path.Combine(Repo, "affected.slnf")));
        Assert.Contains("(FullyQualifiedName~Optical.E2E.SalesTests.)&", Tested());
        Assert.Equal(120, Assert.Single(selected.Ran).Piece.Seconds);
        Assert.Empty(selected.Left);
    }

    [FactOn("unix")]
    public async Task WithNothingListedASuiteTheChangeDoesNotReachIsNeitherBuiltNorRun()
    {
        var selected = await Gate(() => Write("src/Kits/Accounting/Accounting.Shared/Ledger.cs", "class Ledger { }"));

        Assert.DoesNotContain(Suite, File.ReadAllText(Path.Combine(Repo, "affected.slnf")));
        Assert.DoesNotContain(Said(), l => l.StartsWith($"test {Suite}", StringComparison.Ordinal));
        Assert.Empty(selected.Ran);
        Assert.Empty(selected.Left);
    }

    // The shape of APageNewToAKitIsWalkedWithASharedFileChanged, where the slow class is the one left past
    // the budget: listed, it goes right after what always runs, and the reached ones are left instead.
    [FactOn("unix")]
    public async Task AListedClassIsSpentBeforeTheChangedAndReachedOnes()
    {
        var selected = await Gate(() =>
        {
            Write("src/Kits/Sales/Sales.Shared/Quotes/CreateQuotePage.razor", "@page \"/sales/quotes/new\"\n");
            Write(Shared, "class KnownReds { int two; }");
        }, listed: [new StoryTest("test/Apps/Optical/Optical.E2E", "SlowTests")]);

        Assert.Contains("Optical.E2E.DrawerTests.", Tested());
        Assert.Contains("Optical.E2E.SlowTests.", Tested());
        Assert.DoesNotContain("Optical.E2E.SalesTests.", Tested());
        Assert.Equal([("SalesTests", LeftWhy.Budget), ("WalkTests", LeftWhy.Budget)], selected.Left.Select(l => (l.Piece.Short!, l.Why)));
    }

    [FactOn("unix")]
    public async Task AWholeSolutionChangeRunsTheListedClassBesideWhatAlwaysRuns()
    {
        var selected = await Gate(() => Write("Directory.Build.props", "<Project><PropertyGroup /></Project>"), listed: [new StoryTest("test/Apps/Optical/Optical.E2E", "SalesTests")]);

        Assert.Contains("(FullyQualifiedName~Optical.E2E.DrawerTests.|FullyQualifiedName~Optical.E2E.SalesTests.)&", Tested());
        Assert.Equal(["SlowTests", "WalkTests"], selected.Left.Where(l => l.Why == LeftWhy.Whole).Select(l => l.Piece.Short));
    }

    async Task<SelectedRun> Gate(Action change, int minutes = 10, int clock = 45, StoryTest[]? listed = null)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        Executable.Write(Path.Combine(bin, "dotnet"), $"#!/bin/sh\necho \"$* reached=${{HARNESS_SUITE_REACHED-}}\" >> '{Path.Combine(_root, "said")}'\nexit 0\n");
        Write("S.slnx", $"<Solution>\n{string.Concat(new[] { Suite, App, Sales, Accounting, Uruguay }.Select(p => $"  <Project Path=\"{p}\" />\n"))}</Solution>\n");
        Write(Suite, $"<Project><ItemGroup><ProjectReference Include=\"../../../../{App}\" /><Compile Include=\"..\\..\\..\\Shared\\Ui\\KnownReds.cs\" /></ItemGroup></Project>");
        Write(App, Project(Sales));
        Write(Sales, Project());
        Write(Accounting, Project());
        Write(Uruguay, Project(Accounting));
        Write("src/Kits/Accounting/Accounting.Uruguay.Shared/DgiSettingsPage.razor", "@page \"/accounting/settings/dgi\"\n");
        Write(Shared, "class KnownReds { }");
        await Shell.Git(Repo, "init", "-q", "-b", "main");
        var at = await Commit("base");
        change();
        await Commit("change");

        var env = new Dictionary<string, string> { ["PATH"] = $"{bin}:{Environment.GetEnvironmentVariable("PATH")}" };
        var pages = Enumerable.Range(0, 60).Select(i => new SuitePage($"/p/{i}", i < 12 ? "Sales.Shared" : "Iam.Shared")).ToList();
        var record = new SuiteRecord
        {
            Worker = "w",
            Suite = Suite,
            Sha = "cafe1234",
            Red = ["Optical.E2E.WalkTests.Old"],
            Classes = new Dictionary<string, SuiteClass>
            {
                ["Optical.E2E.WalkTests"] = new() { Seconds = 900, Narrows = "pages", Projects = ["Sales.Shared", "Iam.Shared"], Pages = pages },
                ["Optical.E2E.DrawerTests"] = new() { Seconds = 90, Always = true },
                ["Optical.E2E.SalesTests"] = new() { Seconds = 120, Projects = ["Sales.Shared"] },
                ["Optical.E2E.SlowTests"] = new() { Seconds = 500, Projects = ["Iam.Shared"] },
            },
        };
        var suites = new GateSuites(null, [new GateSuite(record, env)]) { Listed = listed ?? [] };
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.slnx", Roots = ["src", "test"], Parts = ["src/Kits/*", "test/Kits/*", "src/Apps/*"], GateMinutes = minutes }, 1);
        var result = await builder.Gate(Repo, at, env, TimeSpan.FromMinutes(clock), TextWriter.Null, suites: suites);
        Assert.Equal(0, result.ExitCode);
        return suites.Selected;
    }

    async Task<string> Commit(string message)
    {
        await Shell.Git(Repo, "add", ".");
        await Shell.Git(Repo, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
        return (await Shell.Git(Repo, "rev-parse", "HEAD")).Trim();
    }

    // Every project here sits four folders down.
    static string Project(params string[] references)
    {
        return $"<Project><ItemGroup>{string.Concat(references.Select(r => $"<ProjectReference Include=\"../../../../{r}\" />"))}</ItemGroup></Project>";
    }

    void Write(string path, string text)
    {
        var full = Path.Combine(Repo, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    // The one line that ran the suite's tests.
    string Tested()
    {
        return Assert.Single(Said(), l => l.StartsWith($"test {Suite}", StringComparison.Ordinal));
    }

    string[] Said()
    {
        return File.ReadAllLines(Path.Combine(_root, "said"));
    }
}
