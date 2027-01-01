// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A pinned repository's release moves the pin by a PR the gate judges, every browser suite included:
// green lands with no read, a red of its tests waits open for the story built on its branch, any other
// red is closed and goes to the story that owns the adaptation, and main stays as green as it was.
public partial class PinBumpTests
{
    const int Pr = 4810;
    const string Sha = "5a5a5a5a5a5a5a5a";
    const string Version = "0.1.1655";
    const string Pin = "<Project><PropertyGroup><NSailStackVersion>{0}</NSailStackVersion></PropertyGroup></Project>";

    static readonly PinOptions PinOf = new()
    {
        File = "Directory.Build.props",
        Pattern = "<NSailStackVersion>([^<]+)</NSailStackVersion>",
        Ref = "v{version}",
        Branch = "stack/v{version}",
    };

    // The bump PR's one thread, main's pin, and what the job did to the PR.
    sealed class BumpRepo(string mainPin, bool conflicting = false, string body = "Story: nsail#4787.", string name = "acme/app", string remote = "unused") : DevJobRunTests.FileRepository(remote)
    {
        // The PR's head, and the PR as the list of open ones holds it.
        public string Head { get; set; } = Sha;
        public OpenPr? Listed { get; set; }

        // Whether the code host says it merges with main, and how many commits it holds that main does not.
        public bool Conflicts { get; set; } = conflicting;
        public int Commits { get; set; }

        public override Task<IReadOnlyList<OpenPr>> OpenPrs(CancellationToken ct = default)
        {
            return Listed is { } listed ? Task.FromResult<IReadOnlyList<OpenPr>>([listed]) : base.OpenPrs(ct);
        }

        public override string Name => name;

        public List<(int Pr, string Sha)> Merges { get; } = [];

        // What the code host does with a merge sent: a refusal throws, and is none of Merges.
        public Func<int, string, CancellationToken, Task>? Merging { get; set; }

        // The waits its job asked for, none of them slept.
        public List<TimeSpan> Waits { get; } = [];

        public Task Wait(TimeSpan span, CancellationToken ct)
        {
            Waits.Add(span);
            return Task.CompletedTask;
        }

        // The PR as the code host holds it now: open, else merged or closed unmerged.
        public bool IsOpen { get; set; } = true;
        public bool IsMerged { get; set; }

        public bool Unreadable { get; set; }

        public int FailedReads { get; private set; }

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            if (Unreadable)
            {
                FailedReads++;
                throw new ProviderException("the provider is down");
            }
            return Task.FromResult(new PullRequest(number, $"stack: v{Version}", IsOpen, $"stack/v{Version}", Head, Conflicts, body) { Merged = IsMerged, Commits = Commits });
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Said.Where(s => s.Pr == pr).Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "harness"))]);
        }

        public override Task<string?> FileAt(string path, string reference, CancellationToken ct = default)
        {
            return Task.FromResult<string?>(string.Format(System.Globalization.CultureInfo.InvariantCulture, Pin, mainPin));
        }

        public override async Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            if (Merging is { } merging) await merging(pr, sha, ct);
            Merges.Add((pr, sha));
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }
    }

    // The job a pass plans for the bump: no story, the PR alone. Its machine has no workspace, so a job
    // that would build throws.
    static GateJob Gate(BumpRepo repo, MemoryBoard board, Action<HarnessOptions>? fleet = null, PressureReading? pressure = null)
    {
        var ctx = Context(repo, board, fleet, pressure);
        return new GateJob(new WorkItem(WorkKind.Gate, null, Pr, "gate", $"pin to {Version}, no gate at this head", Worker: "verify-pr"), ctx);
    }

    static JobContext Context(BumpRepo repo, MemoryBoard board, Action<HarnessOptions>? fleet = null, PressureReading? pressure = null)
    {
        var options = Options();
        fleet?.Invoke(options);
        var repos = new RepositorySet([(repo, options.Repositories[0]), (new BumpRepo(Version, name: "acme/stack"), options.Repositories[1])]);
        return new JobContext(board, repos, new Dictionary<string, Workspace>(), new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1))
        {
            Pressure = new FixedPressure(pressure),
            Delay = repo.Wait,
        };
    }

    static HarnessOptions Options()
    {
        return new HarnessOptions
        {
            Machine = "box-a",
            Board = { Key = "nsail" },
            Repositories =
            [
                new RepositoryOptions { Name = "acme/app" },
                new RepositoryOptions { Name = "acme/stack", Label = "area:stack", Pin = PinOf },
            ],
            Workers =
            {
                ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45 },
                ["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop" },
            },
        };
    }

    static MemoryBoard Lit()
    {
        var board = new MemoryBoard();
        board.Add(1, title: "Regression red on main (Shop)", stage: Stages.InProgress);
        return board;
    }

    static Task<JobOutcome> Run(GateJob job)
    {
        return job.Run(1, Path.GetTempFileName(), CancellationToken.None);
    }

    static BumpRepo Judged(bool green, string mainPin = "0.1.1650")
    {
        var repo = new BumpRepo(mainPin);
        repo.Said.Add((Pr, $"**Gate (harness), {(green ? "green" : "red")}**" + (green ? "" : "\n\n```\nFailed NSail.Kits.Sales.T.One\n```") + $"\n{Markers.Gate(green, Sha, "c1c1c1c1c1c1c1c1")}"));
        return repo;
    }

    [Fact]
    public async Task AGreenPinLandsWithNoRead()
    {
        var repo = Judged(green: true);

        var outcome = await Run(Gate(repo, new MemoryBoard()));

        Assert.Equal((Pr, Sha), Assert.Single(repo.Merges));
        Assert.Empty(repo.Closed);
        Assert.Contains("landed", outcome.Summary);
    }

    [Fact]
    public async Task AGreenPinLandsWhileAnAndonIsLit()
    {
        var repo = Judged(green: true);

        var outcome = await Run(Gate(repo, Lit()));

        Assert.Equal((Pr, Sha), Assert.Single(repo.Merges));
        Assert.Contains("landed", outcome.Summary);
    }

    [Fact]
    public async Task ARedPinGoesToTheOpenStoriesTheReleasedStoryBlocks()
    {
        var repo = Judged(green: false);
        var board = new MemoryBoard();
        board.Add(4787, "the lookup behaviour", stage: "Merged", labels: "area:stack");
        board.Add(50, "adapt the kits", stage: "Ready").OpenBlockers.Add(4787);
        board.Add(60, "built already", stage: "Merged").OpenBlockers.Add(4787);
        board.Add(70, "the Stack's own half", stage: "Ready", labels: "area:stack").OpenBlockers.Add(4787);

        var outcome = await Run(Gate(repo, board));

        Assert.Empty(repo.Merges);
        var said = Assert.Single(board.Cards[50].Comments).Body;
        Assert.Contains("Failed NSail.Kits.Sales.T.One", said);
        Assert.Contains("This story owns the adaptation", said);
        Assert.Empty(board.Cards[60].Comments);
        Assert.Empty(board.Cards[70].Comments);
        Assert.Contains("#50", Assert.Single(repo.Closed).Why);
        Assert.True(outcome.Failed);
    }

    [Fact]
    public async Task WithNoBlockedStoryTheRedGoesWhereAnEarlierRedPinWent()
    {
        var repo = Judged(green: false);
        var board = new MemoryBoard();
        board.Add(80, "fix: the default branch builds", stage: "In-Progress").Comments.Add(new StoryComment(DateTimeOffset.UtcNow, "Stack `v0.1.1650` is released... This story owns the adaptation: ...", "release"));

        await Run(Gate(repo, board));

        Assert.Equal(2, board.Cards[80].Comments.Count);
        Assert.Contains("#80", Assert.Single(repo.Closed).Why);
    }

    [Fact]
    public async Task WithNoOwnerTheRedFilesAP1InReady()
    {
        var repo = Judged(green: false);
        var board = new MemoryBoard();

        await Run(Gate(repo, board));

        var (n, card) = Assert.Single(board.Cards);
        Assert.StartsWith("fix: the default branch builds at ", card.Title);
        Assert.EndsWith($" v{Version}", card.Title);
        Assert.Contains("p1", card.Labels);
        Assert.Equal("Ready", card.Stage);
        Assert.Contains("Failed NSail.Kits.Sales.T.One", Assert.Single(card.Comments).Body);
        Assert.Contains($"#{n}", Assert.Single(repo.Closed).Why);
    }

    // A red verdict as the gate writes it for failed tests: the list, and the failure set packed.
    static BumpRepo RedAtTests(params string[] tests)
    {
        var repo = new BumpRepo("0.1.1650");
        var failed = tests.Select(t => $"Failed {t}").ToHashSet();
        repo.Said.Add((Pr, $"**Gate (harness), red**\n\n```\n{string.Join('\n', failed)}\n```\n{Markers.Gate(false, Sha, "c1c1c1c1c1c1c1c1")}\n{Markers.GateFailed(Sha, "c1c1c1c1c1c1c1c1", failed)}"));
        return repo;
    }

    const string TestsRedTitle = "fix: the default branch's tests pass at the newest stack pin";

    [Fact]
    public async Task ARedOfItsTestsHoldsThePinOpenAndFilesTheStoryBuiltOnItsBranch()
    {
        var repo = RedAtTests("NSail.Shop.E2E.CartTests.AddsALine", "NSail.Ops.E2E.SignInTests.Opens");
        var board = new MemoryBoard();

        var outcome = await Run(Gate(repo, board));

        Assert.Empty(repo.Closed);
        Assert.Empty(repo.Merges);
        var (n, card) = Assert.Single(board.Cards);
        Assert.Equal(TestsRedTitle, card.Title);
        Assert.Contains("p1", card.Labels);
        Assert.Equal("Ready", card.Stage);
        Assert.Contains("test files only", card.Body);
        var said = Assert.Single(card.Comments).Body;
        Assert.Contains("Failed NSail.Shop.E2E.CartTests.AddsALine", said);
        Assert.Contains("Failed NSail.Ops.E2E.SignInTests.Opens", said);
        Assert.Contains($"stack/v{Version}", said);
        Assert.Equal(n, Markers.PinHeldAt(repo.Said.Select(s => s.Body), Sha));
        Assert.True(outcome.Failed);
    }

    [Fact]
    public async Task AHeldHeadIsNotSentAgainAndALaterRedGoesToTheSameStory()
    {
        var repo = RedAtTests("NSail.Shop.E2E.CartTests.AddsALine");
        var board = new MemoryBoard();
        board.Add(90, TestsRedTitle, stage: "In-Progress");

        await Run(Gate(repo, board));
        var again = await Run(Gate(repo, board));

        Assert.Single(board.Cards);
        Assert.Single(board.Cards[90].Comments);
        Assert.True(again.Idle);
        Assert.Empty(repo.Closed);
    }

    [Fact]
    public async Task ARedWithNoFailedTestIsStillClosedToTheOwner()
    {
        var repo = new BumpRepo("0.1.1650");
        var errors = new HashSet<string> { "src/A.cs(1,1): error CS0246: The type 'NsGone' could not be found" };
        repo.Said.Add((Pr, $"**Gate (harness), red**\n\n```\n{errors.Single()}\n```\n{Markers.Gate(false, Sha, "c1c1c1c1c1c1c1c1")}\n{Markers.GateFailed(Sha, "c1c1c1c1c1c1c1c1", errors)}"));
        var board = new MemoryBoard();

        await Run(Gate(repo, board));

        Assert.Single(repo.Closed);
        Assert.StartsWith("fix: the default branch builds at ", Assert.Single(board.Cards).Value.Title);
    }

    [Fact]
    public async Task ThePinsRedStoryIsBuiltOnTheNewestOpenPinsBranch()
    {
        var repo = new BumpRepo(Version);
        repo.Open.Add(new PrRef(Pr, "stack: v0.1.1655", "stack/v0.1.1655", null, "acme/app"));
        repo.Open.Add(new PrRef(Pr + 1, "stack: v0.1.1700", "stack/v0.1.1700", null, "acme/app"));
        repo.Open.Add(new PrRef(Pr + 2, "a story", "story/nsail-12", null, "acme/app"));
        var ctx = Context(repo, new MemoryBoard());

        Assert.Equal("stack/v0.1.1700", await PinBumps.RedBranch(ctx, TestsRedTitle, CancellationToken.None));
        Assert.Null(await PinBumps.RedBranch(ctx, "fix: something else", CancellationToken.None));
    }

    [Fact]
    public void AHeldPinWaitsUnplannedAndThePlanNamesWhatItWaitsOn()
    {
        var since = DateTimeOffset.UtcNow.AddDays(-2);
        var f = new Fixture().Story(90, "Ready", title: TestsRedTitle).Bump(12, "0.1.12", CiState.Red, held: 90, heldSince: since);

        var plan = SampleWorkers.Plan(f.Build(), new PlannerOptions(Gate: true));

        Assert.DoesNotContain(plan.Items, i => i.Pr == 12);
        Assert.Contains(plan.Notes, n => n.Contains("pin PR #12 (to 0.1.12) waits open on its red: #90"));
        var held = Assert.Single(plan.HeldPins);
        Assert.Equal((12, "0.1.12", since), (held.Pr, held.Version, held.Since));
        Assert.Equal([90], held.Stories);
    }

    [Fact]
    public void APinsHoldsReadTheStoryAtTheHeadAndTheFirstHold()
    {
        var first = DateTimeOffset.FromUnixTimeSeconds(1_797_000_000);
        var bodies = new[] { $"red\n{Markers.PinHeld("aaaa1111", 90, first)}", $"red\n{Markers.PinHeld(Sha, 91, first.AddHours(5))}" };

        Assert.Equal(91, Markers.PinHeldAt(bodies, Sha));
        Assert.Null(Markers.PinHeldAt(bodies, "cccc2222"));
        Assert.Equal(first, Markers.PinHeldSince(bodies));
    }

    [Fact]
    public async Task APinMainHasCaughtUpWithIsClosedUngated()
    {
        var repo = new BumpRepo("0.1.1656");

        var outcome = await Run(Gate(repo, new MemoryBoard()));

        Assert.Contains("0.1.1656", Assert.Single(repo.Closed).Why);
        Assert.Empty(repo.Merges);
        Assert.True(outcome.Idle);
    }

    [Fact]
    public void APinsHeadNamesItsVersion()
    {
        var repos = new RepositorySet([(new BumpRepo(Version), new RepositoryOptions { Name = "acme/app" }), (new BumpRepo(Version), new RepositoryOptions { Name = "acme/stack", Label = "area:stack", Pin = PinOf })]);

        Assert.Equal(Version, repos.BumpOf($"stack/v{Version}")?.Version);
        Assert.Null(repos.BumpOf("stack/nsail-4787"));
        Assert.Null(repos.BumpOf("story/nsail-4787"));
    }

    [Fact]
    public void TheReleasedStoryAndTheVersionsReadAsWritten()
    {
        Assert.Equal(4787, PinBumps.StoryOf("Stack `v0.1.1655`.\n\nStory: nsail#4787.", "nsail"));
        Assert.Null(PinBumps.StoryOf("a hand's merge", "nsail"));
        Assert.True(PinBumps.AtOrPast("0.1.1655", "0.1.1655"));
        Assert.True(PinBumps.AtOrPast("0.1.1700", "0.1.1655"));
        Assert.False(PinBumps.AtOrPast("0.1.999", "0.1.1655"));
    }

    static List<string> Lines(Fixture f, bool gate = true)
    {
        return SampleWorkers.Plan(f.Build(), new PlannerOptions(Gate: gate)).Items.Select(i => i.ToString()).ToList();
    }

    [Fact]
    public void EveryOpenPinIsPlannedButOneWaitingOnMainOrInFlight()
    {
        var f = new Fixture().Bump(10, "0.1.10").Bump(11, "0.1.11", CiState.Green).Bump(12, "0.1.12", CiState.Red)
            .Bump(13, "0.1.13", CiState.Pending).Bump(14, "0.1.14").Flying(reviewPrs: [14]);

        Assert.Equal(["gate PR #10 (pin to 0.1.10, no gate at this head)", "gate PR #11 (pin to 0.1.11, green: lands)", "gate PR #12 (pin to 0.1.12, red: its tests to the story built on its branch, else to the story that owns the adaptation)"], Lines(f));
        Assert.Empty(Lines(new Fixture().Bump(10, "0.1.10"), gate: false));
        // Only a head with no verdict runs the browser suites: a judged one lands or goes on its way.
        var plan = SampleWorkers.Plan(f.Build(), new PlannerOptions(Gate: true));
        Assert.Equal([10], plan.Items.Where(i => i.Suites).Select(i => i.Pr));
    }

    [Fact]
    public void APinOutsideItsWindowWaitsButAFailedReleasesFixGoesAtOnce()
    {
        var f = new Fixture().Story(1, "Ready", title: "Regression red on main (Shop)").Due("release-shop.yml")
            .Bump(10, "0.1.10", CiState.Green, waits: true, story: 9).Bump(11, "0.1.11", CiState.Green, waits: true, story: 1);

        var plan = SampleWorkers.Plan(f.Build(), new PlannerOptions(Gate: true));

        Assert.DoesNotContain(plan.Items, i => i.Pr == 10);
        Assert.Contains(plan.Notes, n => n.Contains("pin PR #10 (to 0.1.10) waits for its window"));
        Assert.Contains(plan.Items, i => i.Pr == 11 && i.Kind == WorkKind.Gate);
    }

    [Fact]
    public void ThePinsWindowOpensFromItsStartToItsEnd()
    {
        var window = new ScheduleCondition { Start = "0 0 * * *", End = "0 2 * * *", TimeZone = "America/Argentina/Buenos_Aires" };

        Assert.True(NSail.Harness.Workers.Conditions.IsOpen(window, DateTimeOffset.Parse("2026-12-04T04:00:00Z")));
        Assert.False(NSail.Harness.Workers.Conditions.IsOpen(window, DateTimeOffset.Parse("2026-12-03T19:00:00Z")));
    }

    const string E2E = "test/Apps/{Product}/NSail.{Product}.E2E.Tests/NSail.{Product}.E2E.Tests.csproj";

    // The fleet as the shared file names it: three Release workers with a browser suite and the
    // integration check, which runs none; this machine turns off the ones `off` names in its Local.
    static Action<HarnessOptions> Fleet(params string[] off)
    {
        return o =>
        {
            foreach (var product in new[] { "Optical", "Site", "Therapy" })
            {
                o.Workers[$"release-{product.ToLowerInvariant()}"] = new WorkerOptions { Type = "Release", Product = product, Suite = E2E, Enabled = !off.Contains(product) };
            }
            o.Workers["integration"] = new WorkerOptions { Type = "Release", Product = "Integration", Integration = true };
        };
    }

    // The fleet with every suite's record of its cut on this machine, under a fresh work root.
    static HarnessOptions FleetOptions(params string[] off)
    {
        var o = Options();
        Fleet(off)(o);
        o.WorkRoot = Record(Directory.CreateTempSubdirectory().FullName, "Optical", "Site", "Therapy");
        return o;
    }

    [Fact]
    public void AnUngatedPinWaitsForAMachineThatRunsEveryBrowserSuiteOfTheFleet()
    {
        var f = new Fixture().Bump(6552, "0.1.2411").Bump(6553, "0.1.2412", CiState.Green).Bump(6554, "0.1.2413", conflict: true);

        var none = SampleWorkers.Plan(f.Build(), HarnessLoop.PlannerOptionsOf(FleetOptions("Optical", "Site", "Therapy")));
        var one = SampleWorkers.Plan(f.Build(), HarnessLoop.PlannerOptionsOf(FleetOptions("Site")));
        var all = SampleWorkers.Plan(f.Build(), HarnessLoop.PlannerOptionsOf(FleetOptions()));

        Assert.DoesNotContain(none.Items, i => i.Pr == 6552);
        Assert.Contains("pin PR #6552 (to 0.1.2411) waits for a machine that runs Optical's, Site's and Therapy's browser suites; this one lacks all three", none.Notes);
        Assert.DoesNotContain(one.Items, i => i.Pr == 6552);
        Assert.Contains("pin PR #6552 (to 0.1.2411) waits for a machine that runs Optical's, Site's and Therapy's browser suites; this one lacks Site's", one.Notes);
        // A judged head lands or goes on its way, and one that no longer merges is closed, on any machine.
        Assert.All([none, one], p => Assert.Equal([6553, 6554], p.Items.Where(i => i.Kind == WorkKind.Gate).Select(i => i.Pr!.Value)));
        Assert.Contains(all.Items, i => i.Pr == 6552 && i.Suites);
        Assert.DoesNotContain(all.Notes, n => n.Contains("waits for a machine", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUngatedPinWaitsOnAMachineWhoseCutsLeftNoRecordOfASuite()
    {
        var f = new Fixture().Bump(6552, "0.1.2411");
        var o = FleetOptions();
        File.Delete(Directory.GetFiles(o.WorkRoot, "release-site.json", SearchOption.AllDirectories).Single());

        var plan = SampleWorkers.Plan(f.Build(), HarnessLoop.PlannerOptionsOf(o));

        Assert.DoesNotContain(plan.Items, i => i.Pr == 6552);
        Assert.Contains("pin PR #6552 (to 0.1.2411) waits for a machine that runs Optical's, Site's and Therapy's browser suites; this one lacks Site's", plan.Notes);
    }

    // The fleet's records on this machine, Site's cut having left that many tests red.
    static HarnessOptions SiteLeftRed(int tests)
    {
        var o = FleetOptions();
        SuiteRecords.Save(o.WorkRoot, "acme/app", new SuiteRecord
        {
            Worker = "release-site",
            Suite = E2E.Replace("{Product}", "Site", StringComparison.Ordinal),
            Sha = "cafe1234",
            Red = [.. Enumerable.Range(1, tests).Select(i => $"NSail.Site.E2E.Tests.Old.Broken{i}")],
        });
        return o;
    }

    [Fact]
    public void AnUngatedPinWaitsOnAMachineWhoseRecordOfASuiteHoldsMoreRedsThanAWholeRunLeavesOut()
    {
        var f = new Fixture().Bump(6552, "0.1.2411");
        var over = SiteLeftRed(DotNetBuilder.WholeLeavesOutMost + 1);
        var within = SiteLeftRed(DotNetBuilder.WholeLeavesOutMost);

        var waits = SampleWorkers.Plan(f.Build(), HarnessLoop.PlannerOptionsOf(over));
        var gates = SampleWorkers.Plan(f.Build(), HarnessLoop.PlannerOptionsOf(within));

        Assert.Equal(["Site"], PinSuites.Skipped(over, "acme/app", command: false).Select(s => s.Product));
        Assert.DoesNotContain(waits.Items, i => i.Pr == 6552);
        Assert.Contains("pin PR #6552 (to 0.1.2411) waits for a machine that runs Optical's, Site's and Therapy's browser suites; this one lacks Site's", waits.Notes);
        Assert.Empty(PinSuites.Skipped(within, "acme/app", command: false));
        Assert.Contains(gates.Items, i => i.Pr == 6552 && i.Suites);
    }

    [Fact]
    public async Task APinsGateOverARecordWithMoreRedsThanAWholeRunLeavesOutEndsIdleWithNoVerdictAndNamesItsSuite()
    {
        var over = SiteLeftRed(DotNetBuilder.WholeLeavesOutMost + 1);
        var repo = new BumpRepo("0.1.1650");
        try
        {
            var outcome = await Run(Gate(repo, new MemoryBoard(), o => { Fleet()(o); o.WorkRoot = over.WorkRoot; }));

            Assert.True(outcome.Idle);
            Assert.Equal($"pin to {Version} not gated — it would skip NSail.Site.E2E.Tests", outcome.Summary);
            Assert.Empty(repo.Said);
            Assert.Empty(repo.Merges);
        }
        finally
        {
            Directory.Delete(over.WorkRoot, recursive: true);
        }
    }

    [Fact]
    public void TheFleetsSuitesAreItsReleaseWorkersWithASuiteWhateverThisMachineEnables()
    {
        var o = FleetOptions("Site");

        Assert.Equal(["Optical", "Site", "Therapy"], PinSuites.Fleet(o).Select(s => s.Product));
        Assert.Equal("test/Apps/Site/NSail.Site.E2E.Tests/NSail.Site.E2E.Tests.csproj", PinSuites.Fleet(o)[1].Suite);
        Assert.Equal("NSail.Site.E2E.Tests", PinSuites.Fleet(o)[1].Project);
        Assert.Equal(["Site"], PinSuites.Skipped(o, "acme/app", command: false).Select(s => s.Product));
        Assert.Equal(3, PinSuites.Skipped(o, "acme/app", command: true).Count);
        Assert.Equal("Optical's and Site's", PinSuites.Lacked(["Optical", "Site"], 3));
        Assert.Equal("both", PinSuites.Lacked(["Optical", "Site"], 2));
        Assert.Equal("Optical's browser suite", PinSuites.Owned(["Optical"]));
        Assert.Equal("Optical's and Site's browser suites", PinSuites.Owned(["Optical", "Site"]));
    }

    static string Record(string root, params string[] products)
    {
        foreach (var product in products)
        {
            SuiteRecords.Save(root, "acme/app", new SuiteRecord { Worker = $"release-{product.ToLowerInvariant()}", Suite = E2E.Replace("{Product}", product, StringComparison.Ordinal), Sha = "cafe1234" });
        }
        return root;
    }

    [Fact]
    public async Task APinsGateThatWouldSkipASuiteOfTheFleetEndsIdleWithNoVerdictAndNamesIt()
    {
        var root = Record(Directory.CreateTempSubdirectory().FullName, "Optical", "Therapy");
        var repo = new BumpRepo("0.1.1650");
        var log = Path.GetTempFileName();
        try
        {
            var outcome = await Gate(repo, new MemoryBoard(), o => { Fleet()(o); o.WorkRoot = root; }).Run(1, log, CancellationToken.None);

            Assert.True(outcome.Idle);
            Assert.Equal($"pin to {Version} not gated — it would skip NSail.Site.E2E.Tests", outcome.Summary);
            Assert.Contains("it would skip NSail.Site.E2E.Tests", await File.ReadAllTextAsync(log));
            Assert.Empty(repo.Said);
            Assert.Empty(repo.Merges);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task APinsGateOnAMachineWithASuiteOfTheFleetOffEndsIdleThoughItsRecordIsThere()
    {
        var root = Record(Directory.CreateTempSubdirectory().FullName, "Optical", "Site", "Therapy");
        var repo = new BumpRepo("0.1.1650");
        try
        {
            var outcome = await Run(Gate(repo, new MemoryBoard(), o => { Fleet("Therapy")(o); o.WorkRoot = root; }));

            Assert.True(outcome.Idle);
            Assert.EndsWith("it would skip NSail.Therapy.E2E.Tests", outcome.Summary);
            Assert.Empty(repo.Said);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    const string Main = "c1c1c1c1c1c1c1c1";

    static GateJob.WholeRun Whole()
    {
        return new GateJob.WholeRun(Version, Main, "/w/gate.log", ["NSail.Optical.E2E.Tests", "NSail.Site.E2E.Tests", "NSail.Therapy.E2E.Tests"]);
    }

    static Task<JobOutcome> Judge(GateJob job, ShellResult result)
    {
        return job.Judge(Pr, Sha, GateOnceTests.UngatedMain(), "/w/slots/slot-1", result, new DevJobRunTests.Lines(), CancellationToken.None, whole: Whole());
    }

    static ShellResult RedRun(params string[] tests)
    {
        return new ShellResult(1, string.Concat(tests.Select(t => $"  Failed {t} [1 s]\n")), TimedOut: false);
    }

    [Fact]
    public async Task APinsGreenNamesEachBrowserSuiteItRan()
    {
        var repo = new BumpRepo("0.1.1650");

        await Judge(Gate(repo, new MemoryBoard(), Fleet()), new ShellResult(0, "", TimedOut: false));

        var said = Assert.Single(repo.Said).Body;
        Assert.Contains("build and affected tests green. Browser suites run: NSail.Optical.E2E.Tests, NSail.Site.E2E.Tests, NSail.Therapy.E2E.Tests.", said);
        Assert.Equal(CiState.Green, Markers.VerdictAt([said], Sha));
        Assert.True(Markers.WholeGreenAt([said], Sha));
    }

    [Fact]
    public async Task AWholeRedOverAGreenThatRanLessOnAnOpenPinReplacesItAndThePinIsHeldNotLanded()
    {
        var repo = Judged(green: true);
        var board = new MemoryBoard();

        var outcome = await Judge(Gate(repo, board, Fleet()), RedRun("NSail.Optical.E2E.Tests.CartTests.AddsALine"));
        var landed = await Run(Gate(repo, board, Fleet()));

        Assert.True(outcome.Failed);
        var bodies = repo.Said.Select(s => s.Body).ToList();
        Assert.Equal(CiState.Red, Markers.VerdictAt(bodies, Sha));
        Assert.Contains(Markers.GateLapsed(Sha, Main), bodies[^2]);
        Assert.Empty(repo.Merges);
        var (n, card) = Assert.Single(board.Cards);
        Assert.Equal(TestsRedTitle, card.Title);
        Assert.Contains("Failed NSail.Optical.E2E.Tests.CartTests.AddsALine", Assert.Single(card.Comments).Body);
        Assert.Equal(n, Markers.PinHeldAt(repo.Said.Select(s => s.Body), Sha));
        Assert.True(landed.Failed);
    }

    [Fact]
    public async Task AWholeRedOverAGreenOnAMergedPinFilesEachProductsNewRedsAsARedSuitesAndNothingNamed()
    {
        var repo = Judged(green: true);
        repo.IsOpen = false;
        repo.IsMerged = true;
        var board = new MemoryBoard();
        var site = board.Add(70, "Regression red on main (Site)", body: "**What went red:**\n```\nFailed NSail.Site.E2E.Tests.Old.Fails\n```", stage: Stages.Analyze);
        var therapy = board.Add(71, "fix: the therapy agenda test is stale", stage: Stages.Ready);
        therapy.Comments.Add(new Board.StoryComment(DateTimeOffset.UtcNow, "`NSail.Therapy.E2E.Tests.Agenda.Opens` fails every time", "someone"));

        var outcome = await Judge(Gate(repo, board, Fleet()), RedRun("NSail.Optical.E2E.Tests.CartTests.AddsALine", "NSail.Site.E2E.Tests.Old.Fails",
            "NSail.Site.E2E.Tests.Home.Loads", "NSail.Therapy.E2E.Tests.Agenda.Opens", "NSail.Kits.Sales.T.One"));

        Assert.True(outcome.Idle);
        Assert.Empty(repo.Merges);
        Assert.Single(repo.Said);
        var optical = Assert.Single(board.Cards, c => c.Value.Title == "Regression red on main (Optical)").Value;
        Assert.Equal(Stages.Analyze, optical.Stage);
        Assert.Contains("Failed NSail.Optical.E2E.Tests.CartTests.AddsALine", optical.Body);
        Assert.Contains("pin PR #4810", optical.Body);
        var red = Assert.Single(site.Comments).Body;
        Assert.Contains("NSail.Site.E2E.Tests.Home.Loads", red);
        Assert.DoesNotContain("Old.Fails", red);
        Assert.Single(therapy.Comments);
        Assert.Equal(3, board.Cards.Count);
        Assert.DoesNotContain(board.Cards.Values, c => c.Body.Contains("NSail.Kits.Sales.T.One", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMergedPinsRedCarriesWhatEachFiledTestSaidAndNoOtherTestsWords()
    {
        var repo = Judged(green: true);
        repo.IsOpen = false;
        repo.IsMerged = true;
        var board = new MemoryBoard();
        var output = """
              Failed NSail.Optical.E2E.Tests.CartTests.AddsALine [30 s]
              Error Message:
               System.TimeoutException : Locator.ClickAsync: Timeout 30000ms exceeded.
              Stack Trace:
                 at NSail.Optical.E2E.Tests.CartTests.AddsALine() in /w/slots/slot-1/test/Apps/Optical/CartTests.cs:line 42
              Failed NSail.Site.E2E.Tests.Home.Loads [2 s]
              Error Message:
               Assert.Equal() Failure: the site's own words
            Failed!  - Failed: 2, Passed: 10, Skipped: 0, Total: 12
            """;

        await Judge(Gate(repo, board, Fleet()), new ShellResult(1, output, TimedOut: false));

        var optical = Assert.Single(board.Cards, c => c.Value.Title == "Regression red on main (Optical)").Value.Body;
        Assert.Contains("What each failed test said:", optical);
        Assert.Contains("Locator.ClickAsync: Timeout 30000ms exceeded.", optical);
        Assert.Contains("test/Apps/Optical/CartTests.cs:line 42", optical);
        Assert.DoesNotContain("the site's own words", optical);
        Assert.DoesNotContain("Home.Loads", optical);
        Assert.Contains("the site's own words", Assert.Single(board.Cards, c => c.Value.Title == "Regression red on main (Site)").Value.Body);
    }

    [Fact]
    public async Task AMergedPinsRedOfAProductsOwnTestsNoBrowserSuiteRanFilesNothing()
    {
        var repo = Judged(green: true);
        repo.IsOpen = false;
        repo.IsMerged = true;
        var board = new MemoryBoard();

        var outcome = await Judge(Gate(repo, board, Fleet()), RedRun("NSail.Optical.Domain.Tests.Pricing.Rounds", "NSail.Kits.Sales.T.One"));

        Assert.True(outcome.Idle);
        Assert.Empty(board.Cards);
        Assert.Contains("no red test of a browser suite", outcome.Summary);
    }

    [Fact]
    public async Task AWholeRedOnAMergedPinWhoseEveryTestIsNamedFilesNothing()
    {
        var repo = Judged(green: true);
        repo.IsOpen = false;
        repo.IsMerged = true;
        var board = new MemoryBoard();
        board.Add(70, "Regression red on main (Site)", body: "```\nFailed NSail.Site.E2E.Tests.Old.Fails\n```", stage: Stages.Analyze);

        var outcome = await Judge(Gate(repo, board, Fleet()), RedRun("NSail.Site.E2E.Tests.Old.Fails"));

        Assert.True(outcome.Idle);
        Assert.Contains("every red test already named", outcome.Summary);
        Assert.Single(board.Cards);
        Assert.Empty(board.Cards[70].Comments);
    }

    [Fact]
    public async Task AWholeRedOverAGreenOnAPinClosedUnmergedIsSaidInTheLogAlone()
    {
        var repo = Judged(green: true);
        repo.IsOpen = false;
        var board = new MemoryBoard();

        var outcome = await Judge(Gate(repo, board, Fleet()), RedRun("NSail.Optical.E2E.Tests.CartTests.AddsALine"));

        Assert.True(outcome.Idle);
        Assert.Contains("closed unmerged", outcome.Summary);
        Assert.Single(repo.Said);
        Assert.Empty(board.Cards);
    }

    // No story holds a pin: its first run out of time asks for its turn again and takes the narrower green back; the
    // second in a row at the head is red by time alone.
    [Fact]
    public async Task AWholeRunOutOfTimeWithNothingRedTakesBackAGreenThatRanLessAndTheSecondInARowIsRed()
    {
        var repo = Judged(green: true);
        var cut = new ShellResult(1, "Passed!  - Failed: 0, Passed: 9 - NSail.Optical.E2E.Tests.dll\n", TimedOut: true);

        var first = await Judge(Gate(repo, new MemoryBoard(), Fleet()), cut);

        Assert.False(first.Failed);
        Assert.Equal(GateJob.OutOfTimeEvent, first.Event);
        Assert.Null(Markers.VerdictAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Contains(Markers.GateLapsed(Sha, Main), repo.Said[^1].Body);
        Assert.Empty(repo.Merges);

        var outcome = await Judge(Gate(repo, new MemoryBoard(), Fleet()), cut);
        var landed = await Run(Gate(repo, new MemoryBoard(), Fleet()));

        Assert.True(outcome.Failed);
        var bodies = repo.Said.Select(s => s.Body).ToList();
        Assert.Equal(CiState.Red, Markers.VerdictAt(bodies, Sha));
        Assert.Empty(repo.Merges);
        Assert.False(landed.Idle);
    }

    [Fact]
    public async Task AWholeRunOutOfTimeOnASaturatedMachineOverAGreenThatRanLessTakesItBackAsTheMachines()
    {
        var repo = Judged(green: true);
        var job = Gate(repo, new MemoryBoard(), Fleet(), new PressureReading(23.4, 12));

        await Assert.ThrowsAsync<GateJob.MachineSaturated>(() => Judge(job, new ShellResult(1, "", TimedOut: true)));

        Assert.Null(Markers.VerdictAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Contains(Markers.GateLapsed(Sha, Main), repo.Said[^1].Body);
        Assert.Empty(repo.Merges);
    }

    [Fact]
    public async Task AWholeRunOutOfTimeOnAMergedPinFilesNothingAndSaysWhy()
    {
        var repo = Judged(green: true);
        repo.IsOpen = false;
        repo.IsMerged = true;
        var board = new MemoryBoard();

        var outcome = await Judge(Gate(repo, board, Fleet()), new ShellResult(1, "", TimedOut: true));

        Assert.True(outcome.Idle);
        Assert.Contains("its clock ran out with no test red", outcome.Summary);
        Assert.Empty(board.Cards);
    }

    [Fact]
    public async Task APinsGreenWithNoSuiteInTheTreeSaysNoneWasThereAndIsAWholeRuns()
    {
        var repo = new BumpRepo("0.1.1650");

        await Gate(repo, new MemoryBoard(), Fleet()).Judge(Pr, Sha, GateOnceTests.UngatedMain(), "/w/slots/slot-1", new ShellResult(0, "", TimedOut: false), new DevJobRunTests.Lines(), CancellationToken.None, whole: Whole() with { Ran = [] });

        var said = Assert.Single(repo.Said).Body;
        Assert.DoesNotContain("Browser suites run", said);
        Assert.Contains("None of the fleet's browser suites is in the tree: none was there to run.", said);
        Assert.Equal(CiState.Green, Markers.VerdictAt([said], Sha));
        Assert.True(Markers.WholeGreenAt([said], Sha));
    }

    // Two whole runs at one head: the first verdict stands (nsail#4344).
    [Fact]
    public async Task AWholeRedOverAWholeGreenIsDropped()
    {
        var repo = new BumpRepo("0.1.1650");
        repo.Said.Add((Pr, $"**Gate (harness), green**\n{Markers.Gate(true, Sha, Main)}\n{Markers.GateWhole(Sha)}"));

        var outcome = await Judge(Gate(repo, new MemoryBoard(), Fleet()), RedRun("NSail.Optical.E2E.Tests.CartTests.AddsALine"));

        Assert.True(outcome.Idle);
        Assert.Contains("dropped", outcome.Summary);
        Assert.Single(repo.Said);
    }

    // The fleet's named locks: the ones held when the test begins, and what a pass takes and gives back.
    internal sealed class PinLocks(params string[] held) : IStoryLock
    {
        readonly HashSet<string> _held = [.. held];

        public Task<bool> TryAcquire(int story, LockHolder holder, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<LockHolder?> Holder(int story, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> Release(int story, LockHolder owner, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> Renew(int story, LockHolder owner, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyDictionary<int, LockHolder>> Holders(CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> TryAcquire(string name, LockHolder holder, CancellationToken ct = default)
        {
            return Task.FromResult(_held.Add(name));
        }

        public Task<bool> Release(string name, LockHolder owner, CancellationToken ct = default)
        {
            return Task.FromResult(_held.Remove(name));
        }

        public Task<bool> Renew(string name, LockHolder owner, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyDictionary<string, LockHolder>> Named(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, LockHolder>>(_held.ToDictionary(n => n, _ => Box));
        }
    }

    static readonly LockHolder Box = new("box-a", PinOffers.Lock, "Pins", DateTimeOffset.UnixEpoch, "aaaa");

    // The default repository as an offer reaches it: main's pin, and no commit of main that moved it since.
    sealed class OfferHome(string mainPin) : DevJobRunTests.FileRepository("unused"), IRepository
    {
        // The pin's file at a commit, when it is not the default branch's.
        public Dictionary<string, string> Files { get; } = [];

        public override Task<string?> FileAt(string path, string reference, CancellationToken ct = default)
        {
            return Task.FromResult<string?>(Files.GetValueOrDefault(reference, string.Format(System.Globalization.CultureInfo.InvariantCulture, Pin, mainPin)));
        }

        // How many commits an open PR's branch holds, its pin's alone when none is given; and the head a PR's
        // branch moves to once it was read.
        public Dictionary<int, int> Commits { get; } = [];
        public Dictionary<int, string> MovesTo { get; } = [];

        public override async Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            var pr = await base.Pr(number, ct) with { HeadSha = Heads.GetValueOrDefault(number, Sha), Commits = Commits.GetValueOrDefault(number, 1) };
            if (MovesTo.Remove(number, out var moved)) Heads[number] = moved;
            return pr;
        }

        public new Task<IReadOnlyList<Merge>> Changes(string path, DateTimeOffset since, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<Merge>>([]);
        }

        public List<string> Left { get; } = [];

        // The head the code host holds for an open PR, when it is not the one the pass read.
        public Dictionary<int, string> Heads { get; } = [];

        public override Task<IReadOnlyList<OpenPr>> OpenPrs(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<OpenPr>>([.. Open.Select(p => new OpenPr(p.Number, p.Title, p.Head, Heads.GetValueOrDefault(p.Number, Sha), CiState.Pending, Name, "",
                HeadRepo: "acme/app", Base: Bases.GetValueOrDefault(p.Number, "")))]);
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Said.Where(n => n.Pr == pr).Select(n => new PrNote(DateTimeOffset.UtcNow, n.Body, "harness"))]);
        }

        public new Task<IReadOnlyList<string>> Branches(string prefix, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<string>>([.. Left.Where(b => b.StartsWith(prefix, StringComparison.Ordinal))]);
        }
    }

    // The pinned repository as a pass asks it: its newest tag, counted, and which tag holds which commit.
    internal sealed class Released(string? newest) : DevJobRunTests.FileRepository("unused"), IRepository
    {
        public override string Name => "acme/stack";

        public string? Tagged { get; set; } = newest;

        public int Asked { get; private set; }

        public HashSet<(string Tag, string Sha)> Holding { get; } = [];

        public new Task<string?> NewestTag(string prefix, CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult(Tagged);
        }

        public new Task<bool> Holds(string reference, string sha, CancellationToken ct = default)
        {
            return Task.FromResult(Holding.Contains((reference, sha)));
        }
    }

    static (RepositorySet Repos, OfferHome Home, Released Stack) Offering(string mainPin, string? newest, int? open = null)
    {
        var options = Options();
        options.Repositories[1].BranchPrefix = "stack";
        var home = new OfferHome(mainPin);
        if (open is { } pr) home.Open.Add(new PrRef(pr, $"stack: v{Version}", $"stack/v{Version}", null, "acme/app"));
        var stack = new Released(newest);
        return (new RepositorySet([(home, options.Repositories[0]), (stack, options.Repositories[1])]), home, stack);
    }

    static IReadOnlyList<PinBump> OpenPin(int? held = null)
    {
        return [new PinBump(Pr, Sha, Version, null) { Repository = "acme/stack", Held = held }];
    }

    static Task Keep(RepositorySet repos, IReadOnlyList<PinBump> open, HashSet<string> asked, IStoryLock? locks = null, int[]? lit = null, params Issue[] issues)
    {
        return Keep(repos, open, [], asked, locks, lit, issues);
    }

    static Task Keep(RepositorySet repos, IReadOnlyList<PinBump> open, (int Pr, string Repository)[] orphans, HashSet<string> asked, IStoryLock? locks = null, int[]? lit = null, params Issue[] issues)
    {
        return PinOffers.Keep(repos, locks ?? new PinLocks(), Box, open, orphans, issues, (lit ?? []).ToHashSet(), asked, new HarnessTexts(), "nsail", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            CancellationToken.None);
    }

    // What a release asks of an older open pin PR, on a machine holding these locks.
    static Func<OpenPr, Task<string?>> AsARelease(RepositorySet repos, IStoryLock? locks = null, Action<HarnessOptions>? fleet = null)
    {
        var options = Options();
        fleet?.Invoke(options);
        var ctx = new JobContext(new MemoryBoard(), repos, new Dictionary<string, Workspace>(), new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1)) { Locks = locks };
        return pr => PinOffers.Stands(ctx, pr, CancellationToken.None);
    }

    static Issue Story(int n, string stage, int[]? blockers = null, params string[] labels)
    {
        return new Issue(n, TestsRedTitle, labels.ToHashSet(), stage, 0, blockers ?? [], -1, true, 0, 0);
    }

    // A release that finds an older pin's whole run under way — the lock its gate holds — opens nothing and ends
    // nothing: the run reaches its verdict.
    [Fact]
    public async Task ANewerReleaseOpensNothingOverAPinUnderTestAndSaysSo()
    {
        var (repos, home, stack) = Offering("0.1.1650", null, open: Pr);

        var offer = await PinOffers.Open(repos, stack, "0.1.1660", null, AsARelease(repos, new PinLocks(PinOffers.LockOf(Pr))), new HarnessTexts(), "nsail", CancellationToken.None);

        Assert.Null(offer.Pr);
        Assert.Equal($"pin PR #{Pr} (to {Version}) is under test: no PR for 0.1.1660", offer.Said);
        Assert.Empty(home.Committed);
        Assert.Empty(home.Opened);
        Assert.Empty(home.Closed);
    }

    // Nor over one a story was sent to on its red tests, at this head or an earlier one — the story's work is on
    // its branch — nor over one whose head stands green, which lands by itself.
    [Theory]
    [InlineData("held", "was held on its red tests, a story's to settle")]
    [InlineData("held before", "was held on its red tests, a story's to settle")]
    [InlineData("green", "stands green")]
    public async Task ANewerReleaseLeavesAPinUnderAVerdict(string state, string why)
    {
        var (repos, home, stack) = Offering("0.1.1650", null, open: Pr);
        home.Said.Add((Pr, state switch
        {
            "held" => $"held\n{Markers.PinHeld(Sha, 77, DateTimeOffset.UtcNow)}",
            "held before" => $"held\n{Markers.PinHeld("0b0b0b0b0b0b0b0b", 77, DateTimeOffset.UtcNow)}",
            _ => $"**Gate (harness), green**\n{Markers.Gate(true, Sha, Main)}\n{Markers.GateWhole(Sha)}",
        }));

        var offer = await PinOffers.Open(repos, stack, "0.1.1660", null, AsARelease(repos, new PinLocks(), Fleet()), new HarnessTexts(), "nsail", CancellationToken.None);

        Assert.Equal($"pin PR #{Pr} (to {Version}) {why}: no PR for 0.1.1660", offer.Said);
        Assert.Empty(home.Opened);
        Assert.Empty(home.Closed);
    }

    // One that only waits for its window, with no verdict — a green that ran less than the fleet's suites is
    // none — is superseded.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewerReleaseSupersedesAPinThatOnlyWaits(bool thin)
    {
        var (repos, home, stack) = Offering("0.1.1650", null, open: Pr);
        if (thin) home.Said.Add((Pr, $"**Gate (harness), green**\n{Markers.Gate(true, Sha, Main)}"));

        var offer = await PinOffers.Open(repos, stack, "0.1.1660", 12, AsARelease(repos, new PinLocks("pin-9", "release-shop"), Fleet()), new HarnessTexts(), "nsail", CancellationToken.None);

        Assert.Equal(101, offer.Pr);
        Assert.Equal("opened PR #101: the pin from 0.1.1650 to 0.1.1660", offer.Said);
        Assert.Equal("stack/v0.1.1660", Assert.Single(home.Opened).Branch);
        Assert.Contains("Story: nsail#12.", home.Opened[0].Body);
        Assert.Equal(Pr, Assert.Single(home.Closed).Pr);
        Assert.Contains("Superseded by the pin to `v0.1.1660` (#101).", home.Closed[0].Why);
    }

    // A release slower than a newer one's opens nothing under the newer pin.
    [Fact]
    public async Task AnOlderReleaseOpensNothingUnderANewerPin()
    {
        var (repos, home, stack) = Offering("0.1.1650", null, open: Pr);

        var offer = await PinOffers.Open(repos, stack, "0.1.1652", null, AsARelease(repos), new HarnessTexts(), "nsail", CancellationToken.None);

        Assert.Equal($"pin PR #{Pr} (to {Version}) is open: no PR for 0.1.1652", offer.Said);
        Assert.Empty(home.Opened);
        Assert.Empty(home.Closed);
    }

    // The version a pass offers names the failed release's story whose fix it brings, so it goes at once.
    [Fact]
    public async Task TheVersionAPassOffersNamesTheFailedReleasesFixItBrings()
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660");
        stack.Merges[50] = new Merge("f1f1f1f1", DateTimeOffset.UtcNow.AddHours(-1));
        stack.Holding.Add(("v0.1.1660", "f1f1f1f1"));

        await Keep(repos, [], new HashSet<string>(), null, [49, 50]);

        Assert.Contains("Story: nsail#50.", Assert.Single(home.Opened).Body);
    }

    // With no pin PR open a pass offers the pinned repository's newest version, and asks for it once: the passes
    // after it send nothing until a pin PR was open again.
    [Fact]
    public async Task WithNoPinPrOpenAPassOffersTheNewestVersionAndAsksOnce()
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660");
        var asked = new HashSet<string>();

        await Keep(repos, [], asked);
        await Keep(repos, [], asked);

        Assert.Equal(("stack/v0.1.1660", "Directory.Build.props", string.Format(System.Globalization.CultureInfo.InvariantCulture, Pin, "0.1.1660")), Assert.Single(home.Committed));
        Assert.Equal("stack: v0.1.1660", Assert.Single(home.Opened).Title);
        Assert.Equal(1, stack.Asked);

        await Keep(repos, OpenPin(), asked);
        await Keep(repos, [], asked);

        Assert.Equal(2, stack.Asked);
    }

    // A version that ever had a PR — merged, closed on its red build, or closed by a person — is not offered
    // again; nor is one the pin already stands at.
    [Theory]
    [InlineData("0.1.1650", true)]
    [InlineData("0.1.1660", false)]
    public async Task AVersionThatHadItsPrOrThatThePinStandsAtIsNotOffered(string mainPin, bool closed)
    {
        var (repos, home, stack) = Offering(mainPin, "v0.1.1660");
        if (closed) home.Shut.Add(new PrRef(4700, "stack: v0.1.1660", "stack/v0.1.1660", null, "acme/app"));
        var asked = new HashSet<string>();

        await Keep(repos, [], asked);
        await Keep(repos, [], asked);

        Assert.Empty(home.Committed);
        Assert.Empty(home.Opened);
        Assert.Equal(1, stack.Asked);
    }

    // A pin held on its red tests, its story built by nobody, waits for a newer version: the one the releases did
    // not offer is offered in its place, once, and the newest is asked for on every pass, a release that finds a
    // held pin offering nothing.
    [Fact]
    public async Task AHeldPinNobodyBuildsIsSupersededByANewerVersionWheneverItComes()
    {
        var (repos, home, stack) = Offering("0.1.1650", $"v{Version}", open: Pr);
        var asked = new HashSet<string>();

        await Keep(repos, OpenPin(held: 77), asked);
        await Keep(repos, OpenPin(held: 77), asked);

        Assert.Equal(2, stack.Asked);
        Assert.Empty(home.Opened);

        stack.Tagged = "v0.1.1660";
        await Keep(repos, OpenPin(held: 77), asked);
        await Keep(repos, OpenPin(held: 77), asked);

        Assert.Equal(4, stack.Asked);
        Assert.Equal("stack/v0.1.1660", Assert.Single(home.Opened).Branch);
        Assert.Equal(Pr, Assert.Single(home.Closed).Pr);
    }

    // The story a held pin's red tests went to decides: built — in a column it is built in with nothing it waits
    // for, held by a job, or with a PR open onto the pin's branch — the pin stands and nothing is asked; waiting,
    // or gone, the newest version takes the pin's place.
    [Theory]
    [InlineData(Stages.InProgress, null, false, true)]
    [InlineData(Stages.Review, null, false, true)]
    [InlineData(Stages.Ready, Labels.Claimed, false, true)]
    [InlineData(Stages.Ready, null, true, true)]
    [InlineData(null, null, true, true)]
    [InlineData(Stages.Ready, null, false, false)]
    [InlineData(Stages.Backlog, null, false, false)]
    [InlineData(Stages.InProgress, Labels.Blocked, false, false)]
    [InlineData(Stages.InProgress, Labels.Stalled, false, false)]
    [InlineData(Stages.Review, Labels.Ruling, false, false)]
    [InlineData(Stages.InProgress, "blocker", false, false)]
    [InlineData(null, null, false, false)]
    public async Task AHeldPinStandsWhileItsStoryIsBeingBuilt(string? stage, string? label, bool based, bool built)
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660", open: Pr);
        string[] labels = label is null or "blocker" ? [] : [label];
        Issue[] issues = stage is null ? [] : [Story(77, stage, label == "blocker" ? [9] : null, labels)];
        var open = new[] { OpenPin(held: 77)[0] with { Based = based } };

        await Keep(repos, open, new HashSet<string>(), null, null, issues);

        Assert.Equal(built ? 0 : 1, stack.Asked);
        Assert.Equal(built ? [] : ["stack/v0.1.1660"], home.Opened.Select(o => o.Branch));
        Assert.Equal(built ? [] : [Pr], home.Closed.Select(c => c.Pr));
    }

    // A pin the code host holds at another head than the pass read is not the one the pass weighed: it stands.
    [Fact]
    public async Task APinThatMovedSinceThePassReadItIsNotSuperseded()
    {
        var (repos, home, _) = Offering("0.1.1650", "v0.1.1660", open: Pr);
        home.Heads[Pr] = "0d0d0d0d0d0d0d0d";

        await Keep(repos, OpenPin(held: 77), new HashSet<string>());

        Assert.Empty(home.Opened);
        Assert.Empty(home.Closed);
    }

    // A failed release's fix supersedes a held pin too, its story being built. The story's PR, open onto the
    // branch of the pin that is gone, is moved onto the newest open pin's by the pass that reads it so — once,
    // however many passes read the same — and with no pin PR open it stays where it is.
    [Fact]
    public async Task APrOpenOntoAPinThatIsGoneIsMovedOntoTheNewestOpenPin()
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660", open: Pr);
        stack.Merges[50] = new Merge("f1f1f1f1", DateTimeOffset.UtcNow.AddHours(-1));
        stack.Holding.Add(("v0.1.1660", "f1f1f1f1"));
        var asked = new HashSet<string>();

        await Keep(repos, [OpenPin(held: 77)[0] with { Based = true }], asked, null, [50], Story(77, Stages.Review));

        Assert.Equal("stack/v0.1.1660", Assert.Single(home.Opened).Branch);
        Assert.Equal(Pr, Assert.Single(home.Closed).Pr);
        Assert.Empty(home.Bases);

        (int, string)[] orphans = [(4900, "acme/stack")];
        await Keep(repos, [], orphans, asked);
        Assert.Empty(home.Bases);

        PinBump[] newer = [new PinBump(4811, Sha, "0.1.1658", null) { Repository = "acme/stack" }, new PinBump(4812, Sha, "0.1.1660", null) { Repository = "acme/stack" }];
        await Keep(repos, newer, orphans, asked);
        home.Bases.Remove(4900, out var onto);
        await Keep(repos, newer, orphans, asked);

        Assert.Equal("stack/v0.1.1660", onto);
        Assert.Empty(home.Bases);
    }

    // The pass's read marks a pin with a PR open onto its branch, and lists a PR open onto the branch of a pin
    // PR that is not open.
    [Theory]
    [InlineData("stack/v0.1.1655", true, false)]
    [InlineData("stack/v0.1.1640", false, true)]
    [InlineData("release/1.4", false, false)]
    [InlineData(null, false, false)]
    public async Task ThePassReadsThePrsOpenOntoAPinsBranch(string? onto, bool based, bool orphan)
    {
        var (repos, home, _) = Offering("0.1.1650", null, open: Pr);
        home.Open.Add(new PrRef(4900, "tidy", "chore/tidy", null, "acme/app"));
        if (onto is not null) home.Bases[4900] = onto;
        var bumps = new List<PinBump>();
        var orphans = new List<(int Pr, string Repository)>();

        await new SnapshotReader(new MemoryBoard(), repos, null!, Options()).ReadPrs(home, Main, CancellationToken.None, bumps, orphans: orphans);

        Assert.Equal(based, Assert.Single(bumps).Based);
        Assert.Equal(orphan ? [(4900, "acme/stack")] : [], orphans);
    }

    const string Fixed = "<Project><PropertyGroup><NSailStackVersion>{0}</NSailStackVersion><Fixed /></PropertyGroup></Project>";

    static string At(string file, string version)
    {
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, file, version);
    }

    // What a story's PR merged into a pin's branch goes with the pin that supersedes it: the new branch is cut at
    // the older one's head, the pin's commit on top, and its PR says where it starts. A pin whose branch holds its
    // own commit alone is superseded from the default branch. The pass's offer and a release's alike.
    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task ThePinThatSupersedesCarriesWhatWasMergedIntoTheOlderPinsBranch(int commits, bool release)
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660", open: Pr);
        home.Commits[Pr] = commits;
        home.Files[Sha] = At(Fixed, Version);

        if (release) await PinOffers.Open(repos, stack, "0.1.1660", null, AsARelease(repos), new HarnessTexts(), "nsail", CancellationToken.None);
        else await Keep(repos, OpenPin(held: 77), new HashSet<string>());

        var carried = commits > 1;
        Assert.Equal(("stack/v0.1.1660", "Directory.Build.props", At(carried ? Fixed : Pin, "0.1.1660")), Assert.Single(home.Committed));
        Assert.Equal(carried ? Sha : null, home.CutAt.GetValueOrDefault("stack/v0.1.1660"));
        Assert.Equal(carried, Assert.Single(home.Opened).Body.Contains($"It starts at `stack/v{Version}` (#{Pr}) and carries what was merged there.", StringComparison.Ordinal));
        Assert.Equal(Pr, Assert.Single(home.Closed).Pr);
        Assert.Empty(home.Said);
    }

    // With several older pins open the new one starts at the newest that holds merged work. One whose branch holds
    // its own commit alone is closed with it; another that holds merged work stays open and is told, never closed
    // over work the new pin does not carry.
    [Fact]
    public async Task OfSeveralOlderPinsTheNewestWithMergedWorkIsCarriedAndAnotherWithWorkStaysOpen()
    {
        var (repos, home, stack) = Offering("0.1.1650", null);
        (int Number, string Version, int Commits, string Head)[] older = [(4801, "0.1.1653", 2, "a1a1a1a1"), (4802, "0.1.1657", 3, "b2b2b2b2"), (4803, "0.1.1658", 1, "c3c3c3c3")];
        foreach (var o in older)
        {
            home.Open.Add(new PrRef(o.Number, $"stack: v{o.Version}", $"stack/v{o.Version}", null, "acme/app"));
            home.Commits[o.Number] = o.Commits;
            home.Heads[o.Number] = o.Head;
            home.Files[o.Head] = At(Fixed, o.Version);
        }

        var offer = await PinOffers.Open(repos, stack, "0.1.1660", null, _ => Task.FromResult<string?>(null), new HarnessTexts(), "nsail", CancellationToken.None);

        Assert.Equal("opened PR #101: the pin from 0.1.1650 to 0.1.1660, on what was merged into stack/v0.1.1657 (#4802); #4801 stays open, its merged work not carried", offer.Said);
        Assert.Equal("b2b2b2b2", home.CutAt["stack/v0.1.1660"]);
        Assert.Equal([4802, 4803], home.Closed.Select(c => c.Pr).Order());
        Assert.Equal([4801], home.Open.Select(p => p.Number));
        var told = Assert.Single(home.Said);
        Assert.Equal(4801, told.Pr);
        Assert.StartsWith("The pin to `v0.1.1660` (#101) does not carry what was merged here: this PR stays open.", told.Body);
    }

    // A merge into the older pin's branch while the new one was being opened is not in it: that PR stays open.
    [Fact]
    public async Task AnOlderPinWhoseBranchMovedWhileItWasSupersededStaysOpen()
    {
        var (repos, home, stack) = Offering("0.1.1650", null, open: Pr);
        home.MovesTo[Pr] = "0e0e0e0e0e0e0e0e";

        var offer = await PinOffers.Open(repos, stack, "0.1.1660", null, AsARelease(repos), new HarnessTexts(), "nsail", CancellationToken.None);

        Assert.Equal(101, offer.Pr);
        Assert.Contains($"#{Pr} stays open, its merged work not carried", offer.Said);
        Assert.Empty(home.Closed);
        Assert.Equal(Pr, Assert.Single(home.Said).Pr);
    }

    // Merged work that cannot be carried — the pin is not where the older branch's file should hold it — opens
    // nothing and closes nothing, and the offer says so.
    [Fact]
    public async Task MergedWorkThatCannotBeCarriedLeavesTheOlderPinOpen()
    {
        var (repos, home, stack) = Offering("0.1.1650", null, open: Pr);
        home.Commits[Pr] = 2;
        home.Files[Sha] = "<Project />";

        var offer = await PinOffers.Open(repos, stack, "0.1.1660", null, AsARelease(repos), new HarnessTexts(), "nsail", CancellationToken.None);

        Assert.True(offer.Failed);
        Assert.Contains($"on stack/v{Version} (#{Pr}) holds no pin matching", offer.Said);
        Assert.Contains("its merged work is not carried, no PR for 0.1.1660", offer.Said);
        Assert.Empty(home.Committed);
        Assert.Empty(home.Opened);
        Assert.Empty(home.Closed);
    }

    // A branch left with no PR is said once, and nothing is sent after it.
    [Fact]
    public async Task ABranchLeftWithNoPrIsNotCommittedOver()
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660");
        home.Left.Add("stack/v0.1.1660");
        var asked = new HashSet<string>();

        await Keep(repos, [], asked);
        await Keep(repos, [], asked);

        Assert.Empty(home.Committed);
        Assert.Empty(home.Opened);
        Assert.Equal(1, stack.Asked);
    }

    // A pass with a pin PR open asks the pinned repository nothing.
    [Fact]
    public async Task APassWithAPinPrOpenAsksNothing()
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660", open: Pr);

        await Keep(repos, OpenPin(), new HashSet<string>());

        Assert.Equal(0, stack.Asked);
        Assert.Empty(home.Opened);
        Assert.Empty(home.Closed);
    }

    // The offer is one harness's at a time: a pass that finds the lock taken offers nothing and asks again on the next.
    [Fact]
    public async Task APassThatFindsTheOffersLockTakenLeavesItToTheNext()
    {
        var (repos, home, _) = Offering("0.1.1650", "v0.1.1660");
        var asked = new HashSet<string>();

        await Keep(repos, [], asked, new PinLocks(PinOffers.Lock));
        Assert.Empty(home.Opened);

        await Keep(repos, [], asked);
        Assert.Single(home.Opened);
    }

    // A failed release's fix, merged in the pinned repository and released in a version newer than the open pin's:
    // that version is offered at once, naming the story, and the open pin is closed in its favour — under test or
    // not. An open pin that carries the fix is left alone.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedReleasesFixInANewerVersionSupersedesTheOpenPin(bool carried)
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660", open: Pr);
        stack.Merges[50] = new Merge("f1f1f1f1", DateTimeOffset.UtcNow.AddHours(-1));
        stack.Holding.Add(("v0.1.1660", "f1f1f1f1"));
        if (carried) stack.Holding.Add(($"v{Version}", "f1f1f1f1"));
        var asked = new HashSet<string>();

        await Keep(repos, OpenPin(), asked, new PinLocks(PinOffers.LockOf(Pr)), [50]);
        await Keep(repos, OpenPin(), asked, new PinLocks(PinOffers.LockOf(Pr)), [50]);

        if (carried)
        {
            Assert.Empty(home.Opened);
            Assert.Empty(home.Closed);
            return;
        }
        var opened = Assert.Single(home.Opened);
        Assert.Equal("stack/v0.1.1660", opened.Branch);
        Assert.Contains("Story: nsail#50.", opened.Body);
        Assert.Equal(Pr, Assert.Single(home.Closed).Pr);
    }

    // A fix no version holds yet jumps nothing: the open pin goes on.
    [Fact]
    public async Task AFailedReleasesFixNotReleasedYetLeavesTheOpenPin()
    {
        var (repos, home, stack) = Offering("0.1.1650", "v0.1.1660", open: Pr);
        stack.Merges[50] = new Merge("f1f1f1f1", DateTimeOffset.UtcNow.AddHours(-1));

        await Keep(repos, OpenPin(), new HashSet<string>(), null, [50]);

        Assert.Empty(home.Opened);
        Assert.Empty(home.Closed);
    }
}
