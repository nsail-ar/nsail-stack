// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// Which classes of a browser suite a gate runs: those that opened a page of a project the change
// reaches, those whose own file it changed, all of them when it changed what every class uses; the
// release's reds stay out of the filter.
public class SuiteSelectionTests
{
    const string Suite = "test/App.E2E/App.E2E.csproj";

    static readonly SuiteRecord Record = new()
    {
        Worker = "release-app",
        Suite = Suite,
        Sha = "abc12345",
        Red = ["App.E2E.SalesTests.TotalsAddUp"],
        Classes = new Dictionary<string, SuiteClass>
        {
            ["App.E2E.SignInTests"] = new() { Seconds = 30, Projects = ["Iam.Web", "App.Web"] },
            ["App.E2E.SalesTests"] = new() { Seconds = 120, Projects = ["Sales.Web", "Directory.Web"] },
            ["App.E2E.ApiOnlyTests"] = new() { Seconds = 10, Projects = [] },
        },
    };

    static SuiteSelection? Select(string[] affected, string[] changed, Dictionary<string, string>? files = null)
    {
        var reached = affected.Select(p => Path.GetFileNameWithoutExtension(p)).ToHashSet();
        return SuiteRecords.Select(Record, reached.Contains, changed, f => files?.GetValueOrDefault(f));
    }

    [Fact]
    public void AClassRunsWhenItOpenedAPageOfAnAffectedProject()
    {
        var chosen = Select(["src/Sales/Sales.Web/Sales.Web.csproj", "src/App/App.Web/App.Web.csproj", Suite], []);

        Assert.NotNull(chosen);
        Assert.Equal(["App.E2E.SalesTests.", "App.E2E.SignInTests."], chosen.Terms);
        Assert.Equal(150, chosen.Seconds);
    }

    [Fact]
    public void NothingIsChosenWhenNoClassOpenedWhatTheChangeReaches()
    {
        Assert.Null(Select(["src/Books/Books.Web/Books.Web.csproj", Suite], []));
    }

    [Fact]
    public void AChangedClassFileRunsThatClassAndANewOneRunsByItsName()
    {
        var files = new Dictionary<string, string>
        {
            ["test/App.E2E/ApiOnlyTests.cs"] = "public class ApiOnlyTests { [Fact] public void X() { } }",
            ["test/App.E2E/RefundTests.cs"] = "public sealed class RefundTests { [Theory] public void Y() { } }",
        };

        var chosen = Select([Suite], ["test/App.E2E/ApiOnlyTests.cs", "test/App.E2E/RefundTests.cs"], files);

        Assert.NotNull(chosen);
        Assert.Equal([".RefundTests.", "App.E2E.ApiOnlyTests."], chosen.Terms);
    }

    [Fact]
    public void ADeletedClassFileOrAPageOfProseUnderTheSuiteChoosesNothing()
    {
        Assert.Null(Select([Suite], ["test/App.E2E/SalesTests.cs", "test/App.E2E/README.md"]));
    }

    [Fact]
    public void AProjectItsFilterLeftEmptyFailsNothingUnlessAnotherFailedOrTheClockCutIt()
    {
        const string empty = "No test matches the given testcase filter `x` in /w/A.Tests.dll\n";
        Assert.True(DotNetBuilder.NoneMatched(new ShellResult(1, "", TimedOut: false), empty + "Passed!  - Failed:     0, Passed:     3 - B.Tests.dll\n"));
        Assert.False(DotNetBuilder.NoneMatched(new ShellResult(1, "", TimedOut: false), empty + "  Failed B.Tests.Balances.Double [12 ms]\n"));
        Assert.False(DotNetBuilder.NoneMatched(new ShellResult(124, "", TimedOut: true), empty));
    }

    [Fact]
    public void AChangedFixtureReachesEveryClass()
    {
        var files = new Dictionary<string, string> { ["test/App.E2E/Fixtures/AppFixture.cs"] = "public class AppFixture { }" };

        var chosen = Select([Suite], ["test/App.E2E/Fixtures/AppFixture.cs"], files);

        Assert.NotNull(chosen);
        Assert.Equal(3, chosen.Terms.Count);
        Assert.Equal(160, chosen.Seconds);
    }

    static SuiteRecord Marked(params (string Name, SuiteClass Class)[] marked)
    {
        return Record with { Classes = Record.Classes.Concat(marked.Select(m => KeyValuePair.Create(m.Name, m.Class))).ToDictionary() };
    }

    [Fact]
    public void ASharedFileSaysItsReachBesideWhatElseWasChosen()
    {
        var chosen = SuiteRecords.Select(Marked(("App.E2E.DrawerTests", new() { Seconds = 90, Always = true })), _ => false, ["test/Shared/Ui/KnownReds.cs", "test/App.E2E/SalesTests.cs"], _ => "public class X { }", f => f == "test/Shared/Ui/KnownReds.cs");

        Assert.Equal("1 it always runs; SalesTests changed; KnownReds.cs changed, which every class may use", chosen!.Why);
    }

    static SuiteClass Walk(double seconds, params (string Project, int Pages)[] pages)
    {
        return new() { Seconds = seconds, Narrows = "pages", Projects = [.. pages.Select(p => p.Project)], Pages = [.. pages.SelectMany(p => Enumerable.Range(0, p.Pages).Select(i => new SuitePage($"/{p.Project}/{i}", p.Project)))] };
    }

    [Fact]
    public void AnAlwaysRunClassIsChosenWhateverTheChangeReaches()
    {
        var chosen = SuiteRecords.Select(Marked(("App.E2E.DrawerTests", new() { Seconds = 90, Always = true })), _ => false, [], _ => null);

        var piece = Assert.Single(chosen!.Classes);
        Assert.Equal(("App.E2E.DrawerTests.", PieceRank.Always, 90d), (piece.Class, piece.Rank, piece.Seconds));
    }

    // The story's own tests: a class the record names, one newer than the record by its name alone at
    // the record's average, and none of another suite's folder; they are spent right after what always runs.
    [Fact]
    public void WhatTheStorysAnalysisListedIsChosenWhateverTheChangeReaches()
    {
        StoryTest[] listed = [new("test/App.E2E", "ApiOnlyTests"), new("test/App.E2E", "RefundTests"), new("test/Other.E2E", "SalesTests")];

        var chosen = SuiteRecords.Select(Marked(("App.E2E.DrawerTests", new() { Seconds = 90, Always = true })), p => p == "Sales.Web", [], _ => null, listed: listed);

        Assert.Equal("1 it always runs; 2 the story's analysis listed; 1 opening a page of a project the change reaches", chosen!.Why);
        Assert.Equal([(".RefundTests.", PieceRank.Listed, 62.5), ("App.E2E.ApiOnlyTests.", PieceRank.Listed, 10d), ("App.E2E.DrawerTests.", PieceRank.Always, 90d), ("App.E2E.SalesTests.", PieceRank.Reached, 120d)],
            chosen.Classes.Select(c => (c.Class!, c.Rank, c.Seconds)));
        Assert.Equal(["App.E2E.DrawerTests.", "App.E2E.ApiOnlyTests.", ".RefundTests.", "App.E2E.SalesTests."], SelectedRun.Ordered(chosen.Classes).Select(c => c.Class));
    }

    // At the rank of what the change reaches: a change to the whole solution leaves them to the cut with the rest.
    [Fact]
    public void AListedSuiteWithNoClassNamedIsEveryClassOfIt()
    {
        StoryTest[] listed = [new("test/App.E2E")];

        var chosen = SuiteRecords.Select(Record, _ => false, [], _ => null, listed: listed);

        Assert.Equal(3, chosen!.Terms.Count);
        Assert.All(chosen.Classes, c => Assert.Equal(PieceRank.Reached, c.Rank));
        Assert.Equal("the suite the story's analysis listed whole", chosen.Why);
        Assert.Empty(SuiteRecords.Whole(Record, listed).Runs);
        Assert.Null(SuiteRecords.Select(Record, _ => false, [], _ => null, listed: [new StoryTest("test/Other.E2E")]));
    }

    // A suite listed whole does not spend the budget before the change's own classes: the class of another
    // suite whose file changed goes first, and the listed suite's classes take what is left.
    [Fact]
    public void AChangedClassOfAnotherSuiteGoesBeforeTheClassesOfASuiteListedWhole()
    {
        var other = Record with { Suite = "test/Other.E2E/Other.E2E.csproj", Classes = new Dictionary<string, SuiteClass> { ["Other.E2E.CartTests"] = new() { Seconds = 400 } } };
        StoryTest[] listed = [new("test/App.E2E")];

        var whole = SuiteRecords.Asked(Record, listed);
        var changed = SuiteRecords.Select(other, _ => false, ["test/Other.E2E/CartTests.cs"], _ => "public class CartTests { }", listed: listed);
        var (fit, past) = SelectedRun.Within(SelectedRun.Ordered([.. whole!.Classes, .. changed!.Classes]), 450);

        Assert.Equal(["Other.E2E.CartTests.", "App.E2E.ApiOnlyTests.", "App.E2E.SignInTests."], fit.Select(p => p.Class));
        Assert.Equal(["App.E2E.SalesTests."], past.Select(p => p.Class));
    }

    // A suite the change does not affect runs the listed classes alone, not even what it always runs; a
    // change to the whole solution runs them beside what always runs, and leaves the rest.
    [Fact]
    public void AListedClassRunsAloneInASuiteNotAffectedAndBesideWhatAlwaysRunsInAWholeChange()
    {
        var record = Marked(("App.E2E.DrawerTests", new() { Seconds = 90, Always = true }));
        StoryTest[] listed = [new("test/App.E2E", "SalesTests")];

        var alone = SuiteRecords.Asked(record, listed);
        var (runs, others) = SuiteRecords.Whole(record, listed);

        Assert.Equal(("App.E2E.SalesTests.", PieceRank.Listed), (Assert.Single(alone!.Classes).Class, alone.Classes[0].Rank));
        Assert.Equal(["App.E2E.DrawerTests.", "App.E2E.SalesTests."], runs.Select(p => p.Class));
        Assert.Equal(["App.E2E.ApiOnlyTests.", "App.E2E.SignInTests."], others.Select(p => p.Class));
    }

    [Fact]
    public void AFileTheSuiteLinksReachesEveryClassAndAChangedClassStillGoesBeforeThem()
    {
        var chosen = SuiteRecords.Select(Record, _ => false, ["test/Shared/Ui/KnownReds.cs", "test/App.E2E/SalesTests.cs"], _ => "public class X { }", f => f == "test/Shared/Ui/KnownReds.cs");

        Assert.Equal(3, chosen!.Terms.Count);
        Assert.Equal("App.E2E.SalesTests.", Assert.Single(chosen.Classes, c => c.Rank == PieceRank.Changed).Class);
        Assert.Null(SuiteRecords.Select(Record, _ => false, ["test/Shared/Ui/KnownReds.cs"], _ => "public class X { }"));
    }

    [Fact]
    public void AWalkIsPlannedAtTheShareOfItsPagesReachedAndGoesOverTheirProjects()
    {
        var record = Marked(("App.E2E.WalkTests", Walk(300, ("NSail.Accounting.Uruguay.Shared", 4), ("NSail.Accounting.Shared", 8), ("NSail.Sales.Shared", 48))));

        var chosen = SuiteRecords.Select(record, p => p.StartsWith("NSail.Accounting", StringComparison.Ordinal), [], _ => null);

        Assert.Equal(60, Assert.Single(chosen!.Classes).Seconds);
        Assert.Equal("NSail.Accounting.Shared;NSail.Accounting.Uruguay.Shared", chosen.Reached);
        Assert.Null(SuiteRecords.Select(record, _ => false, [], _ => null));
    }

    // With no page of it reached, a walk whose own code changed would walk nothing: it walks them all.
    [Fact]
    public void AWalkWithNoPageReachedWalksWhole()
    {
        var chosen = SuiteRecords.Select(Marked(("App.E2E.WalkTests", Walk(300, ("Sales.Shared", 60)))), _ => false, ["test/App.E2E/WalkTests.cs"], _ => "class WalkTests { [Fact] }");

        Assert.Equal(300, chosen!.Seconds);
        Assert.Null(chosen.Reached);
    }

    [Fact]
    public void AKitNewToTheProductAddsItsPagesToTheWalk()
    {
        var record = Marked(("App.E2E.WalkTests", Walk(300, ("Sales.Shared", 60))));

        var chosen = SuiteRecords.Select(record, p => p == "Uruguay.Shared", [], _ => null, holding: new Dictionary<string, int> { ["Uruguay.Shared"] = 6 }, composed: p => p == "Uruguay.Shared");

        Assert.Equal(("App.E2E.WalkTests.", 30d), (Assert.Single(chosen!.Classes).Class, chosen.Seconds));
        Assert.Equal("Uruguay.Shared", chosen.Reached);
    }

    [Theory]
    [InlineData("""[{ "page": "/a", "project": "A.Shared" }, { "path": "/b", "project": "B.Shared" }, { "page": "/c" }]""")]
    [InlineData("""{ "/a": "A.Shared", "/b": { "project": "B.Shared" }, "/c": null }""")]
    public void TheMarksAndThePagesOfAMapAreReadAndKept(string pages)
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var file = Path.Combine(root, "map.json");
            File.WriteAllText(file, $$"""{ "classes": { "W": { "seconds": 3, "projects": [], "narrows": "pages", "always": true, "pages": {{pages}} } } }""");
            SuiteRecords.Save(root, "org/repo", Record with { Classes = SuiteRecords.ReadMap(file) });

            var read = Assert.Single(SuiteRecords.Load(root, "org/repo")).Classes["W"];

            Assert.True(read.Always);
            Assert.True(read.NarrowsByPage);
            Assert.Equal([new SuitePage("/a", "A.Shared"), new SuitePage("/b", "B.Shared")], read.Pages);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // The clock of a pin's gate holds what its suites took and the cut of a test that hangs in the last one.
    [Fact]
    public void APinsClockHoldsItsSuitesAndOneHangCut()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var options = new HarnessOptions { WorkRoot = root, Workers = { [Record.Worker] = new WorkerOptions { Type = "Release", Product = "App" } } };
            Assert.Equal(TimeSpan.Zero, GateJob.SuitesTime(options, "org/repo"));
            SuiteRecords.Save(root, "org/repo", Record);

            Assert.Equal(TimeSpan.FromSeconds(160) + TimeSpan.FromMinutes(10), GateJob.SuitesTime(options, "org/repo"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A project's part is the folder a pattern matches above it, segment for segment: a kit's test
    // project and its sources share the kit's name.
    [Fact]
    public void APartIsTheFolderAPatternMatchesAboveTheProject()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln", Parts = ["src/Kits/*", "test/Kits/*", "src/Apps/*"] }, 4);

        Assert.Equal("Sales", builder.PartOf("src/Kits/Sales/Sales.Shared/Sales.Shared.csproj"));
        Assert.Equal("Sales", builder.PartOf("test/Kits/Sales/Sales.WebApi.Tests/Sales.WebApi.Tests.csproj"));
        Assert.Equal("Shop", builder.PartOf("src/Apps/Shop/Shop.Web/Shop.Web.csproj"));
        Assert.Null(builder.PartOf("src/Stack/Data/Data.csproj"));
        Assert.Null(builder.PartOf("src/Kits/Kits.csproj"));
    }

    [Fact]
    public void TheFilterNarrowsToTheClassesAndLeavesTheReleasesRedsOut()
    {
        Assert.Equal(
            "(FullyQualifiedName~App.E2E.SalesTests.|FullyQualifiedName~.RefundTests.)&FullyQualifiedName!=App.E2E.SalesTests.TotalsAddUp",
            SuiteRecords.Filter(["App.E2E.SalesTests.", ".RefundTests."], Record.Red));
        Assert.Equal("(FullyQualifiedName!~.E2E.)&FullyQualifiedName!=Kit.Tests.A", SuiteRecords.Filter([], ["Kit.Tests.A", "Kit.Tests.B(x: \"a b\")"], "FullyQualifiedName!~.E2E."));
        Assert.Equal("", SuiteRecords.Filter([], []));
    }

    [Fact]
    public void AReleasesRedsAreItsFailedTestsByNameWithoutTheirArguments()
    {
        Assert.Equal(
            ["Kit.Tests.A", "Kit.Tests.B"],
            SuiteRecords.Reds(["Failed Kit.Tests.B(x: 1)", "Failed Kit.Tests.A", "Failed Kit.Tests.B(x: 2)", "src/Kit/A.cs(3,1): error CS0103: nope"]));
    }

    [Fact]
    public void ARecordIsKeptPerWorkerAndReadBack()
    {
        var root = Path.Combine(Path.GetTempPath(), "suite-records-" + Guid.NewGuid().ToString("N"));
        try
        {
            SuiteRecords.Save(root, "acme/app", Record);
            SuiteRecords.Save(root, "acme/app", Record with { Sha = "def67890" });

            var read = Assert.Single(SuiteRecords.Load(root, "acme/app"));
            Assert.Equal("def67890", read.Sha);
            Assert.Equal(120, read.Classes["App.E2E.SalesTests"].Seconds);
            Assert.Equal(["Sales.Web", "Directory.Web"], read.Classes["App.E2E.SalesTests"].Projects);
            Assert.Empty(SuiteRecords.Load(root, "acme/other"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TheMapASuiteWritesIsReadForItsClasses()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """
                { "classes": { "App.E2E.SignInTests": { "seconds": 12.5, "projects": ["Iam.Web"], "unresolved": ["/x"] } },
                  "unattributed": { "seconds": 0, "projects": [], "unresolved": [] } }
                """);

            var classes = SuiteRecords.ReadMap(file);

            Assert.Equal(12.5, classes["App.E2E.SignInTests"].Seconds);
            Assert.Equal(["Iam.Web"], classes["App.E2E.SignInTests"].Projects);
            Assert.False(classes["App.E2E.SignInTests"].Always);
            Assert.False(classes["App.E2E.SignInTests"].NarrowsByPage);
            Assert.Empty(classes["App.E2E.SignInTests"].Pages);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ARecordThatDoesNotReadIsNoRecord()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var folder = SuiteRecords.Folder(root, "org/repo");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "old.json"), "{ \"shape\": [");
            Assert.Empty(SuiteRecords.Load(root, "org/repo"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
