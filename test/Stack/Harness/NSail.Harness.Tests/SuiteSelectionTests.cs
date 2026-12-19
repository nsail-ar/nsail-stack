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
