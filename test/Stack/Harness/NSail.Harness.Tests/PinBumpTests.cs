// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A pinned repository's release moves the pin by a PR the gate judges, every browser suite included:
// green lands with no read, a red of its tests waits open for the story built on its branch, any other
// red is closed and goes to the story that owns the adaptation, and main stays as green as it was.
public class PinBumpTests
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
    sealed class BumpRepo(string mainPin, bool conflicting = false, string body = "Story: nsail#4787.", string name = "acme/app") : DevJobRunTests.FileRepository("unused")
    {
        public override string Name => name;

        public List<(int Pr, string Sha)> Merges { get; } = [];

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, $"stack: v{Version}", true, $"stack/v{Version}", Sha, conflicting, body));
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Said.Where(s => s.Pr == pr).Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "harness"))]);
        }

        public override Task<string?> FileAt(string path, string reference, CancellationToken ct = default)
        {
            return Task.FromResult<string?>(string.Format(System.Globalization.CultureInfo.InvariantCulture, Pin, mainPin));
        }

        public override Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            Merges.Add((pr, sha));
            return Task.CompletedTask;
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }
    }

    // The job a pass plans for the bump: no story, the PR alone. Its machine has no workspace, so a job
    // that would build throws.
    static GateJob Gate(BumpRepo repo, MemoryBoard board)
    {
        var ctx = Context(repo, board);
        return new GateJob(new WorkItem(WorkKind.Gate, null, Pr, "gate", $"pin to {Version}, no gate at this head", Worker: "verify-pr"), ctx);
    }

    static JobContext Context(BumpRepo repo, MemoryBoard board)
    {
        var options = Options();
        var repos = new RepositorySet([(repo, options.Repositories[0]), (new BumpRepo(Version, name: "acme/stack"), options.Repositories[1])]);
        return new JobContext(board, repos, new Dictionary<string, Workspace>(), new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1))
        {
            Pressure = new FixedPressure(null),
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
        Assert.Contains(plan.Notes, n => n.Contains("pin PR #12 (to 0.1.12) waits open on its red tests: #90"));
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
    public async Task APinThatNoLongerMergesIsClosed()
    {
        var repo = new BumpRepo("0.1.1650", conflicting: true);

        var outcome = await Run(Gate(repo, new MemoryBoard()));

        Assert.Single(repo.Closed);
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
}
