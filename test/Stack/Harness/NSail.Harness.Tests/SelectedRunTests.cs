// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Workers;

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

    // The budget is spent class by class: what always runs, then what changed, then the cheapest, and what
    // is left is named.
    [Fact]
    public void ASuitesClassesSplitAcrossTheBudgetInOrderAndTheVerdictNamesTheLeft()
    {
        const string site = "test/Apps/Site/NSail.Site.E2E/NSail.Site.E2E.csproj";
        SelectedPiece[] pieces =
        [
            new(site, 400, 1, PieceRank.Reached, "Site.E2E.SlowTests."),
            new(site, 200, 1, PieceRank.Reached, "Site.E2E.CartTests."),
            new(site, 60, 1, PieceRank.Changed, "Site.E2E.MenuTests."),
            new(OpticalTests, 40),
            new(site, 90, 1, PieceRank.Always, "Site.E2E.DrawerTests."),
        ];

        var (fit, past) = SelectedRun.Within(SelectedRun.Ordered(pieces), 600);

        Assert.Equal([90d, 60d, 40d, 200d], fit.Select(p => p.Seconds));
        Assert.Equal([90d, 400d, 60d, 40d], SelectedRun.Within(SelectedRun.Ordered(pieces.Select(p => p.Seconds == 400 ? p with { Rank = PieceRank.Listed } : p)), 600).Fit.Select(p => p.Seconds));
        Assert.Equal("SlowTests", Assert.Single(past).Short);
        var run = new SelectedRun();
        run.Left.AddRange(past.Append(pieces[1]).Select(p => (p, LeftWhy.Budget)));
        Assert.Contains("`NSail.Site.E2E` 2 class(es): `SlowTests`, `CartTests` (past the PR's 10 min, ~10.0 min)", GateJob.Covered(run, new HarnessTexts(), 10));
    }

    [Fact]
    public void AVerdictNamesTwoHundredLeftClassesAndCountsTheRest()
    {
        var run = new SelectedRun();
        run.Left.AddRange(Enumerable.Range(0, 203).Select(i => (new SelectedPiece("S.csproj", 1, 1, PieceRank.Reached, $"S.C{i}."), LeftWhy.Whole)));

        var said = GateJob.Covered(run, new HarnessTexts(), 10);

        Assert.Contains("`S` 203 class(es): `C0`, ", said);
        Assert.Contains("`C199` and 3 more (", said);
        Assert.DoesNotContain("`C200`", said);
    }

    [Fact]
    public void WhatAlwaysRunsRunsPastTheBudgetAndThenNothingElseFits()
    {
        SelectedPiece[] pieces = [new("S", 1, 1, PieceRank.Reached, "S.A."), new("S", 700, 1, PieceRank.Always, "S.B.")];

        var (fit, past) = SelectedRun.Within(SelectedRun.Ordered(pieces), 600);

        Assert.Equal("S.B.", Assert.Single(fit).Class);
        Assert.Equal("S.A.", Assert.Single(past).Class);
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
        run.LeftByMachine(new SelectedPiece(BooksTests, 0), "localhost:5434 does not answer");
        run.LeftByMachine(new SelectedPiece("test/Apps/Books/NSail.Books.E2E/NSail.Books.E2E.csproj", 40, 1), "the browser does not launch here: Executable doesn't exist");

        var said = GateJob.Covered(run, new HarnessTexts(), 10);

        Assert.Equal("Selected run, 7.0 min: `NSail.Optical.Web.Tests` (2.5 min), `NSail.Site.E2E` 2 class(es) (4.5 min). "
            + "Left to the cut: `NSail.Therapy.Web.Tests` (past the PR's 10 min, ~15.0 min), `NSail.Market.Web.Tests` (no record), "
            + "`NSail.Shop.E2E` 9 class(es) (the whole solution is affected), "
            + "`NSail.Books.Web.Tests` (this machine cannot run it: localhost:5434 does not answer), "
            + "`NSail.Books.E2E` 1 class(es) (this machine cannot run it: the browser does not launch here: Executable doesn't exist, ~0.7 min).", said);
    }

    // What was left says how much it was: the minutes the record gives the pieces of each group together,
    // and none for a piece no record times; a configured reason keeps its words.
    [Fact]
    public void WhatWasLeftSaysTheMinutesItsRecordGivesItAndNoneWithNoRecord()
    {
        const string site = "test/Apps/Site/NSail.Site.E2E/NSail.Site.E2E.csproj";
        var run = new SelectedRun();
        run.Left.Add((new SelectedPiece(site, 540, 1, PieceRank.Reached, "Site.E2E.SlowTests."), LeftWhy.Budget));
        run.Left.Add((new SelectedPiece(site, 300, 1, PieceRank.Reached, "Site.E2E.CartTests."), LeftWhy.Budget));
        run.Left.Add((new SelectedPiece(site, 90, 1, PieceRank.Reached, "Site.E2E.MenuTests."), LeftWhy.Clock));
        run.Left.Add((new SelectedPiece(MarketTests, 0), LeftWhy.NoRecord));

        Assert.Equal("Selected run: nothing ran, 0 min. Left to the cut: `NSail.Site.E2E` 2 class(es): `SlowTests`, `CartTests` (past the PR's 10 min, ~14.0 min), "
            + "`NSail.Site.E2E` 1 class(es): `MenuTests` (past the gate's clock, ~1.5 min), `NSail.Market.Web.Tests` (no record).", GateJob.Covered(run, new HarnessTexts(), 10));
        Assert.Contains("(over budget; about 14.0 minutes)", GateJob.Covered(run, new HarnessTexts { GateLeftBudget = "over budget", GateLeftMinutes = "{why}; about {minutes} minutes" }, 10));
    }

    // A change that selects nothing adds nothing, and the verdict says so.
    [Fact]
    public void NothingSelectedIsSaidAsZeroMinutes()
    {
        Assert.Equal("Selected run: nothing was selected, 0 min.", GateJob.Covered(new SelectedRun(), new HarnessTexts(), 10));
    }

    // A selection all left to the cut ran nothing; it does not say nothing was selected.
    [Fact]
    public void ASelectionAllLeftToTheCutSaysNothingRan()
    {
        var run = new SelectedRun();
        run.Left.Add((new SelectedPiece(OpticalTests, 0), LeftWhy.NoRecord));

        Assert.Equal("Selected run: nothing ran, 0 min. Left to the cut: `NSail.Optical.Web.Tests` (no record).", GateJob.Covered(run, new HarnessTexts(), 10));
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

    // The green said before the selected run owes that run's word: pending until said, green or red once
    // said, and a lapse takes it with the green.
    [Fact]
    public void ASelectedRunIsPendingUntilItSaysAndALapseTakesIt()
    {
        var until = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        string[] owed = [$"{Markers.Gate(true, Sha, Main)}\n{Markers.SelectedOwed(Sha, until)}"];

        Assert.Equal((CiState.Pending, until), Markers.SelectedAt(owed, Sha));
        Assert.Equal(CiState.Green, Markers.SelectedAt([.. owed, Markers.Selected(true, Sha)], Sha)?.State);
        Assert.Null(Markers.SelectedAt([.. owed, Markers.GateLapsed(Sha, Main)], Sha));
        Assert.Null(Markers.SelectedAt([Markers.Gate(true, Sha, Main)], Sha));
        Assert.Null(Markers.SelectedAt(owed, Main));
        Assert.Equal(CiState.Green, Markers.GateAt(owed, Sha));
    }

    // A green head's read starts while its selected run goes on; a clean read of it waits for that run.
    [Fact]
    public void AGreenHeadIsReadWhileItsSelectedRunGoesOnAndItsCleanReadWaitsForIt()
    {
        var board = new Fixture().Build();
        var options = new PlannerOptions(Gate: true);

        Assert.Equal("unread", WorkerPlanner.StateOf(new StoryPr(4237, Pr, Sha, CiState.Green, "acme/app", null, CiState.Green, Selecting: true), board, options));
        Assert.Equal("pending", WorkerPlanner.StateOf(new StoryPr(4237, Pr, Sha, CiState.Green, "acme/app", "approved", CiState.Green, Approved: true, Selecting: true), board, options));
        Assert.Equal("approved", WorkerPlanner.StateOf(new StoryPr(4237, Pr, Sha, CiState.Green, "acme/app", "approved", CiState.Green, Approved: true), board, options));
    }

    [Fact]
    public async Task ASelectedRunsGreenIsSaidBesideTheGreenItWasOwedBy()
    {
        var repo = new GateOnceTests.OneThread();
        await repo.Comment(Pr, $"{Markers.Gate(true, Sha, Main)}\n{Markers.SelectedOwed(Sha, DateTimeOffset.UtcNow.AddMinutes(30))}");
        var (job, log) = GateOnceTests.Gate(repo, "emma-i9");

        var outcome = await job.SelectedVerdict(Pr, Sha, Main, "/w/slots/slot-1", new ShellResult(0, "Passed!\n", TimedOut: false), "Selected run, 2.5 min: `NSail.Optical.Web.Tests` (2.5 min).", log, CancellationToken.None);

        Assert.False(outcome.Failed);
        var bodies = repo.Said.Select(s => s.Body).ToList();
        Assert.Contains("NSail.Optical.Web.Tests", bodies[^1]);
        Assert.Contains($"Gated by emma-i9, Harness {HarnessVersion.Current}.", bodies[^1]);
        Assert.Contains(Markers.GateBy(Sha, "emma-i9", HarnessVersion.Current!), bodies[^1]);
        Assert.Equal(CiState.Green, Markers.SelectedAt(bodies, Sha)?.State);
        Assert.Equal(CiState.Green, Markers.GateAt(bodies, Sha));
    }

    // A red in the selected run takes the head's green back, whatever the read said: the head is red, and
    // its round's work order names each failed test and its message.
    [Fact]
    public async Task ASelectedRunsRedTakesTheGreenBackAndNamesEachFailedTestAndItsMessage()
    {
        var repo = new GateOnceTests.OneThread();
        await repo.Comment(Pr, $"{Markers.Gate(true, Sha, Main)}\n{Markers.SelectedOwed(Sha, DateTimeOffset.UtcNow.AddMinutes(30))}");
        await repo.Comment(Pr, $"clean\n\n<!-- harness:review:approved:{Sha} -->");
        var (job, log) = GateOnceTests.Gate(repo, "emma-i9");
        const string output = "  Failed NSail.Optical.Web.Tests.HomeSchedulingCardsTests.ListsTheCards [3 s]\n  Error Message:\n   Assert.Equal() Failure: the Accounting card is not listed\n  Stack Trace:\n     at X\n";

        var outcome = await job.SelectedVerdict(Pr, Sha, Main, "/w/slots/slot-1", new ShellResult(1, output, TimedOut: false), "Selected run, 0.1 min: `NSail.Optical.Web.Tests` (0.1 min).", log, CancellationToken.None);

        Assert.True(outcome.Failed);
        var bodies = repo.Said.Select(s => s.Body).ToList();
        Assert.Equal(CiState.Red, Markers.GateAt(bodies, Sha));
        Assert.Equal(CiState.Red, Markers.VerdictAt(bodies, Sha));
        Assert.Contains("Failed NSail.Optical.Web.Tests.HomeSchedulingCardsTests.ListsTheCards", Markers.FailedAt(bodies, Sha)!.Value.Failed);
        Assert.Contains("the Accounting card is not listed", bodies[^1]);
        Assert.Contains(Markers.GateBy(Sha, "emma-i9", HarnessVersion.Current!), bodies[^1]);
        Assert.Contains((Sha, "failure"), repo.Statuses);
    }

    // A green its own selected run takes back never was one: that head is the fourth red. One that stands starts the count over.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGreenItsSelectedRunTakesBackIsARedOfTheCount(bool red)
    {
        var repo = new GateOnceTests.OneThread();
        foreach (var sha in new[] { "aaaaaaaa1", "aaaaaaaa2", "aaaaaaaa3" }) await repo.Comment(Pr, $"red\n{Markers.Gate(false, sha)}\n{Markers.GateOwn(sha)}");
        await repo.Comment(Pr, $"{Markers.Gate(true, Sha, Main)}\n{Markers.SelectedOwed(Sha, DateTimeOffset.UtcNow.AddMinutes(30))}");
        var board = new MemoryBoard();
        var (job, log) = GateOnceTests.Gate(repo, "emma-i9", board: board);

        var outcome = await job.SelectedVerdict(Pr, Sha, Main, "/w/slots/slot-1", red ? new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false) : new ShellResult(0, "Passed!\n", TimedOut: false), "Selected run.", log, CancellationToken.None);
        if (!red) outcome = await job.Judge(Pr, "aaaaaaaa5", Main, "/w/slots/slot-1", new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false), log, CancellationToken.None);

        Assert.Equal(red ? "Stalled" : null, outcome.Event);
        Assert.Equal(red, board.Cards[4237].Labels.Contains(Labels.Stalled));
    }

    // A selected red that is all main's own waits for main to move and owes no round, as a gate's does.
    [Fact]
    public async Task ASelectedRedOnlyWhereMainIsRedWaitsForMain()
    {
        var main = GateOnceTests.UngatedMain();
        var repo = new GateOnceTests.OneThread();
        await repo.Comment(Pr, $"{Markers.Gate(true, Sha, main)}\n{Markers.SelectedOwed(Sha, DateTimeOffset.UtcNow.AddMinutes(30))}");
        var (job, log) = GateOnceTests.Gate(repo, "emma-i9", board: GateOnceTests.RedOnTheBoard(main, failed: ["Failed NSail.A.T.One"]));

        var outcome = await job.SelectedVerdict(Pr, Sha, main, "/w/slots/slot-1", new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false), "Selected run.", log, CancellationToken.None);

        Assert.True(outcome.Idle);
        Assert.False(outcome.Failed);
        Assert.Equal(CiState.Pending, Markers.GateAt(repo.Said.Select(s => s.Body), Sha, main));
    }

    // The list is the fleet's own word on the story's thread, the newest one: anyone else's is none. A PR of
    // no story, as a pin's is, has none and reads no thread; a story whose analysis listed none has none.
    [Fact]
    public async Task TheListedTestsAreTheStorysAsTheHarnessSaidThemAndAPrOfNoStoryHasNone()
    {
        var board = new MemoryBoard();
        var (ctx, _) = GateOnceTests.Context(new GateOnceTests.OneThread(), "emma-i9", board: board);
        var storys = new GateJob(new WorkItem(WorkKind.Gate, 4237, Pr, "gate", "no gate at this head", Worker: "verify-pr"), ctx);
        var pins = new GateJob(new WorkItem(WorkKind.Gate, null, Pr, "gate", "pin", Worker: "verify-pr"), ctx);
        var comments = board.Cards[4237].Comments;
        comments.Add(new Board.StoryComment(DateTimeOffset.UtcNow.AddMinutes(-3), "Refined, with no list.", "harness"));

        Assert.Empty(await storys.Listed(CancellationToken.None));

        comments.Add(new Board.StoryComment(DateTimeOffset.UtcNow.AddMinutes(-2), $"Refined.\n{StoryTests.Marker([new StoryTest("test/Apps/Shop/Shop.E2E", "CounterSaleTests")])}", "harness"));
        comments.Add(new Board.StoryComment(DateTimeOffset.UtcNow.AddMinutes(-1), StoryTests.Marker([new StoryTest("test/Kits/Stock/Stock.Tests")]), "someone"));
        board.ThreadReads.Clear();

        Assert.Empty(await pins.Listed(CancellationToken.None));
        Assert.Empty(board.ThreadReads);
        Assert.Equal([new StoryTest("test/Apps/Shop/Shop.E2E", "CounterSaleTests")], await storys.Listed(CancellationToken.None));
    }

    // The gate lets its story go for the review only when the loop released the lock; else it keeps it.
    [Fact]
    public async Task AGateLetsItsStoryGoOnlyWhenTheLoopReleasedItsLock()
    {
        var (ctx, _) = GateOnceTests.Context(new GateOnceTests.OneThread(), "emma-i9");
        var item = new WorkItem(WorkKind.Gate, 4237, Pr, "gate", "no gate at this head", Worker: "verify-pr");

        Assert.False(await ctx.LetGo(item));
        ctx.Release = _ => Task.FromResult(false);
        Assert.False(await ctx.LetGo(item));
        Assert.False(ctx.Freed(item));
        ctx.Release = _ => Task.FromResult(true);
        Assert.True(await ctx.LetGo(item));
        Assert.True(ctx.Freed(item));
    }
}
