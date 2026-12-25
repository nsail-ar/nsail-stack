// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A PR's selected run past its unit tests: the integration projects and browser classes its change
// reaches — an app's tests for a kit the app composes — under one budget for the whole PR, and a
// verdict that names what it ran, the minutes, and what it left to the cut and why.
public class SelectedRunTests
{
    const int Pr = 4324;
    const string Sha = "78369e06aaaaaaaa";
    const string Main = "42055080bbbbbbbb";

    static readonly string[] Parts = ["src/Kits/*", "test/Kits/*", "src/Apps/*"];

    const string AccountingShared = "src/Kits/Accounting/NSail.Accounting.Shared/NSail.Accounting.Shared.csproj";
    const string AccountingTests = "test/Kits/Accounting/NSail.Accounting.WebApi.Tests/NSail.Accounting.WebApi.Tests.csproj";
    const string SalesWebApi = "src/Kits/Sales/NSail.Sales.WebApi/NSail.Sales.WebApi.csproj";
    const string SalesTests = "test/Kits/Sales/NSail.Sales.WebApi.Tests/NSail.Sales.WebApi.Tests.csproj";
    const string OpticalWeb = "src/Apps/Optical/NSail.Optical.Web/NSail.Optical.Web.csproj";
    const string OpticalTests = "test/Apps/Optical/NSail.Optical.Web.Tests/NSail.Optical.Web.Tests.csproj";
    const string TherapyWeb = "src/Apps/Therapy/NSail.Therapy.Web/NSail.Therapy.Web.csproj";
    const string TherapyTests = "test/Apps/Therapy/NSail.Therapy.Web.Tests/NSail.Therapy.Web.Tests.csproj";
    const string MarketWeb = "src/Apps/Market/NSail.Market.Web/NSail.Market.Web.csproj";
    const string MarketTests = "test/Apps/Market/NSail.Market.Web.Tests/NSail.Market.Web.Tests.csproj";
    const string BooksWeb = "src/Apps/Books/NSail.Books.Web/NSail.Books.Web.csproj";
    const string BooksTests = "test/Apps/Books/NSail.Books.Web.Tests/NSail.Books.Web.Tests.csproj";

    static readonly string[] Solution = [AccountingShared, AccountingTests, SalesWebApi, SalesTests, OpticalWeb, OpticalTests, TherapyWeb, TherapyTests, MarketWeb, MarketTests, BooksWeb, BooksTests];

    // Sales builds on Accounting as every kit builds on a foundation; three apps compose Accounting, a fourth does not.
    static readonly Dictionary<string, string[]> Refs = new()
    {
        [AccountingTests] = [AccountingShared],
        [SalesWebApi] = [AccountingShared],
        [SalesTests] = [SalesWebApi],
        [OpticalWeb] = [AccountingShared, SalesWebApi],
        [OpticalTests] = [OpticalWeb],
        [TherapyWeb] = [AccountingShared],
        [TherapyTests] = [TherapyWeb],
        [MarketWeb] = [AccountingShared],
        [MarketTests] = [MarketWeb],
        [BooksTests] = [BooksWeb],
    };

    // PR 6488's shape: a kit's home card changed, and the apps that compose the kit list the cards in
    // their integration tests, which sit in no part: they run, beside the kit's own; another kit built on
    // the changed one does not, nor an app that does not compose it.
    [Fact]
    public void AKitsChangeRunsTheIntegrationTestsOfEachAppThatComposesIt()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln", Parts = [.. Parts] }, 4);
        string[] changed = ["src/Kits/Accounting/NSail.Accounting.Shared/Dashboard.cs"];
        var affected = builder.Closure(changed, Solution, Solution.ToHashSet().Contains, p => Refs.GetValueOrDefault(p) ?? [])!;

        var reaches = builder.Reaching(affected, new HashSet<string> { AccountingShared });
        string[] integration = [AccountingTests, SalesTests, OpticalTests, TherapyTests, MarketTests];

        Assert.Equal([AccountingTests, OpticalTests, TherapyTests, MarketTests], integration.Where(reaches));
        Assert.DoesNotContain(BooksTests, affected);
    }

    // Without Parts, or a change no narrower than everything, whatever the change affects is reached.
    [Fact]
    public void WithoutPartsEveryAffectedProjectIsReached()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln" }, 4);

        var reaches = builder.Reaching([AccountingTests, SalesTests], null);

        Assert.True(reaches(SalesTests));
        Assert.False(reaches(BooksTests));
    }

    // One budget for the PR: what fits runs in its order, the rest is left past it, and what runs never
    // sums past the budget, browser classes and integration projects alike.
    [Fact]
    public void BrowserClassesAndIntegrationProjectsShareOneBudget()
    {
        SelectedPiece[] pieces =
        [
            new(OpticalTests, 240),
            new(TherapyTests, 300),
            new("test/Apps/Site/NSail.Site.E2E/NSail.Site.E2E.csproj", 420, 3),
            new(MarketTests, 60),
        ];

        var (fit, past) = SelectedRun.Within(pieces, 10 * 60);

        Assert.Equal([OpticalTests, TherapyTests, MarketTests], fit.Select(p => p.Name));
        Assert.Equal(["test/Apps/Site/NSail.Site.E2E/NSail.Site.E2E.csproj"], past.Select(p => p.Name));
        Assert.True(fit.Sum(p => p.Seconds) <= 10 * 60);
        Assert.Equal(pieces.Length, SelectedRun.Within(pieces, 0).Fit.Count);
    }

    // An integration project is planned at the seconds its last integration run took; one new to the
    // record at the record's average; with no time recorded, nothing can be planned.
    [Fact]
    public void AnIntegrationProjectIsPlannedAtTheMinutesItsLastRunTook()
    {
        var record = new SuiteRecord
        {
            Worker = "integration",
            Sha = "abc12345",
            Projects = SuiteRecords.Durations("""
                Passed!  - Failed:     0, Passed:    12, Skipped:     0, Total:    12, Duration: 3 m 2 s - NSail.Optical.Web.Tests.dll (net11.0)
                Failed!  - Failed:     1, Passed:    40, Skipped:     0, Total:    41, Duration: 58 s - NSail.Therapy.Web.Tests.dll (net11.0)
                Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 450 ms - NSail.Accounting.WebApi.Tests.dll (net11.0)
                """),
        };

        var pieces = SelectedRun.Integration([OpticalTests, TherapyTests, MarketTests], record)!;

        Assert.Equal(182, pieces[0].Seconds);
        Assert.Equal(58, pieces[1].Seconds);
        Assert.Equal((182 + 58 + 0.45) / 3, pieces[2].Seconds, 3);
        Assert.Null(SelectedRun.Integration([OpticalTests], record with { Projects = new Dictionary<string, double>() }));
        Assert.Null(SelectedRun.Integration([OpticalTests], null));
    }

    [Fact]
    public void TheVerdictNamesWhatRanItsMinutesAndWhatWasLeftAndWhy()
    {
        var run = new SelectedRun();
        run.Ran.Add((new SelectedPiece(OpticalTests, 182), TimeSpan.FromSeconds(150)));
        run.Ran.Add((new SelectedPiece("test/Apps/Site/NSail.Site.E2E/NSail.Site.E2E.csproj", 300, 2), TimeSpan.FromSeconds(270)));
        run.Left.Add((new SelectedPiece(TherapyTests, 900), LeftWhy.Budget));
        run.Left.Add((new SelectedPiece(MarketTests, 0), LeftWhy.NoRecord));
        run.Left.Add((new SelectedPiece("test/Apps/Shop/NSail.Shop.E2E/NSail.Shop.E2E.csproj", 0, 9), LeftWhy.Whole));

        var said = GateJob.Covered(run, new HarnessTexts(), 10);

        Assert.Equal("Selected run, 7.0 min: `NSail.Optical.Web.Tests` (2.5 min), `NSail.Site.E2E` 2 class(es) (4.5 min). "
            + "Left to the cut: `NSail.Therapy.Web.Tests` (past the PR's 10 min), `NSail.Market.Web.Tests` (no record of its last cut on this machine), "
            + "`NSail.Shop.E2E` 9 class(es) (the whole solution is affected).", said);
    }

    // A change that selects nothing adds nothing, and the verdict says so.
    [Fact]
    public void NothingSelectedIsSaidAsZeroMinutes()
    {
        Assert.Equal("Selected run: nothing was selected, 0 min.", GateJob.Covered(new SelectedRun(), new HarnessTexts(), 10));
    }

    [Fact]
    public async Task AGreenAndARedVerdictCarryWhatTheSelectedRunCovered()
    {
        var run = new SelectedRun();
        run.Ran.Add((new SelectedPiece(OpticalTests, 182), TimeSpan.FromSeconds(150)));
        var covered = GateJob.Covered(run, new HarnessTexts(), 10);

        var green = new GateOnceTests.OneThread();
        var (greenJob, greenLog) = GateOnceTests.Gate(green, "emma-i9");
        await greenJob.Judge(Pr, Sha, Main, "/w/slots/slot-1", new ShellResult(0, "Build succeeded.\n", TimedOut: false), greenLog, CancellationToken.None, covered: covered);
        Assert.Contains(covered, Assert.Single(green.Said).Body);
        Assert.Contains(Markers.Gate(true, Sha, Main), green.Said[0].Body);

        var red = new GateOnceTests.OneThread();
        var (redJob, redLog) = GateOnceTests.Gate(red, "emma-i9");
        await redJob.Judge(Pr, Sha, Main, "/w/slots/slot-1", new ShellResult(1, "  Failed NSail.Optical.Web.Tests.HomeSchedulingCardsTests.ListsTheCards [57 ms]\n", TimedOut: false), redLog, CancellationToken.None, covered: covered);
        var body = Assert.Single(red.Said).Body;
        Assert.Contains(covered, body);
        Assert.Contains("HomeSchedulingCardsTests.ListsTheCards", body);
    }
}
