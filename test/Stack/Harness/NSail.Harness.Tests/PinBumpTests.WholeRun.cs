// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A pin lands only on the green of its whole run, and carries only the tests main does not have red
// without it: the gate runs over a real clone, its build and its suites said by the test.
public partial class PinBumpTests
{
    const string Cart = "NSail.Optical.E2E.Tests.Cart.Adds";
    const string Home = "NSail.Site.E2E.Tests.Home.Loads";
    const string Unit = "NSail.Sales.Tests.Price.Rounds";

    static readonly string[] Projects = ["NSail.Optical.E2E.Tests", "NSail.Site.E2E.Tests", "NSail.Therapy.E2E.Tests"];

    // The repository's build: the pin's gate ends as `gate` says, and a project's named tests on main as `onMain` does.
    sealed class SaidBuilder(ShellResult gate, Action<EveryRun> every, Func<string, ShellResult> onMain, Func<CancellationToken, Task>? during = null, Func<CancellationToken, Task>? rerun = null) : IBuilder
    {
        public int Gates { get; private set; }

        // Each run of failed tests: its project, its filter, and whether the pin was in the tree.
        public List<(string Project, string? Filter, bool Pinned, bool Leased)> Again { get; } = [];

        public async Task<ShellResult> Gate(string dir, string? baseSha, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null, GateSuites? suites = null, Func<IReadOnlyList<SelectedPiece>, Task<bool>>? owed = null)
        {
            Gates++;
            Assert.True(suites!.Whole);
            if (during is not null) await during(ct);
            every(suites.Every);
            return gate;
        }

        public async Task<ShellResult> Suite(string dir, string project, string? filter, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
        {
            var name = Path.GetFileNameWithoutExtension(project);
            Again.Add((name, filter, File.Exists(Path.Combine(dir, "pin.txt")), env.ContainsKey("HARNESS_LEASE_HELD")));
            if (rerun is not null) await rerun(ct);
            return onMain(name);
        }

        public Task<IReadOnlyList<string>?> Affected(string dir, string? baseSha, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool?> Meets(string dir, string from, string to, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<Api.AffectedWork> Work(string dir, string baseSha, CancellationToken ct = default, GateSuites? suites = null)
        {
            throw new NotSupportedException();
        }

        public Task<ShellResult> Integration(string dir, string? filter, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
        {
            throw new NotSupportedException();
        }

        public Task<ShellResult> Publish(string dir, string project, string version, string output, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
        {
            throw new NotSupportedException();
        }

        public Task<ShellResult> Pack(string dir, string project, string version, string output, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, string? runAs = null)
        {
            throw new NotSupportedException();
        }
    }

    static void AllRan(EveryRun every)
    {
        every.Reached = true;
        every.Ran.AddRange(Projects);
    }

    static ShellResult Green()
    {
        return new ShellResult(0, "Passed!\n", TimedOut: false);
    }

    static Func<string, ShellResult> OnMain(params string[] red)
    {
        return project => red.Where(t => t.StartsWith(project + ".", StringComparison.Ordinal)).ToArray() is { Length: > 0 } own ? RedRun(own) : Green();
    }

    // A pin's head over a main that moved since, in a clone of its own, on a machine that runs every suite.
    sealed class Bench : IDisposable
    {
        readonly string _root = Directory.CreateTempSubdirectory("pin").FullName;

        public required BumpRepo Repo { get; init; }
        public required string Main { get; init; }
        public MemoryBoard Board { get; } = new();
        public BuildLeases Leases { get; } = new(1);
        public required SaidBuilder Builder { get; init; }
        public int Minutes { get; init; } = 45;
        public TimeSpan Watch { get; set; } = TimeSpan.FromMilliseconds(20);

        public string Sha => Repo.Head;

        public IReadOnlyList<string> Bodies => [.. Repo.Said.Select(s => s.Body)];

        public static async Task<Bench> Of(SaidBuilder builder, int minutes = 45)
        {
            var origin = Directory.CreateTempSubdirectory("pin-origin").FullName;
            foreach (var project in Projects.Append("NSail.Sales.Tests"))
            {
                Directory.CreateDirectory(Path.Combine(origin, "test", project));
                await File.WriteAllTextAsync(Path.Combine(origin, "test", project, project + ".csproj"), "<Project />");
            }
            await Shell.Git(origin, "init", "-q", "-b", "main");
            await Commit(origin, "base");
            await Shell.Git(origin, "checkout", "-q", "-b", $"stack/v{Version}");
            await File.WriteAllTextAsync(Path.Combine(origin, "pin.txt"), Version);
            var head = await Commit(origin, "the pin");
            await Shell.Git(origin, "checkout", "-q", "main");
            await File.WriteAllTextAsync(Path.Combine(origin, "moved.txt"), "main");
            var main = await Commit(origin, "main moves");
            return new Bench { Repo = new BumpRepo("0.1.1650", remote: origin) { Head = head }, Main = main, Builder = builder, Minutes = minutes };
        }

        static async Task<string> Commit(string dir, string message)
        {
            await Shell.Git(dir, "add", ".");
            await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
            return (await Shell.Git(dir, "rev-parse", "HEAD")).Trim();
        }

        // The green another machine gave the head without the browser suites.
        public Bench Thin()
        {
            Repo.Said.Add((Pr, $"**Gate (harness), green**\n{Markers.Gate(true, Sha, "c1c1c1c1c1c1c1c1")}"));
            return this;
        }

        public Task<JobOutcome> Run()
        {
            var options = Options();
            Fleet()(options);
            options.WorkRoot = Record(Path.Combine(_root, "work"), "Optical", "Site", "Therapy");
            options.Workers["verify-pr"].Minutes = Minutes;
            options.Repositories[0].Build = new BuildOptions { Solution = "S.slnx" };
            var repos = new RepositorySet([(Repo, options.Repositories[0]), (new BumpRepo(Version, name: "acme/stack"), options.Repositories[1])]);
            var workspace = new Workspace(Path.Combine(_root, "ws"), Repo.CloneUrl, null, 1, "Gru", "gru@example.com");
            var ctx = new JobContext(Board, repos, new Dictionary<string, Workspace> { [Repo.Name] = workspace }, new NoAgent(), options, [], new DevJobRunTests.Lines(), Leases)
            {
                PinWatch = Watch,
                Delay = Repo.Wait,
                Pressure = new FixedPressure(null),
                Builder = Builder,
            };
            return PinBumpTests.Run(new GateJob(new WorkItem(WorkKind.Gate, null, Pr, "gate", "pin", Worker: "verify-pr", Suites: true), ctx));
        }

        public void Dispose()
        {
            foreach (var root in new[] { _root, Repo.CloneUrl })
            {
                foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(root, recursive: true);
            }
        }
    }

    static MemoryBoard.Card? RedSuite(MemoryBoard board, string product)
    {
        return board.Cards.Values.SingleOrDefault(c => c.Title == $"Regression red on main ({product})");
    }

    [Fact]
    public async Task AGreenThatRanNoWholeSuitesLandsNoPinOfAFleetThatNamesThem()
    {
        var repo = Judged(green: true);

        var outcome = await Run(Gate(repo, new MemoryBoard(), Fleet()));

        Assert.Empty(repo.Merges);
        Assert.Contains("not gated", outcome.Summary);
        Assert.Single(repo.Said);
    }

    // Read off the thread to the plan: a thin green is no verdict, a whole one lands anywhere, and with no
    // fleet any green does.
    [Fact]
    public async Task APinsThinGreenIsReadAndPlannedAsAHeadWithNoVerdict()
    {
        var by = Markers.GateBy(Sha, "box-b", "0.1.2400");
        var thin = $"green\n{Markers.Gate(true, Sha, Main)}\n{by}";

        var (none, lacking) = await ReadPlan(7001, thin, "Site");
        var (_, all) = await ReadPlan(7002, thin);
        var (whole, anywhere) = await ReadPlan(7003, $"{thin}\n{Markers.GateWhole(Sha)}", "Site");
        var (lapsed, _) = await ReadPlan(7004, $"{thin}\n{Markers.GateWhole(Sha)}\n{Markers.GateLapsed(Sha, Main)}");

        Assert.Null(none);
        Assert.DoesNotContain(lacking.Items, i => i.Kind == WorkKind.Gate);
        Assert.Contains(lacking.Notes, n => n.Contains("waits for a machine that runs", StringComparison.Ordinal));
        Assert.True(Assert.Single(all.Items, i => i.Kind == WorkKind.Gate).Suites);
        Assert.Equal(CiState.Green, whole);
        Assert.False(Assert.Single(anywhere.Items, i => i.Kind == WorkKind.Gate).Suites);
        Assert.Null(lapsed);
        Assert.Equal(CiState.Green, PinBumps.Standing(Options(), CiState.Green, [thin], Sha));
    }

    static async Task<(CiState? Gate, Plan Plan)> ReadPlan(int pr, string said, params string[] off)
    {
        var options = FleetOptions(off);
        try
        {
            var repo = new BumpRepo("0.1.1650") { Listed = new OpenPr(pr, $"stack: v{Version}", $"stack/v{Version}", Sha, CiState.Green, "acme/app", "t", HeadRepo: "acme/app") };
            repo.Said.Add((pr, said));
            var repos = new RepositorySet([(repo, options.Repositories[0]), (new BumpRepo(Version, name: "acme/stack"), options.Repositories[1])]);
            var bumps = new List<PinBump>();
            await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadPrs(repo, Main, CancellationToken.None, bumps);
            var bump = Assert.Single(bumps);
            Assert.Equal("acme/stack", bump.Repository);
            var board = new Fixture().Bump(pr, Version, bump.Gate).Build();
            return (bump.Gate, SampleWorkers.Plan(board, HarnessLoop.PlannerOptionsOf(options)));
        }
        finally
        {
            Directory.Delete(options.WorkRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AWholeGreenOverAThinOneIsWrittenAndLandsThePinOnce()
    {
        using var bench = await Bench.Of(new SaidBuilder(Green(), AllRan, OnMain()));
        bench.Thin();

        var outcome = await bench.Run();

        Assert.Contains("landed", outcome.Summary);
        Assert.Equal((Pr, bench.Sha), Assert.Single(bench.Repo.Merges));
        Assert.Equal(2, bench.Bodies.Count);
        Assert.Contains("Browser suites run: NSail.Optical.E2E.Tests", bench.Bodies[1]);
        Assert.True(Markers.WholeGreenAt(bench.Bodies, bench.Sha));
        Assert.Equal(bench.Main, Markers.GatedOn(bench.Bodies, bench.Sha));
        Assert.Equal(CiState.Green, PinBumps.Standing(WithFleet(), Markers.GateAt(bench.Bodies, bench.Sha), bench.Bodies, bench.Sha));
        // A second pass finds the verdict and builds nothing.
        await bench.Run();
        Assert.Equal(1, bench.Builder.Gates);
        Assert.Equal(2, bench.Bodies.Count);
    }

    [Fact]
    public async Task AWholeGreenSaysHowManyTestsRedAtItsCutEachSuiteLeftOut()
    {
        using var bench = await Bench.Of(new SaidBuilder(Green(), every =>
        {
            AllRan(every);
            every.LeftOut["NSail.Site.E2E.Tests"] = 3;
        }, OnMain()));

        var outcome = await bench.Run();

        Assert.Contains("landed", outcome.Summary);
        var said = Assert.Single(bench.Bodies);
        Assert.Contains("Browser suites run: NSail.Optical.E2E.Tests, NSail.Site.E2E.Tests (leaving out 3 test(s) red at its cut), NSail.Therapy.E2E.Tests.", said);
        Assert.True(Markers.WholeGreenAt([said], bench.Sha));
    }

    // A suite its cut left too red to run whole: every other suite green is no whole green, and it says so.
    [Fact]
    public async Task AGreenWhoseWholeRunWasShortOfASuiteSaysWhichAndLandsNothing()
    {
        const string left = "NSail.Therapy.E2E.Tests: 21 tests red at the cut's cafe1234 would be left out";
        using var bench = await Bench.Of(new SaidBuilder(Green(), every =>
        {
            every.Reached = true;
            every.Ran.AddRange(Projects[..2]);
            every.Short.Add(left);
        }, OnMain()));

        await bench.Run();

        Assert.Empty(bench.Repo.Merges);
        var said = Assert.Single(bench.Bodies);
        Assert.Equal(CiState.Green, Markers.VerdictAt([said], bench.Sha));
        Assert.False(Markers.WholeGreenAt([said], bench.Sha));
        Assert.Contains($"Not every suite ran to its end: {left}.", said);
        Assert.Null(PinBumps.Standing(WithFleet(), Markers.GateAt([said], bench.Sha), [said], bench.Sha));
    }

    static HarnessOptions WithFleet()
    {
        var o = Options();
        Fleet()(o);
        return o;
    }

    [Fact]
    public async Task AWholeRunWithNoSuiteInTheTreeLandsAndIsNotGatedAgain()
    {
        using var bench = await Bench.Of(new SaidBuilder(Green(), e => e.Reached = true, OnMain()));
        bench.Thin();

        await bench.Run();
        await bench.Run();

        Assert.Equal(1, bench.Builder.Gates);
        Assert.NotEmpty(bench.Repo.Merges);
        Assert.Contains("none was there to run", bench.Bodies[1]);
        Assert.True(Markers.WholeGreenAt(bench.Bodies, bench.Sha));
    }

    // Every failed test is main's: the pin lands, its verdict names them, and each product's reach the board.
    [Fact]
    public async Task ATestRedOnMainWithoutThePinIsMainsAndThePinLands()
    {
        using var bench = await Bench.Of(new SaidBuilder(RedRun(Home, Cart, Unit), AllRan, OnMain(Home, Cart, Unit)));
        bench.Board.Add(70, "fix: the cart").Comments.Add(new Board.StoryComment(DateTimeOffset.UtcNow, $"`{Cart}` fails every time", "someone"));

        var outcome = await bench.Run();

        Assert.Contains("landed", outcome.Summary);
        Assert.Single(bench.Repo.Merges);
        var said = Assert.Single(bench.Bodies);
        Assert.Equal(CiState.Green, Markers.VerdictAt([said], bench.Sha));
        Assert.True(Markers.WholeGreenAt([said], bench.Sha));
        Assert.Contains($"red on `main` at `{bench.Main[..8]}` without this pin too: `{Cart}`, `{Unit}`, `{Home}`", said);
        Assert.Equal(3, bench.Builder.Again.Count);
        Assert.All(bench.Builder.Again, a => Assert.True(a is { Pinned: false, Leased: true }));
        Assert.Contains(("NSail.Site.E2E.Tests", $"FullyQualifiedName~{Home}", false, true), bench.Builder.Again);
        var site = RedSuite(bench.Board, "Site")!;
        Assert.Contains(Home, site.Body);
        Assert.Contains(bench.Main, site.Body);
        // Cart's test has an open story, and the unit test is main's own gate's to find.
        Assert.Equal(2, bench.Board.Cards.Count);
    }

    [Fact]
    public async Task OfAWholeRunsRedsThePinIsHeldOnItsOwnAlone()
    {
        const string a = "NSail.Site.E2E.Tests.Pages.Opens(page: \"a\")";
        const string b = "NSail.Site.E2E.Tests.Pages.Opens(page: \"b\")";
        using var bench = await Bench.Of(new SaidBuilder(RedRun(Cart, Home, a, b), AllRan, OnMain(Home, a)));

        var outcome = await bench.Run();

        Assert.True(outcome.Failed);
        Assert.Empty(bench.Repo.Merges);
        Assert.Empty(bench.Repo.Closed);
        Assert.Equal([$"Failed {Cart}", $"Failed {b}"], Markers.FailedAt(bench.Bodies, bench.Sha)!.Value.Failed.Order(StringComparer.Ordinal));
        var held = Assert.Single(bench.Board.Cards.Values, c => c.Title == TestsRedTitle);
        var words = Assert.Single(held.Comments).Body;
        Assert.Contains($"Failed {Cart}", words);
        Assert.Contains($"Failed {b}", words);
        Assert.DoesNotContain(Home, words);
        Assert.DoesNotContain(a, words);
        Assert.Contains($"so not the pin's: `{Home}`, `{a}`", bench.Bodies[0]);
        Assert.NotNull(RedSuite(bench.Board, "Site"));
        Assert.Null(RedSuite(bench.Board, "Optical"));
    }

    // Every failed test is main's, but a suite did not end: it lands nothing, and ends as a red of no test.
    [Theory]
    [InlineData("the unit tests")]
    [InlineData("NSail.Therapy.E2E.Tests: it does not build")]
    [InlineData("NSail.Therapy.E2E.Tests: it ended with no failed test")]
    [InlineData("NSail.Therapy.E2E.Tests: out of the gate's time")]
    public async Task AWholeRunThatDidNotTakeEverySuiteToItsEndLandsNothing(string cause)
    {
        var red = cause == "the unit tests" ? Unit : Home;
        using var bench = await Bench.Of(new SaidBuilder(RedRun(red), every =>
        {
            if (cause == "the unit tests") return;
            AllRan(every);
            every.Short.Add(cause);
        }, OnMain(red)));
        bench.Thin();

        await bench.Run();

        Assert.Empty(bench.Repo.Merges);
        Assert.Equal(CiState.Red, Markers.VerdictAt(bench.Bodies, bench.Sha));
        Assert.Empty(PinBumps.TestsOf(bench.Bodies, bench.Sha));
        Assert.Single(bench.Repo.Closed);
        var owner = Assert.Single(bench.Board.Cards.Values, c => c.Title.StartsWith("fix: the default branch builds at ", StringComparison.Ordinal));
        Assert.Contains(cause == "the unit tests" ? new HarnessTexts().GatePinSuitesUnreached : cause, Assert.Single(owner.Comments).Body);
        Assert.DoesNotContain(red, owner.Comments[0].Body);
    }

    [Fact]
    public async Task AWholeRedThatMainsGateReportedWaitsForMainAndTakesTheThinGreenBack()
    {
        using var bench = await Bench.Of(new SaidBuilder(RedRun(Unit), _ => { }, OnMain()));
        bench.Thin();
        var card = bench.Board.Add(9001, "CI red on main: x", stage: Stages.Ready);
        card.Author = "harness";
        card.Comments.Add(new Board.StoryComment(DateTimeOffset.UtcNow, $"red\n{Markers.MainRed(bench.Main, new HashSet<string> { $"Failed {Unit}" })}", "harness"));

        var outcome = await bench.Run();

        Assert.True(outcome.Idle);
        Assert.Empty(bench.Repo.Merges);
        Assert.Empty(bench.Builder.Again);
        Assert.Equal(CiState.Pending, Markers.GateAt(bench.Bodies, bench.Sha, bench.Main));
        Assert.Null(Markers.GateAt(bench.Bodies, bench.Sha, "d2d2d2d2"));
        Assert.Contains(Markers.GateBy(bench.Sha, "box-a", HarnessVersion.Current!), bench.Bodies[^1]);
    }

    // What main cannot answer for is the pin's, and a check that judged nothing says it did not run.
    [Theory]
    [InlineData("does not build", "The check on `main` without this pin did not run: `NSail.Site.E2E.Tests` does not build.")]
    [InlineData("breaks", "The check on `main` without this pin did not run: the run of `NSail.Site.E2E.Tests` broke.")]
    [InlineData("throws", "The check on `main` without this pin did not run: it broke (no disk).")]
    [InlineData("gone", "The check on `main` without this pin did not run: `NSail.Site.E2E.Tests` has no test by those names.")]
    [InlineData("no time", "The check on `main` without this pin did not run: no time was left on the gate's clock.")]
    public async Task ATestTheCheckOnMainCannotJudgeIsThePins(string how, string said)
    {
        using var bench = await Bench.Of(new SaidBuilder(RedRun(Home), AllRan, _ => how switch
        {
            "does not build" => new ShellResult(1, "/w/A.cs(1,1): error CS0246: gone\n", TimedOut: false),
            "breaks" => new ShellResult(134, "", TimedOut: false),
            "throws" => throw new IOException("no disk"),
            _ => new ShellResult(0, "No test matches the given testcase filter `x`\n", TimedOut: false),
        }), minutes: how == "no time" ? 0 : 45);

        await bench.Run();

        Assert.Empty(bench.Repo.Merges);
        Assert.Contains(said, bench.Bodies[0]);
        Assert.Equal([$"Failed {Home}"], PinBumps.TestsOf(bench.Bodies, bench.Sha));
        Assert.Single(bench.Board.Cards.Values, c => c.Title == TestsRedTitle);
        Assert.Null(RedSuite(bench.Board, "Site"));
        Assert.Equal(how == "no time" ? 0 : 1, bench.Builder.Again.Count);
    }

    // A hung test would hang on main too, with no cut there: it is the pin's by its name, and only the rest are tried.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHungTestIsNotTriedOnMain(bool beside)
    {
        var red = beside ? RedRun(Home, Cart) : RedRun(Home);
        var hung = red with { Output = $"{red.Output}\nThe test running when the crash occurred: \n{Home}\n\n" };
        using var bench = await Bench.Of(new SaidBuilder(hung, every =>
        {
            AllRan(every);
            every.Short.Add("NSail.Site.E2E.Tests: it broke before its end");
        }, OnMain(Home, Cart)));

        await bench.Run();

        Assert.Empty(bench.Repo.Merges);
        Assert.Equal(beside ? ["NSail.Optical.E2E.Tests"] : [], bench.Builder.Again.Select(a => a.Project));
        Assert.Contains($"not tried, for they did not end in the pin's run: `{Home}`", bench.Bodies[0]);
        Assert.Equal([$"Failed {Home}"], PinBumps.TestsOf(bench.Bodies, bench.Sha));
    }

    // The board's refusal costs the report of main's reds, not the green they came with.
    [Fact]
    public async Task AVerdictStandsThoughMainsRedsCouldNotBeFiled()
    {
        using var bench = await Bench.Of(new SaidBuilder(RedRun(Home), AllRan, OnMain(Home)));
        bench.Board.NextSetStageThrows = new ProviderException("down", 502);

        await bench.Run();

        Assert.Single(bench.Repo.Merges);
        Assert.Single(bench.Bodies);
    }

    [Fact]
    public async Task AWholeGreenOverAThinOneThatAlreadyLandedIsWrittenAndMergesNothing()
    {
        var repo = Judged(green: true);
        repo.IsOpen = false;
        repo.IsMerged = true;

        var outcome = await Judge(Gate(repo, new MemoryBoard(), Fleet()), Green());

        Assert.True(outcome.Idle);
        Assert.Equal(2, repo.Said.Count);
        Assert.Empty(repo.Merges);
    }
}
