// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A Gated repository's story PRs go the default one's way: gated by the harness, read by its reviewer
// and landed by it, each job on that repository's own PR, thread and status.
public class GatedRepositoryTests : IDisposable
{
    const int Pr = 618;
    const string Sha = "5f0c1a2bcccccccc";
    const string StackMain = "5ac0ffee00000000";

    static readonly PlannerOptions Gated = new(Gate: true) { Gated = new HashSet<string> { Fixture.Stack } };

    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-gated-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    static List<string> Lines(Fixture f, PlannerOptions options)
    {
        return SampleWorkers.Plan(f.Build(), options).Items.Select(i => i.ToString()).ToList();
    }

    [Fact]
    public void AnUngatedHeadInAGatedRepositoryIsGatedByTheHarnessOnItsOwnRepository()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Pending, repo: Fixture.Stack).Build(), Gated);

        var gate = Assert.Single(plan.Items);
        Assert.Equal("gate framework PR #10 (story #1)", gate.ToString());
        Assert.Equal(Fixture.Stack, gate.PrRepo);
    }

    [Fact]
    public void AGreenHeadInAGatedRepositoryIsReadByTheHarnessAndARedOneIsARoundOnItsGate()
    {
        var read = SampleWorkers.Plan(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Green, repo: Fixture.Stack, gate: CiState.Green).Build(), Gated);
        Assert.Equal("review framework PR #10 (story #1)", Assert.Single(read.Items).ToString());
        Assert.Equal(Fixture.Stack, read.Items[0].PrRepo);

        Assert.Equal(["dev #1 (round (framework PR #10: gate red))"],
            Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Red, repo: Fixture.Stack, gate: CiState.Red), Gated));
    }

    // A number is only its repository's: a job on the default repository's #10 holds back no other #10.
    [Fact]
    public void AJobOnAPrHoldsBackNoPrOfTheSameNumberInAnotherRepository()
    {
        Assert.Equal(["review framework PR #10 (story #2)"],
            Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, gate: CiState.Pending).Story(2, "In-Progress").Pr(2, 10, CiState.Green, repo: Fixture.Stack, gate: CiState.Green).Flying(reviewPrs: [10]), Gated));
        Assert.Equal(["review PR #10 (story #1)"],
            Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, gate: CiState.Green).Story(2, "In-Progress").Pr(2, 10, CiState.Pending, repo: Fixture.Stack, gate: CiState.Pending).FlyingElsewhere(Fixture.Stack, 10), Gated));
    }

    // Not Gated: its own CI judges it and its own review reads it.
    [Fact]
    public void AGreenHeadInARepositoryNotGatedIsLeftToItsOwnReview()
    {
        Assert.Empty(Lines(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Green, repo: Fixture.Stack), new PlannerOptions(Gate: true)));
        Assert.Equal("elsewhere", WorkerPlanner.StateOf(new StoryPr(1, 10, Sha, CiState.Green, Fixture.Stack, null, null), new Fixture().Build(), new PlannerOptions(Gate: true)));
        Assert.Equal("ungated", WorkerPlanner.StateOf(new StoryPr(1, 10, Sha, CiState.Pending, Fixture.Stack, null, null), new Fixture().Build(), Gated));
    }

    static HarnessOptions Options(bool gated)
    {
        return new HarnessOptions
        {
            Repositories =
            [
                new RepositoryOptions { Name = Fixture.Repo },
                new RepositoryOptions { Name = Fixture.Stack, BranchPrefix = "stack", Label = "area:stack", Gated = gated, Build = gated ? new BuildOptions { Solution = "NSail.sln" } : null },
            ],
            Seats = { ["vigia"] = new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "review" } },
            Workers =
            {
                ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45 },
                ["review"] = new WorkerOptions { Type = "Review", Seat = "vigia" },
            },
        };
    }

    // The pass reads a Gated repository's thread for its gate's verdict and its reviewer's word, and
    // queues its heads; its code host's own CI decides nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheReadTakesAGatedRepositorysVerdictFromItsThread(bool gated)
    {
        var open = new OpenPr(Pr, "app#8: the gate", "stack/app-8", Sha, CiState.Pending, Fixture.Stack, "now", HeadRepo: Fixture.Stack);
        var framework = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => Fixture.Stack,
            ["get_DefaultBranch"] = _ => "main",
            ["OpenPrs"] = _ => Task.FromResult<IReadOnlyList<OpenPr>>([open]),
            ["Head"] = _ => Task.FromResult(StackMain),
            ["Login"] = _ => Task.FromResult("harness"),
            ["Thread"] = _ => Task.FromResult<IReadOnlyList<PrNote>>([new PrNote(DateTimeOffset.UtcNow, $"**Gate** green\n{Markers.Gate(true, Sha, StackMain)}", "harness")]),
        });
        var home = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>> { ["get_Name"] = _ => Fixture.Repo });
        var options = Options(gated);
        var repos = new RepositorySet([(home, options.Repositories[0]), (framework, options.Repositories[1])]);

        var read = Assert.Single(await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadPrs(framework, "homemain", CancellationToken.None));

        Assert.Equal(gated ? CiState.Green : null, read.Gate);
        Assert.Equal(gated, read.Queued);
    }

    [Fact]
    public void AGatedRepositoryWithNoBuildFailsTheStart()
    {
        var options = Options(gated: true);
        options.Board.Provider = "GitHub";
        options.Repositories[1].Build = null;

        var e = Assert.Throws<InvalidOperationException>(options.Validate);
        Assert.Contains($"{Fixture.Stack} is Gated and names no Build", e.Message);
    }

    // A repository with a thread, statuses and merges of its own, under its own name.
    sealed class Repo(string name, string remote) : DevJobRunTests.FileRepository(remote)
    {
        public override string Name => name;

        public List<PrNote> Before { get; } = [];

        public List<(string Sha, string State)> Statuses { get; } = [];

        public List<int> Merges { get; } = [];

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, "app#8: the gate", true, "stack/app-8", Sha, false));
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Before, .. Said.Where(s => s.Pr == pr).Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "harness"))]);
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, state));
            return Task.CompletedTask;
        }

        public override Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            Merges.Add(pr);
            return Task.CompletedTask;
        }
    }

    (JobContext Ctx, Repo Home, Repo Framework, MemoryBoard Board) Context()
    {
        Directory.CreateDirectory(_root);
        var options = Options(gated: true);
        options.WorkRoot = Path.Combine(_root, "work");
        // No Build is given the job: what it would build with is the repository's, never asked here.
        options.Repositories[1].Build = null;
        var home = new Repo(Fixture.Repo, Path.Combine(_root, "app.git"));
        var framework = new Repo(Fixture.Stack, Path.Combine(_root, "framework.git"));
        var board = new MemoryBoard();
        board.Add(8, "the gate", stage: Stages.InProgress, labels: [Labels.Claimed]);
        var ctx = new JobContext(board, new RepositorySet([(home, options.Repositories[0]), (framework, options.Repositories[1])]), new Dictionary<string, Workspace>(),
            new DevJobRunTests.NoSeat(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1))
        {
            Pressure = new FixedPressure(null),
        };
        return (ctx, home, framework, board);
    }

    [Fact]
    public async Task TheGatesVerdictGoesOnTheGatedRepositorysPrAndStatus()
    {
        var (ctx, home, framework, _) = Context();
        var job = new GateJob(new WorkItem(WorkKind.Gate, 8, Pr, "gate", "no gate at this head", PrRepo: Fixture.Stack, Worker: "verify-pr"), ctx);

        var outcome = await job.Judge(Pr, Sha, StackMain, "/w/slots-framework/slot-1", new ShellResult(1, "  Failed NSail.Messaging.Tests.One [5 ms]\n", TimedOut: false), new DevJobRunTests.Lines().CreateLogger("t"), CancellationToken.None);

        Assert.True(outcome.Failed);
        Assert.Equal(CiState.Red, Markers.VerdictAt(framework.Said.Select(s => s.Body), Sha));
        Assert.Equal([(Sha, "failure")], framework.Statuses);
        Assert.Empty(home.Said);
        Assert.Empty(home.Statuses);
    }

    [Fact]
    public async Task AGateReadsTheGatedRepositorysPrAndStandsDownOnItsVerdict()
    {
        var (ctx, home, framework, _) = Context();
        framework.Before.Add(new PrNote(DateTimeOffset.UtcNow, Markers.Gate(true, Sha, StackMain), "harness"));
        var job = new GateJob(new WorkItem(WorkKind.Gate, 8, Pr, "gate", "no gate at this head", PrRepo: Fixture.Stack, Worker: "verify-pr"), ctx);

        var outcome = await job.Run(1, Path.Combine(_root, "gate.log"), CancellationToken.None);

        Assert.True(outcome.Idle);
        Assert.StartsWith("green at 5f0c1a2b already", outcome.Summary);
        Assert.Empty(home.Said);
    }

    [Fact]
    public async Task AnApprovedGreenHeadOfAGatedRepositoryLandsThere()
    {
        var (ctx, home, framework, board) = Context();
        framework.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-1), Markers.Gate(true, Sha, StackMain), "harness"));
        framework.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddMinutes(-30), $"All good.\n\n{ctx.Markers.Review("approved", Sha)}", "harness"));
        var job = new ReviewJob(new WorkItem(WorkKind.Review, 8, Pr, "review", WorkerPlanner.Lands, PrRepo: Fixture.Stack, Worker: "review"), ctx, new JobHistory(Path.Combine(_root, "history")));

        var outcome = await job.Run(1, Path.Combine(_root, "review.log"), CancellationToken.None);

        Assert.Equal("Clean", outcome.Event);
        Assert.Equal([Pr], framework.Merges);
        Assert.Empty(home.Merges);
        Assert.Contains($"PR #{Pr}", Assert.Single(board.Cards[8].Comments).Body);
    }

    // The machine that lands it need not run the gate that judged it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMachineWithItsGateOffLandsAnApprovedHeadByAnothersGreen(bool home)
    {
        var (ctx, own, framework, _) = Context();
        ctx.Options.Workers["verify-pr"].Enabled = false;
        var repo = home ? own : framework;
        repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddHours(-1), Markers.Gate(true, Sha, StackMain), "harness"));
        repo.Before.Add(new PrNote(DateTimeOffset.UtcNow.AddMinutes(-30), $"All good.\n\n{ctx.Markers.Review("approved", Sha)}", "harness"));
        var job = new ReviewJob(new WorkItem(WorkKind.Review, 8, Pr, "review", WorkerPlanner.Lands, PrRepo: home ? null : Fixture.Stack, Worker: "review"), ctx, new JobHistory(Path.Combine(_root, "history")));

        await job.Run(1, Path.Combine(_root, "review.log"), CancellationToken.None);

        Assert.Equal([Pr], repo.Merges);
    }

    [Fact]
    public void AJobsMetricNamesTheRepositoryItsPrIsIn()
    {
        var (ctx, _, _, _) = Context();

        Assert.Equal(Fixture.Stack, ctx.RepoOf(new WorkItem(WorkKind.Gate, 8, Pr, "gate", "x", PrRepo: Fixture.Stack)).Name);
        Assert.Equal(Fixture.Repo, ctx.RepoOf(new WorkItem(WorkKind.Gate, 8, Pr, "gate", "x")).Name);
    }
}
