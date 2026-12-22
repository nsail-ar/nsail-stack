// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A red fix's cut needs a check, and the check's green stands where the cut cannot go: the cut asks
// for the check on main's head, the loop runs it under the andon, and the cut goes once it has spoken.
public sealed class AwaitedCheckTests : IDisposable
{
    const string ShopRed = "Regression red on main (Shop)";

    static readonly IReadOnlyList<Worker> Workers = Worker.Compile(Load());

    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-awaited-" + Guid.NewGuid().ToString("N"));

    string Remote => Path.Combine(_root, "remote.git");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    // The sample workers with a check beside them, which Shop's cut needs.
    static HarnessOptions Load()
    {
        var o = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "harness-settings.json"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Harness:Repositories:0:Build:Integration:0"] = "Acme.Data.Testing",
                ["Harness:Workers:integration:Type"] = "Release",
                ["Harness:Workers:integration:Product"] = "Integration",
                ["Harness:Workers:integration:Integration"] = "true",
                ["Harness:Workers:integration:When:Schedule:Start"] = "0 2 * * *",
                ["Harness:Workers:release-shop:Needs"] = "Integration",
            }).Build()
            .GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        foreach (var w in o.Workers.Values.Where(w => !w.Enabled)) w.Enabled = true;
        return o;
    }

    static StatusMark Mark(string context, string sha, int minute, bool ok = true)
    {
        return new StatusMark(sha, context, ok, DateTimeOffset.UnixEpoch.AddMinutes(minute));
    }

    static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);

    [Fact]
    public void AnAskedCheckRunsAndTheCutThatAskedWaits()
    {
        ReleaseCandidate[] fixes = [new(7, "release-shop.yml", "fix")];
        StatusMark[] marks = [Mark(Markers.AskedContext("integration"), "head", 20), Mark(Markers.SuiteContext("integration"), "old", 10)];

        var (checks, waiting) = HarnessLoop.AwaitedChecks(fixes, Workers, marks, Now);

        Assert.Equal(["suite:integration"], checks);
        Assert.Equal([7], waiting);
    }

    [Fact]
    public void ACheckThatSpokeSinceTheAskIsNotAwaited()
    {
        ReleaseCandidate[] fixes = [new(7, "release-shop.yml", "fix")];
        StatusMark[] green = [Mark(Markers.SuiteContext("integration"), "head", 30), Mark(Markers.AskedContext("integration"), "head", 20)];
        StatusMark[] red = [Mark(Markers.SuiteContext("integration"), "head", 30, ok: false), Mark(Markers.AskedContext("integration"), "head", 20)];

        Assert.Equal(([], []), Sets(HarnessLoop.AwaitedChecks(fixes, Workers, green, Now)));
        Assert.Equal(([], []), Sets(HarnessLoop.AwaitedChecks(fixes, Workers, red, Now)));
        Assert.Equal(([], []), Sets(HarnessLoop.AwaitedChecks(fixes, Workers, [], Now)));
    }

    [Fact]
    public void AnAskWithNoFixWaitingOrOfACutThatNeedsNothingAsksForNothing()
    {
        StatusMark[] marks = [Mark(Markers.AskedContext("integration"), "head", 20)];

        Assert.Equal(([], []), Sets(HarnessLoop.AwaitedChecks([], Workers, marks, Now)));
        Assert.Equal(([], []), Sets(HarnessLoop.AwaitedChecks([new(7, "release-clinic.yml", "fix")], Workers, marks, Now)));
    }

    [Fact]
    public void ACheckAnotherHarnessRunsIsNotStartedAgainAndTheCutStillWaits()
    {
        ReleaseCandidate[] fixes = [new(7, "release-shop.yml", "fix")];
        StatusMark[] marks =
        [
            new("head", Markers.HeldContext("integration"), false, Now.AddMinutes(-1)),
            Mark(Markers.AskedContext("integration"), "head", 20),
        ];

        var (checks, waiting) = HarnessLoop.AwaitedChecks(fixes, Workers, marks, Now);

        Assert.Empty(checks);
        Assert.Equal([7], waiting);
    }

    static (string[], int[]) Sets((IReadOnlySet<string> Checks, IReadOnlySet<int> Waiting) answer)
    {
        return ([.. answer.Checks], [.. answer.Waiting]);
    }

    [Fact]
    public void TheAwaitedCheckIsTheReleasesOwnUnderTheAndon()
    {
        var board = new Fixture().Story(1, "Merged", title: ShopRed).Story(2, "Ready", "p1").Build() with { AwaitedChecks = new HashSet<string> { "suite:integration" } };

        var plan = WorkerPlanner.Make(board, Workers, new PlannerOptions(Gate: true));

        var check = Assert.Single(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Equal("integration", check.Product);
        Assert.Equal(WorkerPlanner.AwaitedCheck, check.Why);
        Assert.Null(check.Story);
        Assert.Equal(ReleaseAndon.Tier, check.Tier);
        Assert.Contains(plan.Items, i => i.Story == 2 && i.Tier != ReleaseAndon.Tier);
    }

    [Fact]
    public void WithNothingAwaitedTheCheckWaitsForItsSchedule()
    {
        var plan = WorkerPlanner.Make(new Fixture().Story(1, "Merged", title: ShopRed).Release(1).Build(), Workers, new PlannerOptions(Gate: true));

        var cut = Assert.Single(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Equal("shop", cut.Product);
        Assert.Equal(1, cut.Story);
    }

    // Marks as given; every status written is kept.
    sealed class Marked(string remote, IReadOnlyList<StatusMark> marks) : DevJobRunTests.FileRepository(remote), IRepository
    {
        public List<(string Sha, string Context)> Written { get; } = [];

        public new Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Written.Add((sha, context));
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            return Task.FromResult(marks);
        }

        public new Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<Release>>([]);
        }

        public List<string> Dispatched { get; } = [];

        public new Task Dispatch(string workflow, object inputs, CancellationToken ct = default)
        {
            Dispatched.Add(workflow);
            return Task.CompletedTask;
        }
    }

    async Task<string> Commit(string seed, string message)
    {
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", message);
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:main");
        return (await Shell.Git(seed, "rev-parse", "HEAD")).Trim();
    }

    async Task<(JobOutcome Outcome, Marked Repo, string Head)> Cut(Func<string, string, string, IReadOnlyList<StatusMark>> marks, bool fixIsOld = false)
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        var first = await Commit(seed, "first");
        var green = await Commit(seed, "where the check stood green");
        var head = await Commit(seed, "the fix");
        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["release"] = new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml", Paths = "shop.paths", Needs = "Integration" } },
        };
        var repo = new Marked(Remote, marks(first, green, head));
        var board = new MemoryBoard();
        board.Add(7, ShopRed);
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var job = new ReleaseJob(new WorkItem(WorkKind.Release, 7, null, "release", "the red fix #7 merged", "release-shop.yml", fixIsOld ? first : head, Worker: "release", ProductName: "Shop"), ctx);
        return (await job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None), repo, head);
    }

    [Fact]
    public async Task ARedFixWhoseCheckStandsGreenBehindItAsksForTheCheckOnMainsHead()
    {
        var (outcome, repo, head) = await Cut((_, green, _) => [Mark(Markers.SuiteContext("integration"), green, 10)]);

        Assert.True(outcome.Idle);
        Assert.Contains("asked for its verdict on main's head", outcome.Summary);
        Assert.Contains((head, Markers.AskedContext("integration")), repo.Written);
    }

    [Fact]
    public async Task ARedFixWhoseSuiteAlreadyWentRedWhereTheCheckStandsAsksToo()
    {
        var (outcome, repo, head) = await Cut(
            (_, green, _) => [Mark(Markers.SuiteContext("integration"), green, 10), Mark(Markers.SuiteContext("shop"), green, 15, ok: false)], fixIsOld: true);

        Assert.Contains("asked for its verdict on main's head", outcome.Summary);
        Assert.Contains((head, Markers.AskedContext("integration")), repo.Written);
    }

    // A red fix's cut on the release branch opened where the check stood green, with the check red on
    // main's head since. The fix merged on the branch by PR #9 when fixOnBranch; the suite's command passes.
    async Task<(JobOutcome Outcome, Marked Repo, string Log)> BranchCut(bool fixOnBranch)
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Commit(seed, "first");
        var green = await Commit(seed, "where the check stood green");
        await Shell.Git(seed, "push", "-q", "origin", $"{green}:refs/heads/release/shop/20261215");
        var red = await Commit(seed, "main's red, not on the branch");
        if (fixOnBranch)
        {
            await Shell.Git(seed, "checkout", "-q", "--detach", green);
            await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "fix the shop's red (#9)");
            await Shell.Git(seed, "push", "-q", "origin", "HEAD:refs/heads/release/shop/20261215");
        }
        var command = Path.Combine(_root, "suite.sh");
        Executable.Write(command, "#!/bin/sh\nexit 0\n");
        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["release"] = new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml", Paths = "shop.paths", Needs = "Integration", Command = command } },
        };
        var repo = new Marked(Remote, [Mark(Markers.SuiteContext("integration"), red, 10, ok: false), Mark(Markers.SuiteContext("integration"), green, 5)]);
        repo.Merged.Add(new PrRef(9, "fix the shop's red", "story/nsail-7", DateTimeOffset.UnixEpoch, "acme/app"));
        var board = new MemoryBoard();
        board.Add(7, ShopRed, "Failed Acme.Shop.Tests.PriceRuleTests.KeepsItsRow");
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var job = new ReleaseJob(new WorkItem(WorkKind.Release, 7, null, "release", "the red fix #7 merged", "release-shop.yml", null, Worker: "release", ProductName: "Shop"), ctx);
        var log = Path.Combine(_root, "job.log");
        return (await job.Run(1, log, CancellationToken.None), repo, log);
    }

    [FactOn("linux")]
    public async Task ARedFixOnItsReleaseBranchIsCutThereWhileTheCheckIsRedOnMain()
    {
        var (outcome, repo, _) = await BranchCut(fixOnBranch: true);

        Assert.False(outcome.Idle, outcome.Summary);
        Assert.Contains("green on release/shop/20261215", outcome.Summary);
        Assert.Contains(repo.Written, m => m.Context == Markers.SuiteContext("shop"));
        Assert.Equal(["release-shop.yml"], repo.Dispatched);
    }

    [FactOn("linux")]
    public async Task ARedFixThatCannotGoOnItsBranchStillWaitsForTheChecksGreenAndLeavesTheRoundDue()
    {
        var (outcome, repo, log) = await BranchCut(fixOnBranch: false);

        Assert.True(outcome.Idle);
        Assert.Contains("cut waits for its green", outcome.Summary);
        Assert.DoesNotContain(repo.Written, m => m.Context == Markers.CutContext("shop"));
        Assert.Contains("the whole suite on main's head", await File.ReadAllTextAsync(log));
    }

    [Fact]
    public async Task ARedFixTheChecksGreenHoldsIsCutThere()
    {
        var (outcome, repo, _) = await Cut((_, green, _) => [Mark(Markers.SuiteContext("integration"), green, 10)], fixIsOld: true);

        Assert.DoesNotContain("asked", outcome.Summary);
        Assert.DoesNotContain(repo.Written, m => m.Context == Markers.AskedContext("integration"));
    }
}
