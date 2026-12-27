// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A Release worker rehearses its suite on main's head at its Rehearse firings and stops at the verdict;
// a rehearsal's red is the product's red story, fixed and judged on main, and a cut beside it ships the
// newest green with no suite.
public sealed class ReleaseRehearsalTests : IDisposable
{
    const string ShopRed = "Regression red on main (Shop)";
    const string Failing = "Acme.Shop.Tests.PriceTests.KeepsItsRow";

    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-rehearsal-" + Guid.NewGuid().ToString("N"));

    string Remote => Path.Combine(_root, "remote.git");
    string Seed => Path.Combine(_root, "seed");
    string Ran => Path.Combine(_root, "ran");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    // Marks as given; every status written and every dispatch is kept.
    sealed class Marked(string remote) : DevJobRunTests.FileRepository(remote), IRepository
    {
        public IReadOnlyList<StatusMark> Marks { get; set; } = [];

        public List<(string Sha, string Context, string State)> Written { get; } = [];

        public new Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Written.Add((sha, context, state));
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            return Task.FromResult(Marks);
        }

        public Release? Newest { get; set; }

        public new Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<Release>>(Newest is { } newest ? [newest] : []);
        }

        // The red's own PR, open from when it answers one.
        public Func<OpenPr?> Fix { get; set; } = () => null;

        public override Task<IReadOnlyList<OpenPr>> OpenPrs(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<OpenPr>>(Fix() is { } pr ? [pr] : []);
        }

        // The red's own merge, from when it answers one; unset, Landed.
        public Func<Task<Merge?>>? Merging { get; set; }

        public new Task<Merge?> MergeOf(int story, CancellationToken ct = default)
        {
            return Merging is { } merging ? merging() : base.MergeOf(story, ct);
        }

        public List<string> Dispatched { get; } = [];

        public new Task Dispatch(string workflow, object inputs, CancellationToken ct = default)
        {
            Dispatched.Add(workflow);
            return Task.CompletedTask;
        }
    }

    async Task<string> Commit(string message, string? file = null)
    {
        if (file is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Seed, file))!);
            await File.WriteAllTextAsync(Path.Combine(Seed, file), message);
            await Shell.Git(Seed, "add", "-A");
        }
        await Shell.Git(Seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", message);
        await Shell.Git(Seed, "push", "-q", "origin", "HEAD:main");
        return (await Shell.Git(Seed, "rev-parse", "HEAD")).Trim();
    }

    // The remote with Shop's paths on main, its first commit back.
    async Task<string> Start()
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        await Shell.Git(_root, "clone", "-q", Remote, Seed);
        await File.WriteAllTextAsync(Path.Combine(Seed, "shop.paths"), "shop/\n");
        return await Commit("first", "shop/price.txt");
    }

    // Shop's release worker with a rehearsal schedule, its suite a command that writes its arguments to
    // `ran` and goes red, naming the failing test, while `red` exists; or, with a dotnet, the browser
    // project that dotnet runs; or the integration suite, as its builder answers.
    (JobContext Ctx, Marked Repo, MemoryBoard Board) Context(ILaneEnvironment? dotnet = null, IBuilder? integration = null)
    {
        var command = Path.Combine(_root, "suite.sh");
        Executable.Write(command, $"#!/bin/sh\necho \"$@\" >> '{Ran}'\nif [ -f '{Path.Combine(_root, "red")}' ]; then echo \"  Failed {Failing} [1 s]\"; exit 1; fi\nexit 0\n");
        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app", Build = dotnet is null ? null : new BuildOptions { Solution = "S.slnx" } }],
            RedLabels = ["p1"],
            Workers =
            {
                ["release"] = new WorkerOptions
                {
                    Type = "Release", Product = "Shop", Workflow = "release-shop.yml", Paths = "shop.paths", Command = dotnet is null && integration is null ? command : null, Integration = integration is not null,
                    Suite = dotnet is null ? null : "test/{Product}.E2E/{Product}.E2E.csproj",
                    When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 2 * * *" } },
                    Rehearse = new ScheduleCondition { Start = "0 */4 * * *" },
                },
            },
        };
        var repo = new Marked(Remote);
        var board = new MemoryBoard();
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new NoAgent(), options, dotnet is null ? [] : [dotnet], NullLoggerFactory.Instance, new BuildLeases(1))
        {
            Builder = integration ?? Builders.For(options.Repositories[0].Build, () => options.BuildNodes),
        };
        return (ctx, repo, board);
    }

    static WorkItem Rehearsal()
    {
        return new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.Rehearsal, "release-shop.yml", Worker: "release", ProductName: "Shop");
    }

    static WorkItem DaysCut()
    {
        return new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.DaysCut, "release-shop.yml", Worker: "release", ProductName: "Shop");
    }

    Task<JobOutcome> Run(JobContext ctx, WorkItem item)
    {
        return new ReleaseJob(item, ctx).Run(1, Path.Combine(_root, "job.log"), CancellationToken.None);
    }

    void Red()
    {
        File.WriteAllText(Path.Combine(_root, "red"), "");
    }

    async Task<string> RemoteRefs()
    {
        return await Shell.Git(_root, "ls-remote", Remote);
    }

    static StatusMark Mark(string sha, string context, bool ok = true)
    {
        return new StatusMark(sha, context, ok, DateTimeOffset.UtcNow.AddHours(-1));
    }

    static bool Holds(MemoryBoard board, int story, string text)
    {
        return board.Cards[story].Comments.Any(c => c.Body.Contains(text, StringComparison.Ordinal));
    }

    [FactOn("linux")]
    public async Task AGreenRehearsalLeavesTheSuitesVerdictOnMainsHeadAndShipsNothing()
    {
        await Start();
        var head = await Commit("a change to the shop", "shop/price.txt");
        var (ctx, repo, board) = Context();

        var outcome = await Run(ctx, Rehearsal());

        Assert.Equal($"rehearsal: suite green at {head[..8]}", outcome.Summary);
        Assert.Contains((head, Markers.SuiteContext("shop"), "success"), repo.Written);
        Assert.Contains((head, Markers.RehearsedContext("shop"), "success"), repo.Written);
        Assert.DoesNotContain(repo.Written, m => m.Context == Markers.CutContext("shop"));
        Assert.Empty(repo.Dispatched);
        Assert.Empty(board.Cards);
        var refs = await RemoteRefs();
        Assert.DoesNotContain("refs/heads/release/", refs);
        Assert.DoesNotContain("refs/tags/", refs);
    }

    [FactOn("linux")]
    public async Task ARedRehearsalFilesTheProductsRedStoryAsARehearsalsNamingTheHeadAndTheFailedTests()
    {
        await Start();
        var head = await Commit("a change to the shop", "shop/price.txt");
        var (ctx, repo, board) = Context();
        Red();

        var outcome = await Run(ctx, Rehearsal());

        Assert.True(outcome.Failed);
        Assert.Contains((head, Markers.SuiteContext("shop"), "failure"), repo.Written);
        Assert.DoesNotContain(repo.Written, m => m.Context == Markers.CutContext("shop"));
        Assert.Empty(repo.Dispatched);
        var card = Assert.Single(board.Cards).Value;
        Assert.Equal(ShopRed, card.Title);
        Assert.Equal(new HashSet<string> { "p1", Labels.Rehearsal }, card.Labels);
        Assert.Equal(Stages.Analyze, card.Stage);
        Assert.Contains(head, card.Body);
        Assert.Equal([Failing], ReleaseJob.FailedIn(card.Body));
        Assert.DoesNotContain("refs/heads/release/", await RemoteRefs());
    }

    // A builder whose integration suite its clock cuts with one project unfinished, counting its runs.
    public class OutOfTimeBuilder : DispatchProxy
    {
        public int Runs { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IBuilder.Integration)) throw new NotSupportedException();
            Runs++;
            return Task.FromResult(new ShellResult(-1, "Test run for /w/bin/Release/net11.0/Acme.Market.Tests.dll (.NETCoreApp,Version=v11.0)\n", TimedOut: true));
        }
    }

    [FactOn("linux")]
    public async Task ASuiteOutOfTimeFilesOneRedLeavesTheHeadRedAndIsNotRunAgainThere()
    {
        await Start();
        var head = await Commit("a change to the shop", "shop/price.txt");
        var builder = DispatchProxy.Create<IBuilder, OutOfTimeBuilder>();
        var (ctx, repo, board) = Context(integration: builder);

        var outcome = await Run(ctx, Rehearsal());

        Assert.True(outcome.Failed);
        Assert.Contains((head, Markers.SuiteContext("shop"), "failure"), repo.Written);
        Assert.Contains("**Started and not finished:** Acme.Market.Tests\n", Assert.Single(board.Cards).Value.Body);

        repo.Marks = [Mark(head, Markers.SuiteContext("shop"), ok: false)];
        var again = await Run(ctx, Rehearsal());

        Assert.True(again.Idle);
        Assert.Equal(1, ((OutOfTimeBuilder)(object)builder).Runs);
        Assert.Empty(Assert.Single(board.Cards).Value.Comments);
    }

    [FactOn("linux")]
    public async Task WithItsRedOpenARehearsalOfANewHeadStillRunsAndCommentsTheSameStory()
    {
        var first = await Start();
        var head = await Commit("another change to the shop", "shop/price.txt");
        var (ctx, repo, board) = Context();
        board.Add(5, ShopRed, stage: Stages.InProgress, labels: ["p1", Labels.Rehearsal]);
        repo.Marks = [Mark(first, Markers.SuiteContext("shop"), ok: false)];
        Red();

        await Run(ctx, Rehearsal());

        Assert.Single(board.Cards);
        Assert.True(Holds(board, 5, ReleaseJob.FailedMarker));
        Assert.True(Holds(board, 5, head));
    }

    [FactOn("linux")]
    public async Task AHeadTheSuiteAlreadyJudgedIsNotRehearsedAgain()
    {
        await Start();
        var head = await Commit("a change to the shop", "shop/price.txt");
        var (ctx, repo, _) = Context();
        repo.Marks = [Mark(head, Markers.SuiteContext("shop"), ok: false)];

        var outcome = await Run(ctx, Rehearsal());

        Assert.True(outcome.Idle);
        Assert.Equal($"the suite already went red at {head[..8]}", outcome.Summary);
        Assert.False(File.Exists(Ran));
        Assert.Contains((head, Markers.RehearsedContext("shop"), "success"), repo.Written);
    }

    [FactOn("linux")]
    public async Task NothingUnderThePathsSinceTheSuitesVerdictSkipsTheRehearsal()
    {
        var first = await Start();
        var head = await Commit("a change elsewhere", "docs/readme.md");
        var (ctx, repo, _) = Context();
        repo.Marks = [Mark(first, Markers.SuiteContext("shop"))];

        var outcome = await Run(ctx, Rehearsal());

        Assert.True(outcome.Idle);
        Assert.Equal($"nothing under shop.paths changed since the suite's verdict at {first[..8]}", outcome.Summary);
        Assert.False(File.Exists(Ran));
        Assert.Contains((head, Markers.RehearsedContext("shop"), "success"), repo.Written);
    }

    [FactOn("linux")]
    public async Task AFiringAlreadyRehearsedIsNotRehearsedTwice()
    {
        await Start();
        var head = await Commit("a change to the shop", "shop/price.txt");
        var (ctx, repo, _) = Context();
        repo.Marks = [new StatusMark(head, Markers.RehearsedContext("shop"), true, DateTimeOffset.UtcNow)];

        var outcome = await Run(ctx, Rehearsal());

        Assert.True(outcome.Idle);
        Assert.False(File.Exists(Ran));
    }

    [FactOn("linux")]
    public async Task ACutWithARehearsalsRedOpenRunsNoSuiteAndShipsTheNewestGreen()
    {
        var first = await Start();
        var head = await Commit("a change to the shop", "shop/price.txt");
        var (ctx, repo, board) = Context();
        board.Add(5, ShopRed, stage: Stages.Ready, labels: ["p1", Labels.Rehearsal]);
        repo.Marks = [Mark(head, Markers.SuiteContext("shop"), ok: false), Mark(first, Markers.SuiteContext("shop"))];

        var outcome = await Run(ctx, DaysCut());

        Assert.Equal($"Shop's rehearsal red #5 is open; release-shop.yml dispatched on the last green, {first[..8]}", outcome.Summary);
        Assert.Equal(["release-shop.yml"], repo.Dispatched);
        Assert.False(File.Exists(Ran));
        Assert.DoesNotContain("refs/heads/release/", await RemoteRefs());
        Assert.Contains((head, Markers.CutContext("shop"), "success"), repo.Written);
    }

    [FactOn("linux")]
    public async Task ACutWithACutsOwnRedOpenStillRunsItsSuiteOnItsBranch()
    {
        await Start();
        await Commit("a change to the shop", "shop/price.txt");
        var (ctx, _, board) = Context();
        board.Add(5, ShopRed, stage: Stages.Ready, labels: ["p1"]);

        var outcome = await Run(ctx, DaysCut());

        Assert.True(File.Exists(Ran));
        Assert.Contains("release-shop.yml dispatched", outcome.Summary);
        Assert.Contains("refs/heads/release/shop/", await RemoteRefs());
    }

    [FactOn("linux")]
    public async Task ACutOnAHeadARehearsalFoundGreenRunsNoSuiteAndShipsIt()
    {
        await Start();
        var head = await Commit("a change to the shop", "shop/price.txt");
        var (ctx, repo, _) = Context();
        repo.Marks = [Mark(head, Markers.SuiteContext("shop"))];

        var outcome = await Run(ctx, DaysCut());

        Assert.Equal($"suite green at {head[..8]} — release-shop.yml dispatched", outcome.Summary);
        Assert.False(File.Exists(Ran));
        Assert.Equal(["release-shop.yml"], repo.Dispatched);
    }

    // A rehearsal red's fix merged on main: the failed tests run on main's head, the day's cut stays due.
    async Task<(JobOutcome Outcome, Marked Repo, MemoryBoard Board, string Head)> FixMerged(bool stillRed)
    {
        await Start();
        var fix = await Commit("fix the shop's price (#9)", "shop/price.txt");
        var (ctx, repo, board) = Context();
        board.Add(5, ShopRed, $"red\n{ReleaseJob.FailedMarker} {Failing} -->", Stages.Merged, labels: ["p1", Labels.Rehearsal]);
        repo.Landed = new Merge(fix, DateTimeOffset.UtcNow.AddMinutes(-5));
        if (stillRed) Red();

        var outcome = await Run(ctx, new WorkItem(WorkKind.Release, 5, null, "release", "the red fix #5 merged", "release-shop.yml", fix, Worker: "release", ProductName: "Shop"));
        return (outcome, repo, board, fix);
    }

    [FactOn("linux")]
    public async Task ARehearsalRedsFixRunsOnlyItsFailedTestsOnMainAndTheirGreenClosesIt()
    {
        var (outcome, repo, board, head) = await FixMerged(stillRed: false);

        Assert.Equal($"the fix of #5 green on main at {head[..8]} — #5 closed", outcome.Summary);
        Assert.Equal($"Shop FullyQualifiedName~{Failing}", (await File.ReadAllTextAsync(Ran)).Trim());
        Assert.Equal(Stages.Closed, board.Cards[5].Stage);
        Assert.NotNull(board.Cards[5].ClosedAt);
        Assert.DoesNotContain(repo.Written, m => m.Context == Markers.CutContext("shop"));
        Assert.Empty(repo.Dispatched);
        Assert.DoesNotContain("refs/heads/release/", await RemoteRefs());
    }

    [FactOn("linux")]
    public async Task ARehearsalRedsFixStillRedSendsItBackWithWhatStillFails()
    {
        var (outcome, repo, board, head) = await FixMerged(stillRed: true);

        Assert.True(outcome.Failed);
        Assert.Equal($"the fix of #5 is still red on main at {head[..8]}", outcome.Summary);
        Assert.Equal(Stages.Analyze, board.Cards[5].Stage);
        Assert.True(Holds(board, 5, ReleaseJob.FailedMarker));
        Assert.Contains((head, Markers.SuiteContext("shop"), "failure"), repo.Written);
        Assert.DoesNotContain(repo.Written, m => m.Context == Markers.CutContext("shop"));
    }

    // A rehearsal's red with no culprit named, halved (or at its two hours) over main's commits since the
    // suite's last green: the culprit is reverted by the red story's own PR onto main, never pushed there.
    // Opens: how many probes ran when the red's own PR opens, its branch already pushed. Named: the
    // analysis sorted the culprit. Green: no commit turns the test red.
    async Task<(JobOutcome Outcome, Marked Repo, MemoryBoard Board, string Culprit, string Main)> Halved(string why, int? opens = null, bool named = false, bool green = false)
    {
        var stood = await Start();
        await Commit("a price rule", "shop/rule.txt");
        var culprit = await Commit("break the shop", "shop/broken");
        var main = await Commit("a later change", "shop/later.txt");
        var (ctx, repo, board) = Context();
        Executable.Write(ctx.Options.Workers["release"].Command!, $"#!/bin/sh\necho \"$@\" >> '{Ran}'\nif [ -f shop/{(green ? "nothing" : "broken")} ]; then echo \"  Failed {Failing} [1 s]\"; exit 1; fi\nexit 0\n");
        board.Add(5, ShopRed, $"red\n{ReleaseJob.FailedMarker} {Failing} -->", Stages.Ready, labels: ["p1", Labels.Rehearsal, Labels.Halving]);
        repo.Marks = [Mark(main, Markers.SuiteContext("shop"), ok: false), Mark(stood, Markers.SuiteContext("shop"))];
        if (opens is { } probes)
        {
            await Shell.Git(Seed, "push", "-q", "origin", $"{main}:refs/heads/story/app-5");
            repo.Fix = () => Probes() >= probes ? Fix(main) : null;
        }
        if (named) await board.Comment(5, $"Sorted.\n{Sorted(culprit)}");

        var outcome = await Run(ctx, Red(why));
        return (outcome, repo, board, culprit, main);
    }

    int Probes()
    {
        return File.Exists(Ran) ? File.ReadAllLines(Ran).Length : 0;
    }

    static OpenPr Fix(string sha)
    {
        return new OpenPr(70, "app#5: the fix", "story/app-5", sha, CiState.Pending, "acme/app", "now", HeadRepo: "acme/app");
    }

    static string Sorted(string culprit)
    {
        return RedTriage.Marker(new Triage([new TriagedTest(Failing, RedTriage.Complex, Culprit: culprit)]));
    }

    static WorkItem Red(string why)
    {
        return new WorkItem(WorkKind.Release, 5, null, "release", why, "release-shop.yml", Worker: "release", ProductName: "Shop");
    }

    [TheoryOn("linux")]
    [InlineData(ReleaseJob.Halving, 1, false, false)]
    [InlineData(ReleaseJob.Capped, 1, false, false)]
    // During the last probe, whether it names a culprit or a race.
    [InlineData(ReleaseJob.Halving, 3, false, false)]
    [InlineData(ReleaseJob.Capped, 3, false, false)]
    [InlineData(ReleaseJob.Halving, 2, false, true)]
    // The culprit already named: nothing is probed.
    [InlineData(ReleaseJob.Capped, 0, true, false)]
    public async Task TheRedsOwnPrOpenedMeanwhileEndsTheJobBeforeItProbesOrActs(string why, int opens, bool named, bool green)
    {
        var (outcome, repo, board, _, main) = await Halved(why, opens, named, green);

        Assert.Equal("#5 waits for its own PR #70 — no culprit looked for", outcome.Summary);
        // An Idle ending would back the story off, its PR's gate with it.
        Assert.False(outcome.Idle || outcome.Failed);
        Assert.Equal(opens, Probes());
        var card = Assert.Single(board.Cards).Value;
        Assert.Contains("PR #70", card.Comments[^1].Body);
        Assert.Equal(named ? 2 : 1, card.Comments.Count);
        Assert.DoesNotContain(Labels.Hand, card.Labels);
        Assert.DoesNotContain(Labels.Halving, card.Labels);
        Assert.False(Holds(board, 5, Markers.Capped));
        Assert.Equal(Stages.Ready, card.Stage);
        Assert.Null(card.ClosedAt);
        Assert.Empty(repo.Opened);
        Assert.StartsWith(main, await Shell.Git(_root, "ls-remote", Remote, "refs/heads/story/app-5"));
        Assert.StartsWith(main, await Shell.Git(_root, "ls-remote", Remote, "refs/heads/main"));
    }

    // A cut's red at its two hours, its culprit named and its file changed again by a later commit of the
    // release branch.
    async Task<(JobOutcome Outcome, Marked Repo, MemoryBoard Board, string Culprit, string Tip)> CappedOnBranch(bool open)
    {
        await Start();
        var culprit = await Commit("break the price", "shop/price.txt");
        var tip = await Commit("a later price", "shop/price.txt");
        await Shell.Git(Seed, "push", "-q", "origin", $"{tip}:refs/heads/{CutBranch}");
        var (ctx, repo, board) = Context();
        board.Add(5, ShopRed, $"red\n{ReleaseJob.FailedMarker} {Failing} -->", Stages.Ready, labels: ["p1"]);
        await board.Comment(5, $"Sorted.\n{Sorted(culprit)}");
        if (open) repo.Fix = () => Fix(tip);

        return (await Run(ctx, Red(ReleaseJob.Capped)), repo, board, culprit, tip);
    }

    const string CutBranch = "release/shop/20261222";

    [FactOn("linux")]
    public async Task ACulpritTheTwoHoursCannotRevertIsSaidByItsCommitAndTheFilesInConflict()
    {
        var (_, _, board, culprit, tip) = await CappedOnBranch(open: false);

        var said = board.Cards[5].Comments[^1].Body;
        Assert.Contains($"`{culprit[..8]}` does not revert cleanly on `{CutBranch}`: it conflicts in `shop/price.txt`.", said);
        Assert.DoesNotContain("hint:", said);
        Assert.DoesNotContain("CONFLICT", said);
        Assert.Contains(Labels.Hand, board.Cards[5].Labels);
        Assert.Contains(Markers.Capped, said);
        Assert.StartsWith(tip, await Shell.Git(_root, "ls-remote", Remote, $"refs/heads/{CutBranch}"));
    }

    [FactOn("linux")]
    public async Task ACutsRedThatWaitsForItsOwnPrLeavesTheDaysCutDue()
    {
        var (outcome, repo, board, _, tip) = await CappedOnBranch(open: true);

        Assert.Equal("#5 waits for its own PR #70 — no culprit looked for", outcome.Summary);
        Assert.DoesNotContain(Labels.Hand, board.Cards[5].Labels);
        Assert.DoesNotContain(repo.Written, m => m.Context == Markers.CutContext("shop"));
        Assert.StartsWith(tip, await Shell.Git(_root, "ls-remote", Remote, $"refs/heads/{CutBranch}"));
    }

    [FactOn("linux")]
    public async Task ARehearsalsRedIsHalvedOverMainSinceTheSuitesLastGreenAndRevertedByAPrOntoMain()
    {
        var (outcome, repo, board, culprit, main) = await Halved(ReleaseJob.Halving);

        Assert.StartsWith($"#5 halved to {culprit[..8]} — reverted on main by PR #", outcome.Summary);
        Assert.Single(repo.Opened);
        Assert.Equal(["main"], repo.Onto);
        Assert.Equal(Stages.Review, board.Cards[5].Stage);
        Assert.DoesNotContain(Labels.Halving, board.Cards[5].Labels);
        Assert.Contains(main, await Shell.Git(_root, "ls-remote", Remote, "refs/heads/main"));
        Assert.DoesNotContain(repo.Written, m => m.Context == Markers.CutContext("shop"));
    }

    [FactOn("linux")]
    public async Task ARehearsalsRedAtItsTwoHoursOpensTheRevertOnMainAndActsOnce()
    {
        var (outcome, repo, board, culprit, main) = await Halved(ReleaseJob.Capped);

        Assert.StartsWith($"#5 halved to {culprit[..8]} — reverted on main by PR #", outcome.Summary);
        Assert.Single(repo.Opened);
        Assert.Equal(["main"], repo.Onto);
        Assert.True(Holds(board, 5, Markers.Capped));
        Assert.Contains(main, await Shell.Git(_root, "ls-remote", Remote, "refs/heads/main"));
        Assert.Empty(repo.Dispatched);
    }

    // A red taken as a halving or as its two hours whose fix merges on `branch` once `merges` probes ran (0:
    // before the job starts, after its plan). Its test goes red while shop/broken is there, which the fix
    // removes; Green: no commit turns it red. StillRed: the fix fixes nothing. Age: how long before now the
    // fix merged. The red's newest failure was said an hour ago.
    async Task<(JobOutcome Outcome, Marked Repo, MemoryBoard Board, string Fix, string Log)> MergedMeanwhile(string why, bool rehearsal, int merges, bool green = false, bool stillRed = false, TimeSpan age = default)
    {
        var stood = await Start();
        await Shell.Git(Seed, "tag", "shop/v1.0.0");
        await Shell.Git(Seed, "push", "-q", "origin", "shop/v1.0.0");
        await Commit("a price rule", "shop/rule.txt");
        await Commit("break the shop", "shop/broken");
        var tip = await Commit("a later change", "shop/later.txt");
        var branch = rehearsal ? "main" : CutBranch;
        if (!rehearsal) await Shell.Git(Seed, "push", "-q", "origin", $"{tip}:refs/heads/{CutBranch}");
        if (!stillRed) await Shell.Git(Seed, "rm", "-q", "shop/broken");
        await Shell.Git(Seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "fix the shop (#9)");
        var fix = (await Shell.Git(Seed, "rev-parse", "HEAD")).Trim();

        var (ctx, repo, board) = Context();
        Executable.Write(ctx.Options.Workers["release"].Command!, $"#!/bin/sh\necho \"$@\" >> '{Ran}'\nif [ -f shop/{(green ? "nothing" : "broken")} ]; then echo \"  Failed {Failing} [1 s]\"; exit 1; fi\nexit 0\n");
        string[] labels = [.. rehearsal ? new[] { "p1", Labels.Rehearsal } : ["p1"], .. why == ReleaseJob.Halving ? new[] { Labels.Halving } : []];
        board.Add(5, ShopRed, "red", Stages.Ready, labels: labels);
        board.Clock = DateTimeOffset.UtcNow.AddHours(-1);
        await board.Comment(5, $"Red.\n{ReleaseJob.FailedMarker} {Failing} -->");
        board.Clock = null;
        repo.Marks = [Mark(tip, Markers.SuiteContext("shop"), ok: false), Mark(stood, Markers.SuiteContext("shop"))];
        repo.Newest = new Release("shop/v1.0.0", DateTimeOffset.UtcNow.AddDays(-1));
        Merge? landed = null;
        repo.Merging = async () =>
        {
            if (landed is not null || Probes() < merges) return landed;
            await Shell.Git(Seed, "push", "-q", "origin", $"{fix}:refs/heads/{branch}");
            repo.Merged.Add(new PrRef(9, "app#5: the fix", "story/app-5", DateTimeOffset.UtcNow - age, repo.Name));
            return landed = new Merge(fix, DateTimeOffset.UtcNow - age);
        };

        var outcome = await Run(ctx, Red(why));
        return (outcome, repo, board, fix, await File.ReadAllTextAsync(Path.Combine(_root, "job.log")));
    }

    [TheoryOn("linux")]
    [InlineData(ReleaseJob.Halving, false, 0, false)]
    [InlineData(ReleaseJob.Capped, false, 0, false)]
    [InlineData(ReleaseJob.Halving, true, 0, false)]
    [InlineData(ReleaseJob.Capped, true, 0, false)]
    // Between two probes, then during the last one, whether it names a culprit or a race.
    [InlineData(ReleaseJob.Halving, false, 1, false)]
    [InlineData(ReleaseJob.Capped, false, 1, false)]
    [InlineData(ReleaseJob.Capped, true, 1, false)]
    [InlineData(ReleaseJob.Halving, false, 3, false)]
    [InlineData(ReleaseJob.Capped, false, 3, false)]
    [InlineData(ReleaseJob.Halving, true, 3, false)]
    [InlineData(ReleaseJob.Halving, false, 2, true)]
    [InlineData(ReleaseJob.Capped, false, 2, true)]
    [InlineData(ReleaseJob.Capped, true, 2, true)]
    public async Task ARedWhoseFixMergedSinceItsPlanIsCutAsItsFix(string why, bool rehearsal, int merges, bool green)
    {
        var (outcome, repo, board, fix, log) = await MergedMeanwhile(why, rehearsal, merges, green);

        Assert.False(outcome.Failed || outcome.Idle);
        // The probes made before the merge, then the failed tests once.
        Assert.Equal(merges + 1, Probes());
        Assert.Equal(merges, log.Split("halving: ").Length - 1);
        var card = Assert.Single(board.Cards).Value;
        Assert.DoesNotContain(Labels.Halving, card.Labels);
        Assert.DoesNotContain(Labels.Hand, card.Labels);
        Assert.False(Holds(board, 5, Markers.Capped));
        Assert.False(Holds(board, 5, "<!-- harness:triage"));
        Assert.Empty(repo.Opened);
        Assert.StartsWith(fix, await Shell.Git(_root, "ls-remote", Remote, $"refs/heads/{(rehearsal ? "main" : CutBranch)}"));
        if (rehearsal)
        {
            Assert.Equal($"the fix of #5 green on main at {fix[..8]} — #5 closed", outcome.Summary);
            Assert.Equal(Stages.Closed, card.Stage);
            Assert.Empty(repo.Dispatched);
        }
        else
        {
            Assert.Equal($"the fix of #5 green on {CutBranch} at {fix[..8]} — release-shop.yml dispatched", outcome.Summary);
            Assert.Equal(["release-shop.yml"], repo.Dispatched);
            // The release that ships it closes it, as any merged red's.
            Assert.Equal(Stages.Merged, card.Stage);
            Assert.Null(card.ClosedAt);
            Assert.Single(card.Comments);
        }
    }

    [TheoryOn("linux")]
    [InlineData(ReleaseJob.Halving, false)]
    [InlineData(ReleaseJob.Capped, true)]
    public async Task AFixMergedSinceThePlanThatFixesNothingSendsTheRedBack(string why, bool rehearsal)
    {
        var (outcome, repo, board, _, _) = await MergedMeanwhile(why, rehearsal, merges: 0, stillRed: true);

        Assert.True(outcome.Failed);
        Assert.Equal(1, Probes());
        var card = Assert.Single(board.Cards).Value;
        Assert.Equal(Stages.Analyze, card.Stage);
        Assert.Contains(ReleaseJob.FailedMarker, card.Comments[^1].Body);
        Assert.Empty(repo.Opened);
        Assert.Empty(repo.Dispatched);
    }

    // A product's reds share one story: a fix merged before the newest one is no fix of it.
    [FactOn("linux")]
    public async Task AFixMergedBeforeTheNewestRedLeavesItToBeHalved()
    {
        var (outcome, repo, board, _, log) = await MergedMeanwhile(ReleaseJob.Halving, rehearsal: false, merges: 0, stillRed: true, age: TimeSpan.FromHours(2));

        Assert.StartsWith("#5 halved to ", outcome.Summary);
        Assert.Contains("halving: ", log);
        Assert.Single(repo.Opened);
        Assert.Equal(Stages.Review, board.Cards[5].Stage);
    }

    // No fix merged, none open, and the failed tests pass twice at the tip.
    [TheoryOn("linux")]
    [InlineData(ReleaseJob.Halving, false)]
    [InlineData(ReleaseJob.Capped, false)]
    [InlineData(ReleaseJob.Halving, true)]
    public async Task ARedWithNoFixWhoseTestsPassTwiceIsARaceFiledAndCut(string why, bool rehearsal)
    {
        var (_, repo, board, _, _) = await MergedMeanwhile(why, rehearsal, merges: int.MaxValue, green: true);

        Assert.Equal(2, Probes());
        var bug = Assert.Single(board.Cards, c => c.Key != 5).Value;
        Assert.Contains(Labels.Bug, bug.Labels);
        Assert.Contains(Failing, bug.Title);
        Assert.Equal(Stages.Ready, bug.Stage);
        Assert.NotNull(board.Cards[5].ClosedAt);
        string[] cut = rehearsal ? [] : ["release-shop.yml"];
        Assert.Equal(cut, repo.Dispatched);
    }

    // The red-suite story a rehearsal filed is built on main; a cut's on its product's newest branch.
    [Fact]
    public async Task ARehearsalsRedIsBuiltOnMainAndItsCulpritsSortedThere()
    {
        var dir = Directory.CreateTempSubdirectory("rehearsal-branch-").FullName;
        try
        {
            await Shell.Git(dir, "init", "-q", "-b", "main");
            await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "base");
            await Shell.Git(dir, "update-ref", "refs/remotes/origin/release/shop/20261203", "HEAD");
            var options = new HarnessOptions { Workers = { ["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop" } } };

            Assert.Null(await ReleaseJob.RedBranch(options, ShopRed, dir, ["p1", Labels.Rehearsal]));
            Assert.Equal("release/shop/20261203", await ReleaseJob.RedBranch(options, ShopRed, dir, ["p1"]));
            Assert.Equal("main", await ReleaseJob.CulpritBranch(options, ShopRed, dir, ["p1", Labels.Rehearsal], "main"));
            Assert.Equal("release/shop/20261203", await ReleaseJob.CulpritBranch(options, ShopRed, dir, ["p1"], "main"));
            Assert.Null(await ReleaseJob.CulpritBranch(options, "a story", dir, [Labels.Rehearsal], "main"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // The sample workers, Shop's rehearsed every four hours.
    static readonly IReadOnlyList<Worker> Workers = Worker.Compile(Load());

    static HarnessOptions Load()
    {
        var o = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "harness-settings.json"))
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Harness:Workers:release-shop:Rehearse:Start"] = "0 */4 * * *" }).Build()
            .GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        foreach (var w in o.Workers.Values.Where(w => !w.Enabled)) w.Enabled = true;
        return o;
    }

    static readonly DateTimeOffset Now = new(2026, 12, 22, 13, 30, 0, TimeSpan.Zero);

    [Fact]
    public void ARehearsalIsDueOnceFromItsNewestFiringAndAMissedOneIsNotMadeUp()
    {
        var (due, notes) = HarnessLoop.DueRehearsals(Workers, [], [], Now);
        var tried = HarnessLoop.DueRehearsals(Workers, [new StatusMark("head", Markers.RehearsedContext("shop"), true, Now.AddMinutes(-60))], [], Now);
        var older = HarnessLoop.DueRehearsals(Workers, [new StatusMark("head", Markers.RehearsedContext("shop"), true, Now.AddHours(-5))], [], Now);

        Assert.Equal(["release-shop.yml"], due);
        Assert.Empty(notes);
        Assert.Empty(tried.Due);
        Assert.Equal(["release-shop.yml"], older.Due);
    }

    [Fact]
    public void ARehearsalIsSkippedWhileARunOfItsSuiteIsUnderWayAnywhereAndSaysSo()
    {
        var (due, notes) = HarnessLoop.DueRehearsals(Workers, [new StatusMark("head", Markers.HeldContext("shop"), false, Now.AddMinutes(-5))], [], Now);

        Assert.Empty(due);
        Assert.Equal(["Shop's rehearsal skipped: a run of its suite is under way on the fleet"], notes);
    }

    [Fact]
    public void ARehearsalTheJobSkippedIsSaidInTheNotesUntilTheNextFiring()
    {
        StatusMark[] marks = [new("head", Markers.RehearsedContext("shop"), true, Now.AddMinutes(-20))];
        JobRecord[] jobs = [new("1", "rehearsal shop", null, Now.AddMinutes(-21), Now.AddMinutes(-20), "nothing under shop.paths changed since the suite's verdict at abcdef12", "log", "quiet")];

        var (due, notes) = HarnessLoop.DueRehearsals(Workers, marks, jobs, Now);
        var next = HarnessLoop.DueRehearsals(Workers, marks, jobs, Now.AddHours(4));

        Assert.Empty(due);
        Assert.Equal(["Shop's rehearsal skipped: nothing under shop.paths changed since the suite's verdict at abcdef12"], notes);
        Assert.Equal(["release-shop.yml"], next.Due);
        Assert.Empty(next.Notes);
    }

    [Fact]
    public void ARehearsalTakesItsTurnAfterTheCutsAndBeforeMainsGateAndReadsApartFromACut()
    {
        var board = new Fixture().Story(1, "Ready", "p1").Due("release-clinic.yml").Build() with { DueRehearsals = ["release-shop.yml"], MainSha = "head", MainGated = "old" };

        var plan = WorkerPlanner.Make(board, Workers, new PlannerOptions(Gate: true));

        var own = plan.Items.Where(i => i.Kind is WorkKind.Release or WorkKind.Main).ToList();
        Assert.Equal(["release clinic (the day's cut)", "rehearsal shop", "gate main at head"], own.Select(i => i.ToString()));
        Assert.Equal("release", Hosting.StatusPage.RoleOfWork(own[1].ToString()));
    }

    [Fact]
    public void WithNoCutNorMainsGatePlannedARehearsalKeepsItsPriorityPlace()
    {
        var watch = new WorkItem(WorkKind.Watch, null, null, "watch", "due", Worker: "watch");
        var rehearsal = new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.Rehearsal, "release-shop.yml", Worker: "release-shop", ProductName: "Shop");

        Assert.Equal([watch, rehearsal], WorkerPlanner.InTurn([watch, rehearsal]));
    }

    [Fact]
    public void ACutDueTheSameRoundIsTheProductsOneReleaseJob()
    {
        var board = new Fixture().Due("release-shop.yml").Build() with { DueRehearsals = ["release-shop.yml"] };

        var cut = Assert.Single(SampleWorkers.Plan(board).Items, i => i.Kind == WorkKind.Release);
        Assert.Equal(ReleaseJob.DaysCut, cut.Why);
    }

    [Fact]
    public void ARehearsalWaitsForItsProductsOpenMergeBackAndTheSkipsAreInTheNotes()
    {
        var board = new Fixture().MergeBack(40, "release/shop/20261221", CiState.Green).Build() with { DueRehearsals = ["release-shop.yml"], RehearsalNotes = ["Clinic's rehearsal skipped: a run of its suite is under way on the fleet"] };

        var plan = WorkerPlanner.Make(board, Workers, new PlannerOptions(Gate: true));

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Contains("Shop's rehearsal waits for release/shop/20261221's merge-back PR #40", plan.Notes);
        Assert.Contains("Clinic's rehearsal skipped: a run of its suite is under way on the fleet", plan.Notes);
    }

    [Fact]
    public void ARehearsalHoldsTheProductsCutLock()
    {
        Assert.Equal("release-shop", HarnessLoop.CutOf(Rehearsal() with { ProductName = "Shop" }));
    }

    // The worker's suite is a browser project the builder runs, its dotnet a script first on the lane's PATH.
    sealed class FakeDotnet(string bin) : ILaneEnvironment
    {
        public void Lane(IDictionary<string, string> env, bool credentials)
        {
            env["PATH"] = $"{bin}:{env["PATH"]}";
        }

        public void Seat(IDictionary<string, string> env)
        {
        }
    }

    async Task<(JobContext Ctx, Marked Repo, MemoryBoard Board)> Built()
    {
        await Start();
        await Commit("<Project Sdk=\"Microsoft.NET.Sdk\" />", "test/Shop.E2E/Shop.E2E.csproj");
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        Executable.Write(Path.Combine(bin, "dotnet"), $"#!/bin/sh\necho \"$*\" >> '{Ran}'\nexit 0\n");
        return Context(new FakeDotnet(bin));
    }

    async Task<string> Records()
    {
        return await Shell.GitOut(_root, "ls-remote", Remote, $"{FleetRecords.Prefix}*");
    }

    [FactOn("linux")]
    public async Task ARunNarrowedToTheFailedTestsLeavesTheFleetsRecordOfTheWholeRunStanding()
    {
        var (ctx, repo, board) = await Built();
        await Run(ctx, Rehearsal());
        var whole = await Records();
        Assert.EndsWith($"{FleetRecords.Prefix}release", whole);
        var fix = await Commit("fix the shop's price (#9)", "shop/price.txt");
        board.Add(5, ShopRed, $"red\n{ReleaseJob.FailedMarker} {Failing} -->", Stages.Merged, labels: ["p1", Labels.Rehearsal]);
        repo.Landed = new Merge(fix, DateTimeOffset.UtcNow.AddMinutes(-5));

        var outcome = await Run(ctx, new WorkItem(WorkKind.Release, 5, null, "release", "the red fix #5 merged", "release-shop.yml", fix, Worker: "release", ProductName: "Shop"));

        Assert.StartsWith("the fix of #5 green on main", outcome.Summary);
        Assert.Contains(Failing, (await File.ReadAllLinesAsync(Ran)).Last(l => l.StartsWith("test ", StringComparison.Ordinal)));
        Assert.Equal(whole, await Records());
    }

    [FactOn("linux")]
    public async Task ACutWhoseRecordTheRemoteRefusesStillShipsAndItsLogSaysWhy()
    {
        var (ctx, repo, _) = await Built();
        Executable.Write(Path.Combine(Remote, "hooks", "update"), $"#!/bin/sh\ncase \"$1\" in {FleetRecords.Prefix}*) echo 'no records here'; exit 1;; esac\n");

        var outcome = await Run(ctx, DaysCut());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(["release-shop.yml"], repo.Dispatched);
        Assert.Empty(await Records());
        var log = await File.ReadAllTextAsync(Path.Combine(_root, "job.log"));
        Assert.Contains("release's record was not published (", log);
        Assert.Contains("no records here", log);
    }
}
