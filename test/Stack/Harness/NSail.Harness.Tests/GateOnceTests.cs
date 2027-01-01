// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A head is judged once, whichever harness gates it: a gate that finds a verdict at its head when it
// starts stands down, and one whose run ends after another harness judged the head drops its word.
public class GateOnceTests
{
    const int Pr = 4324;
    const string Sha = "78369e06aaaaaaaa";
    const string Main = "42055080bbbbbbbb";

    static readonly ShellResult TimedOut = new(-1, "Build succeeded.\n", TimedOut: true);

    // The PR's one thread, shared by every harness that reads it, and the statuses set on its head.
    internal sealed class OneThread() : DevJobRunTests.FileRepository("unused")
    {
        readonly List<(int Pr, PrNote Note)> _notes = [];

        public new IReadOnlyList<(int Pr, string Body)> Said => [.. _notes.Select(n => (n.Pr, n.Note.Body))];

        public override Task Comment(int pr, string body)
        {
            _notes.Add((pr, new PrNote(DateTimeOffset.UtcNow, body, "harness")));
            return Task.CompletedTask;
        }

        public List<(string Sha, string State)> Statuses { get; } = [];

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, "story", true, "story/nsail-4237", Sha, false));
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. _notes.Where(n => n.Pr == pr).Select(n => n.Note)]);
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, state));
            return Task.CompletedTask;
        }
    }

    // One harness's gate job on the shared thread. Its machine has no workspace: a job that builds throws.
    internal static (GateJob Job, DevJobRunTests.Lines Log) Gate(OneThread repo, string machine, string title = "a story", MemoryBoard? board = null)
    {
        var (ctx, log) = Context(repo, machine, title, board);
        return (new GateJob(new WorkItem(WorkKind.Gate, 4237, Pr, "gate", "no gate at this head", Worker: "verify-pr"), ctx), log);
    }

    internal static (JobContext Ctx, DevJobRunTests.Lines Log) Context(OneThread repo, string machine, string title = "a story", MemoryBoard? board = null)
    {
        var options = new HarnessOptions
        {
            Machine = machine,
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45 } },
        };
        var log = new DevJobRunTests.Lines();
        board ??= new MemoryBoard();
        board.Add(4237, title, stage: "In Progress");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace>(),
            new NoAgent(), options, [], log, new BuildLeases(1))
        {
            Pressure = new FixedPressure(null),
        };
        return (ctx, log);
    }

    // A main no process of this test run has gated: its red is known only from what a gate wrote.
    internal static string UngatedMain()
    {
        return Guid.NewGuid().ToString("N")[..16];
    }

    // The open red-main story as main's gate on another harness left it: its report carries main's red at `main`.
    internal static MemoryBoard RedOnTheBoard(string main, string author = "harness", params string[] failed)
    {
        var board = new MemoryBoard();
        var card = board.Add(9001, "CI red on main: NSail.A.T.One", stage: Stages.Ready);
        card.Author = author;
        card.Comments.Add(new Board.StoryComment(DateTimeOffset.UtcNow, $"`main`'s gate went red\n{Markers.MainRed(main, failed.ToHashSet())}\n\n— harness", author));
        return board;
    }

    // Main's red is read off the red-main story by a gate on a box that did not gate main, or that restarted
    // since: a PR red only with those failures waits, with a pending status and no round.
    [Fact]
    public async Task ARedOnlyWhereMainIsRedWaitsOnABoxThatDidNotGateMain()
    {
        var main = UngatedMain();
        var red = new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false);
        var repo = new OneThread();
        var (job, log) = Gate(repo, "emma-i9", board: RedOnTheBoard(main, failed: ["Failed NSail.A.T.One", "Failed NSail.A.T.Two"]));

        var outcome = await job.Judge(Pr, Sha, main, "/w/slots/slot-1", red, log, CancellationToken.None);

        Assert.True(outcome.Idle);
        Assert.False(outcome.Failed);
        var said = Assert.Single(repo.Said).Body;
        Assert.Contains(Markers.GateWaits(Sha, main), said);
        Assert.Contains(HarnessTexts.Fill(new HarnessTexts().GateWaits, ("main", main[..8])), said);
        Assert.Equal((Sha, "pending"), Assert.Single(repo.Statuses));
        Assert.Equal(CiState.Pending, Markers.GateAt([said], Sha, main));
        Assert.Null(Markers.GateAt([said], Sha, UngatedMain()));
        Assert.Null(Markers.VerdictAt([said], Sha));
    }

    // A failure main's gate did not find at that main is the PR's own: red, with what failed and the main
    // it merged for the round's end to read; so is a red read off a report nobody of the fleet wrote.
    [Fact]
    public async Task ARedWithAFailureMainsReportDoesNotNameIsTheRounds()
    {
        var main = UngatedMain();
        var red = new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n  Failed NSail.A.T.Mine [3 ms]\n", TimedOut: false);
        var repo = new OneThread();
        var (job, log) = Gate(repo, "emma-i9", board: RedOnTheBoard(main, failed: ["Failed NSail.A.T.One"]));

        var outcome = await job.Judge(Pr, Sha, main, "/w/slots/slot-1", red, log, CancellationToken.None);

        Assert.True(outcome.Failed);
        var said = Assert.Single(repo.Said).Body;
        Assert.Contains(Markers.Gate(false, Sha), said);
        var failed = Markers.FailedAt([said], Sha);
        Assert.Equal(main, failed?.Main);
        Assert.Equal(["Failed NSail.A.T.Mine", "Failed NSail.A.T.One"], failed!.Value.Failed.Order());
        Assert.Equal((Sha, "failure"), Assert.Single(repo.Statuses));

        var unsigned = UngatedMain();
        var (other, otherLog) = Gate(new OneThread(), "emma-i9", board: RedOnTheBoard(unsigned, author: "someone", failed: ["Failed NSail.A.T.One"]));
        var judged = await other.Judge(Pr, Sha, unsigned, "/w/slots/slot-1", new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false), otherLog, CancellationToken.None);

        Assert.True(judged.Failed);
    }

    // Whatever it says of whichever PR, a verdict names who gave it; a gate that broke is no verdict.
    [Fact]
    public async Task EveryVerdictNamesItsMachineAndHarnessVersion()
    {
        var main = UngatedMain();
        var by = Markers.GateBy(Sha, "emma i9", HarnessVersion.Current!);
        foreach (var result in new[] { new ShellResult(0, "", TimedOut: false), new ShellResult(1, "  Failed NSail.A.T.Mine [3 ms]\n", TimedOut: false), new ShellResult(1, "  Failed NSail.A.T.One [3 ms]\n", TimedOut: false), TimedOut })
        {
            var repo = new OneThread();
            var (job, log) = Gate(repo, "emma i9", board: RedOnTheBoard(main, failed: ["Failed NSail.A.T.One"]));

            await job.Judge(Pr, Sha, main, "/w/slots/slot-1", result, log, CancellationToken.None);

            var said = Assert.Single(repo.Said).Body;
            Assert.Contains($"Gated by emma i9, Harness {HarnessVersion.Current}.", said);
            Assert.EndsWith(by, said);
        }
    }

    // What main's gate reports on the red-main story is what a gate on another box reads back.
    [Fact]
    public async Task MainsReportIsTheRedEveryHarnessReads()
    {
        var main = UngatedMain() + "cccccccccccccccccccccccc";
        var board = new MemoryBoard();
        var (ctx, _) = Context(new OneThread(), "dev1", board: board);
        var found = GateJob.FailureSet("  Failed NSail.A.T.One [57 ms]\n/w/slots/slot-2/A.cs(1,1): error CS0001: x\n", "/w/slots/slot-2");
        await new MainGateJob(new WorkItem(WorkKind.Main, null, null, "main", "main moved", Sha: main), ctx)
            .ReportRed(main, "/w/slots/slot-2", null, "red", "  Failed NSail.A.T.One", found, "gate.log", CancellationToken.None);

        var (elsewhere, _) = Context(new OneThread(), "emma-i9", board: board);
        var read = await MainGateJob.RedAt(elsewhere, main, CancellationToken.None);

        Assert.Equal(found.Order(), read!.Order());
        Assert.Null(await MainGateJob.RedAt(elsewhere, UngatedMain(), CancellationToken.None));
    }

    static Task<JobOutcome> Judge(GateJob job, ShellResult result, DevJobRunTests.Lines log)
    {
        return job.Judge(Pr, Sha, Main, "/w/slots/slot-1", result, log, CancellationToken.None);
    }

    // A red that is all main's own waits for main to move — but main moves by its red story's PR: that
    // one's red is its round, or it would wait for itself while main holds a red it does not carry yet.
    [Fact]
    public async Task ARedOnlyWhereMainIsRedWaitsUnlessThePrIsTheFixOfThatRed()
    {
        const string main = "5ad5ad5ad5ad5ad5";
        var red = new ShellResult(1, "  Failed NSail.A.T.One [57 ms]\n", TimedOut: false);
        MainGateJob.FoundRed(main, GateJob.FailureSet(red.Output, "/w/slots/slot-1"));

        var other = new OneThread();
        var (waits, waitsLog) = Gate(other, "box-b");
        var waited = await waits.Judge(Pr, Sha, main, "/w/slots/slot-1", red, waitsLog, CancellationToken.None);

        Assert.True(waited.Idle);
        Assert.Contains(Markers.GateWaits(Sha, main), Assert.Single(other.Said).Body);
        Assert.Equal((Sha, "pending"), Assert.Single(other.Statuses));

        var fix = new OneThread();
        var (own, ownLog) = Gate(fix, "box-b", "CI red on main: NSail.A.T.Two");
        var judged = await own.Judge(Pr, Sha, main, "/w/slots/slot-1", red, ownLog, CancellationToken.None);

        Assert.True(judged.Failed);
        Assert.Contains(Markers.Gate(false, Sha), Assert.Single(fix.Said).Body);
        Assert.Equal((Sha, "failure"), Assert.Single(fix.Statuses));

        var shared = UngatedMain();
        var read = new OneThread();
        var (fromBoard, boardLog) = Gate(read, "box-c", "CI red on main: NSail.A.T.Two", RedOnTheBoard(shared, failed: ["Failed NSail.A.T.One"]));
        var redOnBoard = await fromBoard.Judge(Pr, Sha, shared, "/w/slots/slot-1", red, boardLog, CancellationToken.None);

        Assert.True(redOnBoard.Failed);
        Assert.Contains(Markers.Gate(false, Sha), Assert.Single(read.Said).Body);
    }

    // The PR as its code host holds it, on a remote of its own: its head, and the branch it merges into.
    sealed class Based(string remote, string head, string onto) : DevJobRunTests.FileRepository(remote)
    {
        public List<(string Sha, string State)> Statuses { get; } = [];

        // What breaks the gate, once, when its command has written this file.
        public (string Built, Exception With)? Breaks { get; set; }

        public override Task<string> Login(CancellationToken ct = default)
        {
            if (Breaks is not { } breaks || !File.Exists(breaks.Built)) return base.Login(ct);
            Breaks = null;
            return Task.FromException<string>(breaks.With);
        }

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, "story", true, "story/nsail-4237", head, false, Base: onto));
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Said.Where(s => s.Pr == pr).Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "harness"))]);
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, state));
            return Task.CompletedTask;
        }
    }

    // A line's branch may stand on a commit of main that main's gate found red: no fix of main's moves it. The gate
    // reads the branch off the PR: the same head, red with the same, waits for main when it merges there.
    [TheoryOn("linux")]
    [InlineData("release/shop/1.3", false)]
    [InlineData("main", true)]
    public async Task ARedOfAPrIntoALinesBranchIsItsOwnThoughMainIsRedThereWithTheSame(string onto, bool waits)
    {
        var root = Directory.CreateTempSubdirectory("gate-line").FullName;
        try
        {
            var origin = Directory.CreateDirectory(Path.Combine(root, "origin")).FullName;
            await Shell.Git(origin, "init", "-q", "-b", "main");
            await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "base");
            var tip = (await Shell.Git(origin, "rev-parse", "HEAD")).Trim();
            await Shell.Git(origin, "branch", "release/shop/1.3");
            await Shell.Git(origin, "checkout", "-q", "-b", "story/nsail-4237");
            await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "the fix");
            var head = (await Shell.Git(origin, "rev-parse", "HEAD")).Trim();
            await Shell.Git(origin, "checkout", "-q", "main");
            var gate = Path.Combine(root, "gate.sh");
            Executable.Write(gate, "#!/bin/sh\necho '  Failed NSail.A.T.One [57 ms]'\nexit 1\n");
            MainGateJob.FoundRed(tip, GateJob.FailureSet("  Failed NSail.A.T.One [57 ms]\n", root));
            var options = new HarnessOptions
            {
                Machine = "box-b",
                WorkRoot = Path.Combine(root, "work"),
                Repositories = [new RepositoryOptions { Name = "acme/app" }],
                Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45, Command = gate } },
            };
            var repo = new Based(origin, head, onto);
            var board = new MemoryBoard();
            board.Add(4237, "a story", stage: "In Progress");
            var workspace = new Workspace(Path.Combine(root, "ws"), origin, null, 1, "Gru", "gru@example.com");
            var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
                new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1))
            {
                Pressure = new FixedPressure(null),
            };
            var job = new GateJob(new WorkItem(WorkKind.Gate, 4237, Pr, "gate", "no gate at this head", Worker: "verify-pr"), ctx);

            var outcome = await job.Run(1, Path.Combine(root, "gate.log"), CancellationToken.None);

            Assert.Equal(waits, outcome.Idle);
            Assert.Equal(!waits, outcome.Failed);
            Assert.Contains(waits ? Markers.GateWaits(head, tip) : Markers.Gate(false, head), Assert.Single(repo.Said).Body);
            Assert.Equal((head, waits ? "pending" : "failure"), Assert.Single(repo.Statuses));
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    // A gate the machine's disk or git failed says nothing on the PR: no verdict, no status, no comment. A project the
    // PR lost is raised as a failure to read too, and is the PR's red; a break with no known cause is said there.
    [TheoryOn("linux")]
    [InlineData("disk", 0, false)]
    [InlineData("git", 0, false)]
    [InlineData("project", 1, true)]
    [InlineData("unknown", 1, false)]
    public async Task AGateTheMachineFailedSaysNothingOnThePrAndOneItsFilesFailedIsItsRed(string what, int said, bool red)
    {
        var root = Directory.CreateTempSubdirectory("gate-fault").FullName;
        try
        {
            var origin = Directory.CreateDirectory(Path.Combine(root, "origin")).FullName;
            await Shell.Git(origin, "init", "-q", "-b", "main");
            await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "base");
            var head = (await Shell.Git(origin, "rev-parse", "HEAD")).Trim();
            var (gate, built) = (Path.Combine(root, "gate.sh"), Path.Combine(root, "built"));
            Executable.Write(gate, $"#!/bin/sh\ntouch {built}\n");
            var options = new HarnessOptions
            {
                Machine = "box-b",
                WorkRoot = Path.Combine(root, "work"),
                Repositories = [new RepositoryOptions { Name = "acme/app" }],
                Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45, Command = gate } },
            };
            Exception fault = what switch
            {
                "disk" => new IOException("No space left on device"),
                "git" => new GitFault("git rev-parse HEAD: fatal: unable to read tree"),
                "project" => new FileNotFoundException("src/Shop/Shop.csproj"),
                _ => new InvalidOperationException("boom"),
            };
            var repo = new Based(origin, head, "main") { Breaks = (built, fault) };
            var board = new MemoryBoard();
            board.Add(4237, "a story", stage: "In Progress");
            var workspace = new Workspace(Path.Combine(root, "ws"), origin, null, 1, "Gru", "gru@example.com");
            var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
                new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1))
            {
                Pressure = new FixedPressure(null),
            };
            var job = new GateJob(new WorkItem(WorkKind.Gate, 4237, Pr, "gate", "no gate at this head", Worker: "verify-pr"), ctx);

            if (red) Assert.True((await job.Run(1, Path.Combine(root, "gate.log"), CancellationToken.None)).Failed);
            else Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => job.Run(1, Path.Combine(root, "gate.log"), CancellationToken.None)));

            Assert.Equal(said, repo.Said.Count);
            Assert.Equal(red ? CiState.Red : null, Markers.GateAt(repo.Said.Select(s => s.Body), head));
            Assert.Equal(red ? ["failure"] : [], repo.Statuses.Select(s => s.State));
            Assert.Empty(board.Cards[4237].Comments);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    // A conflict is a red no count of the PR's own reds takes.
    [FactOn("linux")]
    public async Task AConflictWithMainAfterThreeOwnRedsStallsNothing()
    {
        var root = Directory.CreateTempSubdirectory("gate-conflict").FullName;
        try
        {
            var origin = Directory.CreateDirectory(Path.Combine(root, "origin")).FullName;
            async Task<string> Commit(string text)
            {
                await File.WriteAllTextAsync(Path.Combine(origin, "f.txt"), text);
                await Shell.Git(origin, "add", "-A");
                await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", text);
                return (await Shell.Git(origin, "rev-parse", "HEAD")).Trim();
            }

            await Shell.Git(origin, "init", "-q", "-b", "main");
            await Commit("base");
            await Shell.Git(origin, "checkout", "-q", "-b", "story/nsail-4237");
            var head = await Commit("the story's");
            await Shell.Git(origin, "checkout", "-q", "main");
            await Commit("main's");
            var options = new HarnessOptions
            {
                Machine = "box-b",
                WorkRoot = Path.Combine(root, "work"),
                Repositories = [new RepositoryOptions { Name = "acme/app" }],
                Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Minutes = 45, Command = "true" } },
            };
            var repo = new Based(origin, head, "main");
            foreach (var sha in new[] { "aaaaaaaa1", "aaaaaaaa2", "aaaaaaaa3" }) await repo.Comment(Pr, $"red\n{Markers.Gate(false, sha)}\n{Markers.GateOwn(sha)}");
            var board = new MemoryBoard();
            board.Add(4237, "a story", stage: "In Progress");
            var workspace = new Workspace(Path.Combine(root, "ws"), origin, null, 1, "Gru", "gru@example.com");
            var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
                new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1))
            {
                Pressure = new FixedPressure(null),
            };

            var outcome = await new GateJob(new WorkItem(WorkKind.Gate, 4237, Pr, "gate", "no gate at this head", Worker: "verify-pr"), ctx).Run(1, Path.Combine(root, "gate.log"), CancellationToken.None);

            Assert.Contains("conflicts with main", outcome.Summary);
            Assert.Null(outcome.Event);
            Assert.Contains(Markers.Gate(false, head), repo.Said[^1].Body);
            Assert.DoesNotContain(Labels.Stalled, board.Cards[4237].Labels);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AGateThatFindsAVerdictAtItsHeadBuildsNothingAndSaysNothing()
    {
        foreach (var green in new[] { true, false })
        {
            var repo = new OneThread();
            await repo.Comment(Pr, $"**Gate** at `78369e06`\n{Markers.Gate(green, Sha)}");
            var (job, _) = Gate(repo, "box-b");

            var outcome = await job.Run(1, Path.GetTempFileName(), CancellationToken.None);

            Assert.True(outcome.Idle);
            Assert.Empty(JobEvents.Fired(outcome));
            Assert.Single(repo.Said);
            Assert.Empty(repo.Statuses);
        }
    }

    // A hand's stop cancels the job's token: the failure that follows is the stop's, not the head's, so no
    // verdict, no comment and no status are written at it — where the same failure on a live token says so.
    [Fact]
    public async Task AGateStoppedByAHandWritesNothingAtItsHead()
    {
        var live = new OneThread();
        var (broken, _) = Gate(live, "box-b");
        await Assert.ThrowsAnyAsync<Exception>(() => broken.Run(1, Path.GetTempFileName(), CancellationToken.None));
        Assert.Single(live.Said);

        var repo = new OneThread();
        var (job, _) = Gate(repo, "box-b");
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => job.Run(1, Path.GetTempFileName(), stopped.Token));

        Assert.Empty(repo.Said);
        Assert.Empty(repo.Statuses);
    }

    // Two boxes planned the same head before either judged it: the one that starts after the other's
    // green stands down; the one already building when the green lands drops its run out of time.
    [Fact]
    public async Task OfTwoHarnessesOnOneHeadOnlyTheFirstVerdictIsWritten()
    {
        var repo = new OneThread();
        var (first, firstLog) = Gate(repo, "emma-i9");
        var (late, _) = Gate(repo, "box-b");
        var (building, buildingLog) = Gate(repo, "box-c");

        var judged = await Judge(first, new ShellResult(0, "Build succeeded.\n", TimedOut: false), firstLog);
        var stood = await late.Run(1, Path.GetTempFileName(), CancellationToken.None);
        var dropped = await Judge(building, TimedOut, buildingLog);

        Assert.Equal("green", judged.Summary);
        Assert.True(stood.Idle);
        Assert.True(dropped.Idle);
        Assert.Single(repo.Said);
        Assert.Equal([(Sha, "success")], repo.Statuses);
        Assert.Equal(CiState.Green, Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
    }

    // nsail PR #4324: green at 78369e06, then another box's 45-minute time-out at the same head.
    [Fact]
    public async Task ARunOutOfTimeAtAGreenHeadIsDroppedAndCallsNoHand()
    {
        var repo = new OneThread();
        await repo.Comment(Pr, $"**Gate** green at `78369e06`\n{Markers.Gate(true, Sha)}");
        var (job, log) = Gate(repo, "box-b");

        var outcome = await Judge(job, TimedOut, log);

        Assert.Single(repo.Said);
        Assert.Empty(repo.Statuses);
        Assert.True(outcome.Idle);
        Assert.Null(outcome.Event);
        Assert.Empty(JobEvents.Actions(WorkerTypes.All["Verify"].Defaults, outcome));
        Assert.Equal(CiState.Green, Markers.GateAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Contains(log.Written, l => l.Text.Contains("a run out of time at 78369e06 dropped", StringComparison.Ordinal));
    }

    // Every verdict the job writes reads the thread first: a red run at a head another harness judged says nothing.
    [Fact]
    public async Task ARedRunAtAHeadAnotherHarnessJudgedIsDropped()
    {
        foreach (var green in new[] { true, false })
        {
            var repo = new OneThread();
            await repo.Comment(Pr, $"**Gate** at `78369e06`\n{Markers.Gate(green, Sha)}");
            var (job, log) = Gate(repo, "box-c");

            var outcome = await Judge(job, new ShellResult(1, "  Failed NSail.C.Tests.T.One [12 ms]\n", TimedOut: false), log);

            Assert.True(outcome.Idle);
            Assert.Null(outcome.Event);
            Assert.Single(repo.Said);
            Assert.Empty(repo.Statuses);
            Assert.Contains(log.Written, l => l.Text.Contains("red at 78369e06 dropped", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AGreenAtAHeadOutlastsALaterRedAtIt()
    {
        string[] bodies = [Markers.Gate(true, Sha), Markers.Gate(false, Sha), Markers.Gate(false, Main)];

        Assert.Equal(CiState.Green, Markers.GateAt(bodies, Sha));
        Assert.Equal(CiState.Green, Markers.VerdictAt(bodies, Sha));
        Assert.Equal(CiState.Red, Markers.GateAt(bodies, Main));
    }

    // Waiting on main is no verdict: the head is gated again once main moves.
    [Fact]
    public void AHeadWaitingOnMainCarriesNoVerdict()
    {
        string[] bodies = [Markers.GateWaits(Sha, Main), $"x\n{Markers.GateSaturated(Sha)}"];

        Assert.Null(Markers.VerdictAt(bodies, Sha));
        Assert.Equal(CiState.Pending, Markers.GateAt(bodies, Sha));
    }

    // A push after a verdict is a new head: the old head's verdict is not its.
    [Fact]
    public void ANewHeadCarriesNoneOfTheOldHeadsVerdict()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Pending, gate: null).Build(), new PlannerOptions(Gate: true));

        Assert.Null(Markers.VerdictAt([Markers.Gate(true, Main)], Sha));
        Assert.Contains(plan.Items, i => i.Kind == WorkKind.Gate && i.Why == "no gate at this head");
    }

    // The head as a round's words left it: red at its gate with `flaky`, then taken back for one more gate.
    static async Task<OneThread> TakenBack(params string[] flaky)
    {
        var repo = new OneThread();
        await repo.Comment(Pr, $"**Gate** red at `78369e06`\n{Markers.Gate(false, Sha)}\n{Markers.GateFailed(Sha, Main, flaky.ToHashSet())}");
        await repo.Comment(Pr, $"It passes alone.\n\n— Gru\n\ngated once more\n{Markers.GateLapsed(Sha, Main)}\n{Markers.GateRerun(Sha)}");
        return repo;
    }

    // nsail#4817, PR #5354: the one more gate a round's words bought is green — it goes on to review, and the
    // PR and the story name the test that was red at the first gate.
    [Fact]
    public async Task AGreenAtTheGateARoundsWordsBoughtNamesTheTestThatFlipped()
    {
        const string flaky = "Failed NSail.Products.Shared.Tests.AvailableProductLookupScanTests.An_article_found_without_its_unit_is_refused_before_the_caller_sees_it";
        var repo = await TakenBack(flaky);
        var board = new MemoryBoard();
        var (job, log) = Gate(repo, "emma-i9", board: board);

        var outcome = await Judge(job, new ShellResult(0, "Build succeeded.\n", TimedOut: false), log);

        Assert.Equal("green", outcome.Summary);
        Assert.Null(outcome.Event);
        const string named = "Red at the first gate and green at this one: `NSail.Products.Shared.Tests.AvailableProductLookupScanTests.An_article_found_without_its_unit_is_refused_before_the_caller_sees_it`";
        Assert.Contains(named, repo.Said[^1].Body);
        Assert.Contains(named, Assert.Single(board.Cards[4237].Comments).Body);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[4237].Labels);
        Assert.Equal(CiState.Green, Markers.VerdictAt(repo.Said.Select(s => s.Body), Sha));
        Assert.Equal("unread", WorkerPlanner.StateOf(new StoryPr(4237, Pr, Sha, CiState.Green, "acme/app", null, CiState.Green), new Fixture().Build(), new PlannerOptions(Gate: true)));
    }

    // Red again at that gate: no round on the same result — the story is stalled with both reds named, and no voyage counts.
    [Fact]
    public async Task ARedAtTheGateARoundsWordsBoughtStallsTheStoryWithBothReds()
    {
        var repo = await TakenBack("Failed NSail.P.T.Flaky");
        var board = new MemoryBoard();
        var (job, log) = Gate(repo, "emma-i9", board: board);

        var outcome = await Judge(job, new ShellResult(1, "  Failed NSail.P.T.Flaky [3 ms]\n  Failed NSail.P.T.Other [1 ms]\n", TimedOut: false), log);

        Assert.True(outcome.Failed);
        Assert.Equal(GateJob.StalledEvent, outcome.Event);
        Assert.Contains(JobEvents.Actions(WorkerTypes.All["Verify"].Defaults, outcome), a => a.Action.MoveTo == Stages.Analyze);
        Assert.Contains(Labels.Stalled, board.Cards[4237].Labels);
        var told = Assert.Single(board.Cards[4237].Comments).Body;
        Assert.Contains("First red: `NSail.P.T.Flaky`. Second red: `NSail.P.T.Flaky`, `NSail.P.T.Other`.", told);
        Assert.DoesNotContain(Markers.Voyage, told);
        Assert.DoesNotContain(Markers.DeadStalled, told);
        Assert.Equal(CiState.Red, Markers.VerdictAt(repo.Said.Select(s => s.Body), Sha));
        var plan = SampleWorkers.Plan(new Fixture().Story(4237, "Analyze", "stalled").Pr(4237, Pr, CiState.Red, sha: Sha, gate: CiState.Red).Build(), new PlannerOptions(Gate: true));
        Assert.DoesNotContain(plan.Items, i => i.Story == 4237 && i.Kind is WorkKind.Dev or WorkKind.Gate);
    }

    // A story's PR through its gates, each at a head of its own, on one thread and one board.
    internal sealed class Rounds
    {
        readonly GateJob _job;
        readonly DevJobRunTests.Lines _log;
        int _heads;

        public Rounds()
        {
            (_job, _log) = Gate(Repo, "emma-i9", board: Board);
        }

        public OneThread Repo { get; } = new();
        public MemoryBoard Board { get; } = new();
        public MemoryBoard.Card Story => Board.Cards[4237];
        public string Head => $"abcdef00{_heads:x8}";

        public Task<JobOutcome> Judge(string output, bool ok = false, bool late = false, bool same = false, string main = Main)
        {
            if (!same) _heads++;
            return _job.Judge(Pr, Head, main, "/w/slots/slot-1", new ShellResult(ok ? 0 : 1, output, TimedOut: late), _log, CancellationToken.None);
        }

        public Task<JobOutcome> Red(bool same = false)
        {
            return Judge("  Failed NSail.P.T.Mine [3 ms]\n", same: same);
        }

        public async Task<JobOutcome> Step(string word)
        {
            switch (word)
            {
                case "red":
                    return await Red();
                case "again":
                    await Repo.Comment(Pr, $"The analyst had it gated again.\n{Markers.GateLapsed(Head)}");
                    return await Red(same: true);
                case "green":
                    return await Judge("Build succeeded.\n", ok: true);
                case "late":
                    return await Judge("Build succeeded.\n", late: true);
                case "conflict":
                    _heads++;
                    await Repo.Comment(Pr, $"red: it conflicts\n{Markers.Gate(false, Head)}");
                    break;
                case "main's":
                    var main = UngatedMain();
                    MainGateJob.FoundRed(main, GateJob.FailureSet("  Failed NSail.A.T.One [3 ms]\n", "/w/slots/slot-1"));
                    return await Judge("  Failed NSail.A.T.One [3 ms]\n", main: main);
                case "main's, said by its round":
                    await Red();
                    await Repo.Comment(Pr, $"main's own\n{Markers.GateLapsed(Head, Main)}\n{Markers.GateWaits(Head, Main)}");
                    break;
                case "older red":
                    // As a gate wrote it before a red said it is the PR's own.
                    _heads++;
                    await Repo.Comment(Pr, $"red\n{Markers.Gate(false, Head)}\n{Markers.GateFailed(Head, Main, new HashSet<string> { "Failed NSail.P.T.Mine" })}");
                    break;
                case "sent back":
                    await Board.Lift(4237, Labels.Stalled, own: true);
                    break;
                case "a hand's lift":
                    await Board.Lift(4237, Labels.Stalled, by: "ana");
                    break;
            }
            return new JobOutcome(word);
        }
    }

    // AC2: the reviewer's number, each head once, counted from the last green or a hand's last lift.
    [Theory]
    [InlineData(true, "red", "red", "red", "red")]
    [InlineData(true, "older red", "older red", "older red", "red")]
    [InlineData(false, "red", "red", "green", "red", "red")]
    [InlineData(false, "red", "red", "red", "again")]
    [InlineData(false, "red", "red", "red", "a hand's lift", "red")]
    [InlineData(false, "red", "red", "main's", "red")]
    [InlineData(false, "red", "red", "main's, said by its round", "red")]
    [InlineData(false, "red", "red", "conflict", "red")]
    [InlineData(false, "red", "red", "late", "red")]
    [InlineData(true, "red", "red", "red", "main's", "conflict", "late", "red")]
    [InlineData(true, "red", "red", "red", "sent back", "red")]
    public async Task APrsFourthOwnRedWithNoGreenBetweenStallsTheStory(bool stalls, params string[] words)
    {
        var rounds = new Rounds();
        foreach (var word in words[..^1])
        {
            var before = await rounds.Step(word);
            Assert.NotEqual("Stalled", before.Event);
        }

        var last = await rounds.Step(words[^1]);

        Assert.True(last.Failed);
        Assert.Equal(stalls ? "Stalled" : null, last.Event);
        Assert.Equal(stalls, rounds.Story.Labels.Contains(Labels.Stalled));
        Assert.Equal(stalls, rounds.Story.Comments.Any(c => c.Body.Contains("Fourth red of PR #4324's own")));
        Assert.All(rounds.Story.Comments, c => Assert.DoesNotContain(Markers.Voyage, c.Body));
        Assert.False(await rounds.Board.HeldForHand(4237, new Markers("harness:review"), "harness"));
        if (stalls) Assert.Contains(JobEvents.Actions(WorkerTypes.All["Verify"].Defaults, last), a => a.Action.MoveTo == Stages.Analyze);
    }

    // AC3: the analysis's send-back gives no rounds anew; a green or a hand's lift does. A second red at the stalled
    // head is another red.
    [Theory]
    [InlineData(true, "sent back", "red")]
    [InlineData(true, "sent back", "again")]
    [InlineData(true, "sent back", "conflict", "main's", "red")]
    [InlineData(false, "sent back", "green", "red")]
    [InlineData(false, "a hand's lift", "red")]
    public async Task AnOwnRedAfterThatStallHoldsTheStoryForAHand(bool held, params string[] words)
    {
        var rounds = new Rounds();
        for (var i = 0; i < 4; i++) await rounds.Red();
        foreach (var word in words[..^1]) await rounds.Step(word);

        var last = await rounds.Step(words[^1]);

        Assert.Equal(held ? "Held" : null, last.Event);
        Assert.Equal(held, rounds.Story.Labels.Contains(Labels.Stalled));
        Assert.Equal(held, await rounds.Board.HeldForHand(4237, new Markers("harness:review"), "harness"));
        if (!held) return;
        Assert.StartsWith("For a hand: decide what becomes of PR #4324, whose rounds do not converge", rounds.Story.Comments[^1].Body);
        Assert.Equal([Stages.Analyze], JobEvents.Actions(WorkerTypes.All["Verify"].Defaults, last).Select(a => a.Action.MoveTo));
    }

    // Two harnesses on the one more gate write one verdict, and the story hears it once.
    [Fact]
    public async Task OfTwoHarnessesOnTheGateARoundsWordsBoughtOnlyTheFirstSpeaks()
    {
        var repo = await TakenBack("Failed NSail.P.T.Flaky");
        var board = new MemoryBoard();
        var (first, firstLog) = Gate(repo, "emma-i9", board: board);
        var (late, lateLog) = Gate(repo, "box-b", board: board);

        await Judge(first, new ShellResult(0, "Build succeeded.\n", TimedOut: false), firstLog);
        var dropped = await Judge(late, new ShellResult(1, "  Failed NSail.P.T.Flaky [3 ms]\n", TimedOut: false), lateLog);

        Assert.True(dropped.Idle);
        Assert.Single(board.Cards[4237].Comments);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[4237].Labels);
        Assert.Equal([(Sha, "success")], repo.Statuses);
    }

    // The gate the words bought is the head's next verdict only: a red after its green lapsed is a round's, as any.
    [Fact]
    public void OnlyTheVerdictRightAfterTheTakeBackIsTheBoughtGates()
    {
        string[] bought = [Markers.Gate(false, Sha), $"{Markers.GateLapsed(Sha, Main)}\n{Markers.GateRerun(Sha)}"];

        Assert.True(Markers.RerunDue(bought, Sha));
        Assert.False(Markers.RerunDue([.. bought, Markers.Gate(true, Sha), Markers.GateLapsed(Sha, Main)], Sha));
        Assert.True(Markers.RerunAt([.. bought, Markers.Gate(true, Sha)], Sha));
        Assert.False(Markers.RerunDue(bought, Main));
        Assert.DoesNotContain("harness:gate:rerun", new Markers("harness:review").Strip($"words\n{Markers.GateRerun(Sha)}"));
    }
}
