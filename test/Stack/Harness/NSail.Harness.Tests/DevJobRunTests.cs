// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging;
using NSail.Harness.Agents;
using NSail.Harness.Builds;
using NSail.Harness.GitHub;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A whole builder job against a file:// remote: the seat commits in the slot and then dies or returns,
// and what reaches the remote, the board and the log is read back.
public partial class DevJobRunTests : IDisposable
{
    const string Story = "story/app-1";
    const string Rescue = "rescue/app-1";
    const string Workflow = ".github/workflows/ci.yml";

    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-devjob-" + Guid.NewGuid().ToString("N"));

    string Remote => Path.Combine(_root, "remote.git");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        if (!OperatingSystem.IsWindows())
        {
            foreach (var d in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories)) File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    // The repository as the job reaches it: pushes go to the slot's origin, and the story has no PR and no push yet.
    internal class FileRepository(string remote) : IRepository
    {
        readonly GitHubRepository _git = new(null!, new RepositoryOptions { Name = "acme/app" }, new StoryNames("app", ["story"]), "t") { CloneUrl = remote };

        public virtual string Name => "acme/app";
        public string DefaultBranch => "main";
        public string CloneUrl => remote;
        public string? CredentialHelper => null;

        public virtual Task Push(string workDir, string branch, string? startedAt, CancellationToken ct = default)
        {
            return _git.Push(workDir, branch, startedAt, ct);
        }

        public List<PrRef> Open { get; } = [];

        public List<PrRef> Merged { get; } = [];

        // The PRs closed with no merge.
        public List<PrRef> Shut { get; } = [];

        // A PR's description, by its number.
        public Dictionary<int, string> Bodies { get; } = [];

        // How many times a story's merged PRs were asked for.
        public int MergedReads { get; private set; }

        public Task<IReadOnlyList<PrRef>> PrsOf(int story, string state, CancellationToken ct = default)
        {
            if (state == "merged") MergedReads++;
            return Task.FromResult<IReadOnlyList<PrRef>>(state switch
            {
                "open" => [.. Open],
                "merged" => [.. Merged],
                _ => [],
            });
        }

        public virtual Task<IReadOnlyList<MergedPr>> MergedPrs(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<MergedPr>>([.. Merged.Select(pr => new MergedPr(pr, Bodies.GetValueOrDefault(pr.Number, "")))]);
        }

        // When the story's branches moved, as the code host reports it.
        public List<DateTimeOffset> Pushes { get; } = [];

        public Task<IReadOnlyList<DateTimeOffset>> PushTimes(int story, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<DateTimeOffset>>([.. Pushes]);
        }

        public virtual Task<IReadOnlyList<OpenPr>> OpenPrs(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<OpenPr>>([.. Open.Select(p => new OpenPr(p.Number, p.Title, p.Head, "", CiState.Pending, Name, ""))]);
        }

        // The branch each PR merges into, when it is not the default.
        public Dictionary<int, string> Bases { get; } = [];

        // The head as the remote holds the PR's branch.
        public virtual async Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            var pr = Open.Concat(Merged).Concat(Shut).Single(p => p.Number == number);
            var head = Directory.Exists(remote) ? await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/heads/{pr.Head}"], remote) : null;
            return new PullRequest(pr.Number, pr.Title, Open.Contains(pr), pr.Head, head is { ExitCode: 0 } ? head.Output.Trim() : "", false, Bodies.GetValueOrDefault(pr.Number, ""), Base: Bases.GetValueOrDefault(pr.Number, "")) { Merged = Merged.Contains(pr) };
        }

        public virtual Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([]);
        }

        public virtual Task<string> Login(CancellationToken ct = default)
        {
            return Task.FromResult("harness");
        }

        public virtual Task<IReadOnlyList<string>> Files(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public List<(int Pr, string Body)> Said { get; } = [];

        public virtual Task Comment(int pr, string body)
        {
            Said.Add((pr, body));
            return Task.CompletedTask;
        }

        public List<(string Branch, string Title, string Body)> Opened { get; } = [];

        public List<string?> Onto { get; } = [];

        public Task<int> CreatePr(string branch, string title, string body, CancellationToken ct = default, string? onto = null)
        {
            Opened.Add((branch, title, body));
            Onto.Add(onto);
            return Task.FromResult(100 + Opened.Count);
        }

        public List<(int Pr, string Why)> Closed { get; } = [];

        public Task ClosePr(int pr, string why, CancellationToken ct = default)
        {
            Closed.Add((pr, why));
            Open.RemoveAll(p => p.Number == pr);
            return Task.CompletedTask;
        }

        public Task Retarget(int pr, string onto, CancellationToken ct = default)
        {
            Bases[pr] = onto;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<int>> PrsFrom(string branch, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<int>>([.. Open.Concat(Merged).Concat(Shut).Where(p => p.Head == branch).Select(p => p.Number)]);
        }

        public virtual Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public virtual Task<bool> DeletesMergedHeads(CancellationToken ct = default)
        {
            return Task.FromResult(false);
        }

        public Merge? Landed { get; set; }

        // A story's own merge, where it differs from Landed.
        public Dictionary<int, Merge?> Merges { get; } = [];

        public Task<Merge?> MergeOf(int story, CancellationToken ct = default)
        {
            return Task.FromResult(Merges.TryGetValue(story, out var merge) ? merge : Landed);
        }

        // No CI runs outside the harness here.
        public virtual Task<CiState> Ci(string branch, string sha, CancellationToken ct = default)
        {
            return Task.FromResult(CiState.Pending);
        }

        public virtual Task<int> RerunFailed(string sha, CancellationToken ct = default)
        {
            return Task.FromResult(0);
        }

        public virtual Task<CiFailure?> Failure(string sha, CancellationToken ct = default)
        {
            return Task.FromResult<CiFailure?>(null);
        }

        public virtual Task<CiFailure?> MainFailure(CancellationToken ct = default)
        {
            return Task.FromResult<CiFailure?>(null);
        }

        public Task<string> Head(string branch, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public virtual Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlySet<string>> RunningWorkflows(CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<int> RunsSince(string workflow, DateTimeOffset at, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task Dispatch(string workflow, object inputs, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task CreateRelease(string tag, CancellationToken ct = default, string? previous = null, bool latest = true)
        {
            throw new NotSupportedException();
        }

        // The story a merged PR names, by its title (`app#41: ...`) or its branch (`story/app-41`, its carry's).
        public Task<IReadOnlyList<(int Story, PrRef Pr)>> MergedInto(string prefix, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<(int, PrRef)>>([.. Merged.Where(pr => pr.Base.StartsWith(prefix, StringComparison.Ordinal))
                .Select(pr => (Story: System.Text.RegularExpressions.Regex.Match($"{pr.Title} {pr.Head}", @"#(\d+):|-(\d+)(-carry)?$"), Pr: pr)).Where(m => m.Story.Success)
                .Select(m => (int.Parse(m.Story.Groups[1].Success ? m.Story.Groups[1].Value : m.Story.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), m.Pr))]);
        }

        public async Task<IReadOnlyList<string>> Branches(string prefix, CancellationToken ct = default)
        {
            if (!Directory.Exists(remote)) return [];
            return [.. (await Shell.Git(remote, "for-each-ref", "--format=%(refname:short)", $"refs/heads/{prefix}")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        }

        // The newest tag the code host answers with, whatever prefix is asked for.
        public string? Newest { get; set; }

        public Task<string?> NewestTag(string prefix, CancellationToken ct = default)
        {
            return Task.FromResult(Newest);
        }

        public List<(string Tag, string File)> Attached { get; } = [];

        // Whether each published tag was to be the repository's latest release.
        public Dictionary<string, bool> Latest { get; } = [];

        public Task PublishRelease(string tag, IReadOnlyList<string> files, CancellationToken ct = default, bool latest = true)
        {
            Latest[tag] = latest;
            Attached.AddRange(files.Select(f => (tag, Path.GetFileName(f))));
            return Task.CompletedTask;
        }

        public List<(string Branch, string Path, string Content)> Committed { get; } = [];

        // The commit each branch was cut at, when not the default branch's head.
        public Dictionary<string, string> CutAt { get; } = [];

        public Task<string> Commit(string branch, string path, string content, string message, CancellationToken ct = default, string? from = null)
        {
            if (from is not null) CutAt[branch] = from;
            Committed.Add((branch, path, content));
            return Task.FromResult($"{Committed.Count:x40}");
        }

        public async Task<bool> Holds(string reference, string sha, CancellationToken ct = default)
        {
            return (await Shell.Run("git", ["merge-base", "--is-ancestor", sha, reference], remote)).ExitCode == 0;
        }

        public Task<IReadOnlyList<Merge>> Changes(string path, DateTimeOffset since, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public virtual Task<string?> FileAt(string path, string reference, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<string?> Variable(string name, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }
    }

    // A seat that commits one file in its slot (none when path is null), leaves the PR's words when it
    // has any, then dies or returns.
    sealed class Seat(string? path, Exception? dies, string? words = null, Action<string>? meanwhile = null) : IAgent
    {
        public string Committed { get; private set; } = "";

        public string? Base { get; private set; }

        public int Runs { get; private set; }

        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            Runs++;
            Base = run.Env.GetValueOrDefault("HARNESS_BASE_BRANCH");
            if (words is not null) await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", "pr.md"), words, ct);
            if (path is not null)
            {
                var file = Path.Combine(run.WorkDir, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, "on: push\n", ct);
                await Shell.Git(run.WorkDir, "add", "-A", "--", path);
                await Shell.Git(run.WorkDir, "commit", "-q", "-m", "work");
                Committed = await Shell.Git(run.WorkDir, "rev-parse", "HEAD");
            }
            meanwhile?.Invoke(run.WorkDir);
            if (dies is not null) throw dies;
            return new AgentResult(0, false, null, false, null);
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    internal sealed class Lines : ILoggerFactory, ILogger
    {
        public List<(LogLevel Level, string Text)> Written { get; } = [];

        public ILogger CreateLogger(string categoryName)
        {
            return this;
        }

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Written) Written.Add((logLevel, formatter(state, exception)));
        }
    }

    async Task Seed()
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Shell.Git(seed, "checkout", "-q", "-b", "main");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "M");
        await Shell.Git(seed, "push", "-q", "origin", "main");
    }

    // A pre-receive hook on the remote that refuses every ref matching the shell pattern.
    void Refuse(string pattern)
    {
        var hook = Path.Combine(Remote, "hooks", "pre-receive");
        Executable.Write(hook, $"#!/bin/sh\nwhile read old new ref; do case \"$ref\" in {pattern}) exit 1;; esac; done\nexit 0\n");
    }

    async Task<string?> RemoteHead(string branch)
    {
        var r = await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/heads/{branch}"], Remote);
        return r.ExitCode == 0 ? r.Output.Trim() : null;
    }

    FileRepository? _repo;

    // The waits a job asked for, none of them slept.
    readonly List<TimeSpan> _waits = [];

    FileRepository Repo => _repo ??= new FileRepository(Remote);

    async Task<JobOutcome> Run(IAgent seat, MemoryBoard board, Lines logs, WorkerOptions? worker = null, string? runCodeAs = null, WorkItem? item = null, IStoryLock? locks = null, bool gate = false, bool lost = false, BuildOptions? build = null, ILaneEnvironment? lane = null, BuildLeases? leases = null, WorkItem? within = null, CancellationToken stop = default, TimeSpan? guardTime = null, PressureReading? pressure = null, Action<HarnessOptions>? configure = null)
    {
        var options = new HarnessOptions
        {
            RunCodeAs = runCodeAs,
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app", Build = build }],
            ProtectedPaths = [".github/workflows/**"],
            Seats = { ["gru"] = new AgentOptions { Signature = "— Gru", Model = "m", Prompt = "build __ISSUE__" } },
            Workers = { ["develop"] = worker ?? new WorkerOptions { Type = "Develop", Seat = "gru" }, ["release-acme"] = new WorkerOptions { Type = "Release", Product = "Acme", Workflow = "release-acme.yml", Enabled = false } },
        };
        configure?.Invoke(options);
        var repo = Repo;
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com") { RunsAs = runCodeAs };
        // A routed repository of its own CI goes beside the default one.
        if (repo.Name != "acme/app") options.Repositories.Add(new RepositoryOptions { Name = repo.Name, Label = "area:lib" });
        if (gate) options.Workers["verify"] = new WorkerOptions { Type = "Verify", Seat = "gru" };
        IReadOnlyList<(IRepository, RepositoryOptions)> set = repo.Name != "acme/app"
            ? [(new FileRepository(Remote), options.Repositories[0]), (repo, options.Repositories[1])]
            : [(repo, options.Repositories[0])];
        var repos = new RepositorySet(set);
        repos.Fixes(_fixes);
        var ctx = new JobContext(board, repos, new Dictionary<string, Workspace> { ["acme/app"] = workspace, [repo.Name] = workspace },
            seat, options, lane is null ? [] : [lane], logs, leases ?? new BuildLeases(1))
        {
            Locks = locks,
            Delay = (span, _) => { _waits.Add(span); return Task.CompletedTask; },
            Pressure = new FixedPressure(pressure),
            Builder = Builders.For(build, () => options.BuildNodes) is { } builder && guardTime is { } most ? CutGuards.Of(builder, most) : Builders.For(build, () => options.BuildNodes),
        };
        var job = new DevJob(item ?? new WorkItem(WorkKind.Dev, 1, null, "rest", "rest", Worker: "develop"), ctx, new JobHistory(Path.Combine(_root, "history")));
        if (lost) ctx.Lose(job.Item);
        using var step = within is null ? null : ctx.Within(job.Item, within);
        return await job.Run(1, Path.Combine(_root, "job.log"), stop);
    }

    static MemoryBoard Board()
    {
        var board = new MemoryBoard();
        board.Add(1, title: "a story", stage: Stages.Ready);
        return board;
    }

    // A seat that commits nothing and ends with one file, and a close-pr.md beside it when close is given.
    sealed class Asking(string file = "ruling.md", string words = "Where does the fix land? 1. the Stack 2. here — I'd pick 1.", string? close = null) : IAgent
    {
        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", file), words, ct);
            if (close is not null) await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", "close-pr.md"), close, ct);
            return new AgentResult(0, false, null, false, null);
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    // With a PR open its `stalled` is the route an analysis takes it by, said as one: no stall.
    void Routed(MemoryBoard board, bool open)
    {
        Assert.Equal(open, board.Cards[1].Labels.Contains(Labels.Stalled));
        Assert.Equal(open, board.Cards[1].Comments.Any(c => c.Body.Contains(Markers.ElsewhereAsked)));
        if (open) Assert.True(board.Labeled[(1, Labels.Stalled)] <= board.Cards[1].Comments.Last(c => c.Body.Contains(Markers.ElsewhereAsked)).At);
        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain(Markers.Voyage, c.Body));
        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain(Markers.HandHeld, c.Body));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReleaseRedsQuestionGoesToTheAnalystWithNoHold(bool open)
    {
        await Seed();
        if (open) Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = new MemoryBoard();
        board.Add(1, title: "Regression red on main (Acme)", stage: Stages.Ready);

        var outcome = await Run(new Asking(), board, new Lines());

        Assert.Equal("Reanalyze", outcome.Event);
        Assert.DoesNotContain(Labels.Ruling, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("Where does the fix land?"));
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("waits for no hand"));
        Routed(board, open);
    }

    // A release's red is fixed on main whatever release branch its cut opened: only the fix is carried there.
    [Fact]
    public async Task AReleaseRedIsBuiltOnMainWhateverBranchItsCutOpened()
    {
        await Seed();
        var seed = Path.Combine(_root, "seed");
        foreach (var day in new[] { "20261202", "20261203" })
        {
            await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", day);
            await Shell.Git(seed, "push", "-q", "origin", $"HEAD:refs/heads/release/acme/{day}");
        }
        var board = new MemoryBoard();
        board.Add(1, title: "Regression red on main (Acme)", stage: Stages.Ready);
        var seat = new Seat("src/fix.txt", null, "fix: the red\n\nWords.");

        var outcome = await Run(seat, board, new Lines());

        Assert.Equal("Opened", outcome.Event);
        Assert.Null(Assert.Single(Repo.Onto));
        Assert.Equal("main", seat.Base);
        Assert.Equal(await RemoteHead("main"), await Shell.Git(Remote, "rev-parse", $"{seat.Committed}^"));
    }

    [Fact]
    public async Task AnOrdinaryStorysPrGoesToTheDefaultBranch()
    {
        await Seed();
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:refs/heads/release/acme/20261203");
        var seat = new Seat("src/fix.txt", null, "feat: a story\n\nWords.");

        var outcome = await Run(seat, Board(), new Lines());

        Assert.Equal("Opened", outcome.Event);
        Assert.Null(Assert.Single(Repo.Onto));
        Assert.Equal("main", seat.Base);
    }

    // Story 1 under the release issue 7 of Acme, with this version; main one commit past where the line 1.3 stands.
    // Whether the board's last pass read an open fix release (RepositorySet.Fixes).
    bool _fixes;

    async Task<(MemoryBoard Board, string Line)> UnderARelease(string version, bool branch = true)
    {
        await Seed();
        _fixes = !ReleaseVersion.OpensLine(ReleaseVersion.Read(version)!);
        var seed = Path.Combine(_root, "seed");
        var line = (await Shell.Git(seed, "rev-parse", "HEAD")).Trim();
        if (branch) await Shell.Git(seed, "push", "-q", "origin", "HEAD:refs/heads/release/acme/1.3");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "later");
        await Shell.Git(seed, "push", "-q", "origin", "main");
        var board = Board();
        var release = board.Add(7, "Acme, a release", stage: Stages.Backlog, labels: ["release", "area:acme"]);
        release.Milestone = board.Titled($"acme/v{version}").Number;
        board.Cards[1].Milestone = release.Milestone;
        return (board, line);
    }

    static void Releases(HarnessOptions options)
    {
        options.Board.ReleaseLabel = "release";
        options.Products["acme"] = new ProductOptions { Name = "Acme", Labels = ["area:acme"] };
    }

    // Where no pass read an open fix release and no checkout held a line's branch, a voyage asks nothing of lines:
    // the board is not read for the story's release, and its labels no more than the landing reads them.
    [Fact]
    public async Task WithNoLineKnownAVoyageDoesNotReadTheBoardForTheStorysRelease()
    {
        await Seed();
        var board = Board();
        var seat = new Seat("src/work.txt", null, "feat: work\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(0, board.StoriesReads);
    }

    [Fact]
    public async Task WithNoLineKnownALandedStoryIsFoundSoWithOneReadOfItsLabels()
    {
        await Seed();
        var board = Board();
        board.Cards[1].Stage = Stages.InProgress;
        Repo.Merged.Add(new PrRef(7, "done", "story/app-1", DateTimeOffset.UtcNow.AddDays(-1), "acme/app"));

        var outcome = await Run(new Seat(null, null), board, new Lines(), configure: Releases);

        Assert.Equal("already landed", outcome.Summary);
        Assert.Equal(1, board.LabelReads);
        Assert.Equal(1, Repo.MergedReads);
    }

    // A line's branch on the remote, which the voyage's checkout holds, is enough: the story's merge into a line is carried
    // though no open fix release is on the board.
    [Fact]
    public async Task ALinesBranchInTheCheckoutIsEnoughForAStoryThatOwesMainToBeCarried()
    {
        var (board, _) = await UnderARelease("1.3.1");
        _fixes = false;
        board.Cards.Remove(7);
        await MergedOnTheLine();
        var seat = new Seat("src/other.txt", null, "fix: something else\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(0, seat.Runs);
        Assert.Equal("story/app-1-carry", Assert.Single(Repo.Opened).Branch);
    }

    [Fact]
    public async Task AStoryOfAFixReleaseIsBuiltOnItsLinesBranchAndItsPrGoesThere()
    {
        var (board, line) = await UnderARelease("1.3.1");
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal("release/acme/1.3", Assert.Single(Repo.Onto));
        Assert.Equal("release/acme/1.3", seat.Base);
        Assert.Equal(line, await Shell.Git(Remote, "rev-parse", $"{seat.Committed}^"));
    }

    // A story built on main that then takes a fix's milestone has a branch born on main: continued on the line, its PR
    // would bring main's commits into the line. The voyage starts from the line's tip, and the old work is kept.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoryBranchBornOnMainIsNotContinuedOnTheLineAndItsWorkIsKept(bool onMain)
    {
        var (board, line) = await UnderARelease("1.3.1");
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "checkout", "-q", "-b", "story/app-1", onMain ? "main" : line);
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "earlier work");
        await Shell.Git(seed, "push", "-q", "origin", "story/app-1");
        var old = (await Shell.Git(seed, "rev-parse", "HEAD")).Trim();
        await Shell.Git(seed, "checkout", "-q", "main");
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(onMain ? line : old, (await Shell.Git(Remote, "rev-parse", $"{seat.Committed}^")).Trim());
        Assert.Equal(onMain ? old : null, await RemoteHead("rescue/app-1"));
        Assert.Equal(onMain, board.Cards[1].Comments.Any(c => c.Body.Contains("was born on `main`, not on `release/acme/1.3`", StringComparison.Ordinal) && c.Body.Contains("kept at `rescue/app-1`", StringComparison.Ordinal)));
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("was born on", StringComparison.Ordinal) && c.Body.Contains(Markers.Voyage, StringComparison.Ordinal));
    }

    // The seat of a voyage that did not go on from the old branch leaves its PR's words and no commit: the branch on
    // the remote is still the one born on main, and no PR is opened from it.
    [Fact]
    public async Task AVoyageThatLeftNoCommitOpensNoPrFromABranchItDidNotGoOnFrom()
    {
        var (board, _) = await UnderARelease("1.3.1");
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "checkout", "-q", "-b", "story/app-1", "main");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "earlier work");
        await Shell.Git(seed, "push", "-q", "origin", "story/app-1");
        await Shell.Git(seed, "checkout", "-q", "main");

        await Run(new Seat(null, null, "fix: the price\n\nWords."), board, new Lines(), configure: Releases);

        Assert.Empty(Repo.Opened);
    }

    // Work a refused voyage left on this machine while the story was built on main, with no branch on the remote: once
    // the story takes a fix's milestone and the screen is lifted it is not delivered into the line. It waits at the
    // rescue ref, said once, and a seat builds on the line.
    [Fact]
    public async Task WorkKeptOnThisMachineAndBornOnMainIsNotDeliveredIntoTheLine()
    {
        var (board, line) = await UnderARelease("1.3.1");
        var fix = board.Cards[1].Milestone;
        board.Cards[1].Milestone = null;
        var refused = new Seat(Workflow, null, "fix(stack): a workflow edit\n\nThe first builder's words.");
        await Run(refused, board, new Lines(), configure: Releases);
        board.Cards[1].Milestone = fix;
        Allow(board);
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(1, seat.Runs);
        Assert.Equal(line, (await Shell.Git(Remote, "rev-parse", $"{seat.Committed.Trim()}^")).Trim());
        Assert.Equal(refused.Committed.Trim(), await RemoteHead("rescue/app-1"));
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("was born on `main`, not on `release/acme/1.3`", StringComparison.Ordinal));
    }

    // What belongs to a fix is what wears its milestone. A story hung from the fix's release issue — the red its cut
    // filed, what QA found in it — is built on the line where it wears that milestone, and on the default branch
    // where it wears none: hanging there places nothing.
    [Theory]
    [InlineData(true, "release/acme/1.3")]
    [InlineData(false, null)]
    public async Task AStoryHungFromAFixsReleaseIssueIsBuiltOnItsLineOnlyWhereItWearsItsMilestone(bool wears, string? onto)
    {
        var (board, _) = await UnderARelease("1.3.1");
        board.Cards[7].Children.Add(1);
        if (!wears) board.Cards[1].Milestone = null;
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(onto, Assert.Single(Repo.Onto));
    }

    // A release that opens its line is cut from main, and so are its stories built; so is any story where no release label is set.
    [Theory]
    [InlineData("1.4", true)]
    [InlineData("1.3.1", false)]
    public async Task AStoryOfAnyOtherReleaseIsBuiltOnTheDefaultBranch(string version, bool label)
    {
        var (board, _) = await UnderARelease(version);
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: label ? Releases : null);

        Assert.Equal("Opened", outcome.Event);
        Assert.Null(Assert.Single(Repo.Onto));
        Assert.Equal("main", seat.Base);
        Assert.Equal(await RemoteHead("main"), await Shell.Git(Remote, "rev-parse", $"{seat.Committed}^"));
    }

    // Story 1's fix merged into the line 1.3 as PR 8: one commit there that writes src/fix.txt. Its sha.
    async Task<string> MergedOnTheLine(string? mains = null)
    {
        var seed = Path.Combine(_root, "seed");
        if (mains is not null) await Write(mains, "main's own");
        await Shell.Git(seed, "checkout", "-q", "-B", "line", "origin/release/acme/1.3");
        await Write("the fix\n", "fix: the price (#8)");
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:refs/heads/release/acme/1.3");
        var sha = (await Shell.Git(seed, "rev-parse", "HEAD")).Trim();
        await Shell.Git(seed, "checkout", "-q", "main");
        Repo.Merged.Add(new PrRef(8, "app#1: fix: the price", Story, DateTimeOffset.UtcNow.AddHours(-1), "acme/app", sha, "release/acme/1.3"));
        return sha;

        async Task Write(string text, string subject)
        {
            Directory.CreateDirectory(Path.Combine(seed, "src"));
            await File.WriteAllTextAsync(Path.Combine(seed, "src", "fix.txt"), text);
            await Shell.Git(seed, "add", "src/fix.txt");
            await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", subject);
            if (subject == "main's own") await Shell.Git(seed, "push", "-q", "origin", "main");
        }
    }

    // Merged into its line, the fix is owed to main: the next voyage picks it there, and no seat runs for a pick that applies.
    [Theory]
    [InlineData(Stages.Ready)]
    [InlineData(Stages.InProgress)]
    public async Task AFixMergedIntoItsLineIsPickedOntoMainAndItsPrOpenedWithNoSeat(string stage)
    {
        var (board, _) = await UnderARelease("1.3.1");
        var fix = await MergedOnTheLine();
        board.Cards[1].Stage = stage;
        var seat = new Seat("src/other.txt", null, "fix: something else\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(0, seat.Runs);
        var pr = Assert.Single(Repo.Opened);
        Assert.Equal("story/app-1-carry", pr.Branch);
        Assert.Equal("app#1: fix: the price", pr.Title);
        Assert.Contains($"Carry of the fix of app#1 as it merged into `release/acme/1.3` (`{fix[..8]}`; #8), onto `main`.", pr.Body);
        Assert.Contains("Picked with no hand in it.", pr.Body);
        Assert.Contains($"onto `main`.\n{Markers.Carried([8])}\n", pr.Body);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("harness:carried", StringComparison.Ordinal));
        Assert.Null(Assert.Single(Repo.Onto));
        var head = await RemoteHead("story/app-1-carry");
        Assert.Equal(await RemoteHead("main"), (await Shell.Git(Remote, "rev-parse", $"{head}^")).Trim());
        Assert.Contains($"(cherry picked from commit {fix})", await Shell.Git(Remote, "log", "-1", "--format=%B", head!));
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains(Markers.Carry(head!), StringComparison.Ordinal));
    }

    // A pick that does not apply is a builder's: seated on the carry's branch, from main, told why.
    [Fact]
    public async Task AFixThatDoesNotApplyOnMainSeatsTheBuilderOnItsCarryAndSaysWhy()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine(mains: "main wrote this\n");
        var seat = new Seat("src/carried.txt", null, "fix: the price, on main\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(1, seat.Runs);
        Assert.Equal("main", seat.Base);
        Assert.Equal("story/app-1-carry", Assert.Single(Repo.Opened).Branch);
        Assert.Null(Assert.Single(Repo.Onto));
        Assert.Equal(await RemoteHead("main"), (await Shell.Git(Remote, "rev-parse", $"{seat.Committed.Trim()}^")).Trim());
        var said = Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("does not apply on `main`", StringComparison.Ordinal)).Body;
        Assert.Contains("it conflicts in `src/fix.txt`", said);
        Assert.Contains("from `story/app-1-carry`", said);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("harness:carry:", StringComparison.Ordinal));
    }

    static Action<HarnessOptions> CarryRead(params string[] globs)
    {
        return options =>
        {
            Releases(options);
            options.Repositories[0].Build = new BuildOptions { CarryRead = [.. globs] };
            options.Texts.CarryListedNote = "Keep each migration's id.";
        };
    }

    // A pick that applies in text proves nothing of a file that must reach main as the line holds it: a builder checks it, and it is read.
    [Fact]
    public async Task ACleanPickThatTouchesAFileACarryIsAlwaysReadForSeatsTheBuilderOnThePickAndIsNotMarkedToLandUnread()
    {
        var (board, _) = await UnderARelease("1.3.1");
        var fix = await MergedOnTheLine();
        var seat = new Seat("src/checked.txt", null, "fix: the price, carried\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: CarryRead("docs/**", "**/fix.txt"));

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(1, seat.Runs);
        var pr = Assert.Single(Repo.Opened);
        Assert.Equal("story/app-1-carry", pr.Branch);
        Assert.Contains($"Carry of the fix of app#1 as it merged into `release/acme/1.3` (`{fix[..8]}`; #8), onto `main`.", pr.Body);
        Assert.Contains($"(cherry picked from commit {fix})", await Shell.Git(Remote, "log", "-1", "--format=%B", $"{seat.Committed.Trim()}^"));
        var said = Assert.Single(board.Cards[1].Comments, c => c.Body.Contains(Markers.CarryRead(fix), StringComparison.Ordinal)).Body;
        Assert.Contains("it touches files a carry is always read for", said);
        Assert.Contains("These files are carried under the same names as on `release/acme/1.3`, never re-created: `src/fix.txt`. Keep each migration's id.", said);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("harness:carry:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACleanPickThatTouchesNoListedFileIsOpenedWithNoSeatWhateverTheRepositoryLists()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine();
        var seat = new Seat("src/other.txt", null, "fix: something else\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: CarryRead("**/Migrations/**"));

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(0, seat.Runs);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("harness:carry:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACarryThatDoesNotApplyNamesTheListedFilesOfTheFixToo()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine(mains: "main wrote this\n");
        var seat = new Seat("src/carried.txt", null, "fix: the price, on main\n\nWords.");

        await Run(seat, board, new Lines(), configure: CarryRead("src/*.txt"));

        var said = Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("does not apply on `main`", StringComparison.Ordinal)).Body;
        Assert.Contains("never re-created: `src/fix.txt`. Keep each migration's id.", said);
    }

    [Fact]
    public async Task ACarryABuilderLeftUnfinishedIsGoneOnWithWhereItStood()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine(mains: "main wrote this\n");
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "half the carry");
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:refs/heads/story/app-1-carry");
        var left = await RemoteHead("story/app-1-carry");
        var seat = new Seat("src/carried.txt", null, "fix: the price, on main\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(left, (await Shell.Git(Remote, "rev-parse", $"{seat.Committed.Trim()}^")).Trim());
    }

    [Fact]
    public async Task AFixMainAlreadyHoldsIsNotCarriedAndTheStoryLands()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine(mains: "the fix\n");
        var seat = new Seat("src/other.txt", null, "fix: something else\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal(0, seat.Runs);
        Assert.Empty(Repo.Opened);
        Assert.Equal(Stages.Merged, board.Cards[1].Stage);
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("`main` already holds the change merged into `release/acme/1.3`", StringComparison.Ordinal));
        Assert.StartsWith("nothing to carry", outcome.Summary, StringComparison.Ordinal);
    }

    // The carry's PR is on the story as it was opened. Closed by a hand with no merge, it is not opened again: the story
    // takes `hand`, said once, and the carry is picked again when a hand lifts it.
    [Fact]
    public async Task ACarryAHandClosedIsNotOpenedAgainUntilAHandLiftsTheHold()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine();
        var seat = new Seat("src/other.txt", null, "fix: something else\n\nWords.");
        await Run(seat, board, new Lines(), configure: Releases);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("The carry to `main` is PR #101.", StringComparison.Ordinal) && c.Body.EndsWith(Markers.CarryPr(101), StringComparison.Ordinal));
        Repo.Shut.Add(new PrRef(101, "app#1: fix: the price", "story/app-1-carry", null, "acme/app"));
        board.Cards[1].Stage = Stages.Ready;

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.True(outcome.Idle);
        Assert.Single(Repo.Opened);
        Assert.Contains(Labels.Hand, board.Cards[1].Labels);
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
        Assert.Equal(Stages.Ready, board.Cards[1].Stage);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("PR #101, was closed with no merge", StringComparison.Ordinal));

        board.Cards[1].Labels.Remove(Labels.Hand);
        await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal(2, Repo.Opened.Count);
        Assert.Equal(0, seat.Runs);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("was closed with no merge", StringComparison.Ordinal));
    }

    // Settled, the merge is owed no more: sent back for more work, the story is built on its line again.
    [Fact]
    public async Task AStoryWhoseFixMainAlreadyHeldIsBuiltOnItsLineAgainWhenItComesBack()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine(mains: "the fix\n");
        await Run(new Seat("src/other.txt", null, "fix: something else\n\nWords."), board, new Lines(), configure: Releases);
        board.Cards[1].Stage = Stages.Ready;
        var seat = new Seat("src/more.txt", null, "fix: what QA found\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(1, seat.Runs);
        Assert.Equal("story/app-1", Assert.Single(Repo.Opened).Branch);
        Assert.Equal("release/acme/1.3", Assert.Single(Repo.Onto));
    }

    // A builder that says there is nothing to build on a carry it could not pick does not land the story: main lacks the fix.
    [Fact]
    public async Task ADoneOnACarryThatDoesNotApplyDoesNotLandTheStory()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine(mains: "main wrote this\n");

        var outcome = await Run(new Asking("done.md", "the line has it."), board, new Lines(), configure: Releases);

        Assert.NotEqual("Landed", outcome.Event);
        Assert.NotEqual(Stages.Merged, board.Cards[1].Stage);
    }

    // `no-carry` is a hand's word that main is owed nothing: the merge into the line is the story's landing.
    [Fact]
    public async Task AFixThatWearsNoCarryIsLandedByItsMergeIntoItsLine()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine();
        board.Cards[1].Stage = Stages.InProgress;
        board.Cards[1].Labels.Add(Labels.NoCarry);
        var seat = new Seat("src/other.txt", null, "fix: something else\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("already landed", outcome.Summary);
        Assert.Equal(Stages.Merged, board.Cards[1].Stage);
        Assert.Equal(0, seat.Runs);
        Assert.Empty(Repo.Opened);
    }

    // The label put on after the merge into the line, the story back in Ready for its carry: it lands there and then, with
    // no seat, and the merge is settled. Back in Ready after that, it is built as any story of its release.
    [Fact]
    public async Task AFixThatTakesNoCarryAfterItsLineHeldItLandsWithNoSeatAndIsBuiltAgainWhenItComesBack()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine();
        board.Cards[1].Labels.Add(Labels.NoCarry);
        var seat = new Seat("src/other.txt", null, "fix: something else\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("no-carry: its merge into release/acme/1.3 is its landing", outcome.Summary);
        Assert.Equal(Stages.Merged, board.Cards[1].Stage);
        Assert.Equal(0, seat.Runs);
        Assert.Empty(Repo.Opened);
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("its merge into `release/acme/1.3` (#8) is its landing", StringComparison.Ordinal) && c.Body.EndsWith(Markers.Carried([8]), StringComparison.Ordinal));

        board.Cards[1].Stage = Stages.Ready;
        await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal(1, seat.Runs);
        Assert.Equal("release/acme/1.3", Assert.Single(Repo.Onto));
    }

    // Back in Ready for its carry, the story's merge into the line is on its thread before the code host lists it:
    // a builder seated then would build again what merged. The job waits for the list, and carries once it shows.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStoryBackForItsCarryWaitsWhileTheCodeHostDoesNotListItsMergeIntoTheLine(bool listed)
    {
        var (board, _) = await UnderARelease("1.3.1");
        if (listed) await MergedOnTheLine();
        board.Cards[1].Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Merged into `release/acme/1.3`: PR #8. — Bob\n{Markers.LineMerged(8)}", "harness"));
        var seat = new Seat("src/other.txt", null, "fix: again\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal(0, seat.Runs);
        Assert.Equal(listed ? "Opened" : null, outcome.Event);
        Assert.Equal(listed ? ["story/app-1-carry"] : [], Repo.Opened.Select(pr => pr.Branch));
        if (!listed) Assert.Equal("waits for the code host to list PR #8, merged into its line: its carry is made then", outcome.Summary);
        if (!listed) Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
    }

    // A hand's rebase merge leaves the PR's commits on the line, and the merge the code host names is the last one:
    // picked with no seat, main would take that commit alone. The carry is a builder's, told why, and is read.
    [Fact]
    public async Task AMergeIntoTheLineThatIsNoSquashOfItsPrIsCarriedByABuilderAndNotLandedUnread()
    {
        var (board, _) = await UnderARelease("1.3.1");
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "checkout", "-q", "-B", "line", "origin/release/acme/1.3");
        foreach (var part in new[] { "one", "two" })
        {
            Directory.CreateDirectory(Path.Combine(seed, "src"));
            await File.WriteAllTextAsync(Path.Combine(seed, "src", $"{part}.txt"), part);
            await Shell.Git(seed, "add", "src");
            await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", $"fix: part {part}");
        }
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:refs/heads/release/acme/1.3");
        Repo.Merged.Add(new PrRef(8, "app#1: fix: the price", Story, DateTimeOffset.UtcNow.AddHours(-1), "acme/app", (await Shell.Git(seed, "rev-parse", "HEAD")).Trim(), "release/acme/1.3"));
        await Shell.Git(seed, "checkout", "-q", "main");
        var seat = new Seat("src/one.txt", null, "fix: the price, carried\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(1, seat.Runs);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("#8 did not merge into `release/acme/1.3` as one squash commit that names its PR", StringComparison.Ordinal));
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("harness:carry:", StringComparison.Ordinal));
    }

    // What an earlier carry of the story left on the remote under the carry's name holds nothing of a merge made
    // after it: the new carry does not go on from it, and its push replaces it.
    [Fact]
    public async Task ACarryBranchLeftByAnEarlierCarryIsNotGoneOnWith()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine();
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "checkout", "-q", "-b", "story/app-1-carry", "main");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "an earlier carry");
        await Shell.Git(seed, "push", "-q", "origin", "story/app-1-carry");
        var left = (await Shell.Git(seed, "rev-parse", "HEAD")).Trim();
        await Shell.Git(seed, "checkout", "-q", "main");
        Repo.Merged[0] = Repo.Merged[0] with { MergedAt = DateTimeOffset.UtcNow.AddMinutes(5) };
        var seat = new Seat("src/checked.txt", null, "fix: the price, carried\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: CarryRead("**/fix.txt"));

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(1, seat.Runs);
        Assert.Contains("(cherry picked from commit ", await Shell.Git(Remote, "log", "-1", "--format=%B", $"{seat.Committed.Trim()}^"));
        Assert.Equal((await RemoteHead("main"))!, (await Shell.Git(Remote, "rev-parse", $"{seat.Committed.Trim()}^^")).Trim());
        Assert.NotEqual(0, (await Shell.Run("git", ["merge-base", "--is-ancestor", left, (await RemoteHead("story/app-1-carry"))!], Remote)).ExitCode);
    }

    // The label put on while the carry is open and red: the round asked for the red mends nothing — the carry is
    // closed as it stands, and the merge into the line is the story's landing.
    [Fact]
    public async Task AFixThatTakesNoCarryWhileItsCarryIsRedHasItClosedByTheRoundAskedForTheRed()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine();
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "push", "-q", "origin", "main:refs/heads/story/app-1-carry");
        Repo.Open.Add(new PrRef(7, "app#1: fix: the price", "story/app-1-carry", null, "acme/app"));
        board.Cards[1].Stage = Stages.InProgress;
        board.Cards[1].Labels.Add(Labels.NoCarry);
        var seat = new Seat("src/other.txt", null, "fix: something else\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases, item: Round(await RemoteHead("story/app-1-carry")));

        Assert.Equal("no-carry: its merge into release/acme/1.3 is its landing", outcome.Summary);
        Assert.Equal(0, seat.Runs);
        Assert.Equal(7, Assert.Single(Repo.Closed).Pr);
        Assert.Equal(Stages.Merged, board.Cards[1].Stage);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.EndsWith(Markers.Carried([8]), StringComparison.Ordinal));
    }

    // A line cut before lines had branches: its branch is made where its newest version was tagged, whatever main and later lines hold.
    [Fact]
    public async Task AStoryOfAFixReleaseWhoseLineWasCutBeforeItHadABranchIsBuiltOnOneMadeAtTheLinesNewestTag()
    {
        var (board, first) = await UnderARelease("1.3.2", branch: false);
        var seed = Path.Combine(_root, "seed");
        var patched = await RemoteHead("main");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "the next line");
        await Shell.Git(seed, "tag", "acme/v1.3.0", first);
        await Shell.Git(seed, "tag", "acme/v1.3.1", patched!);
        await Shell.Git(seed, "tag", "acme/v1.4.0");
        await Shell.Git(seed, "push", "-q", "origin", "main", "acme/v1.3.0", "acme/v1.3.1", "acme/v1.4.0");
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(patched, await RemoteHead("release/acme/1.3"));
        Assert.Equal("release/acme/1.3", Assert.Single(Repo.Onto));
        Assert.Equal(patched, (await Shell.Git(Remote, "rev-parse", $"{seat.Committed.Trim()}^")).Trim());
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains(Markers.LineMissing, StringComparison.Ordinal));
    }

    // An automatic cut's number is a patch too, and its milestone is the stamp of what shipped: a story back from
    // QA that wears it — closed, or open with its version out — is no fix of a line. It is built on the default
    // branch and no line's branch is made for it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoryThatWearsTheMilestoneOfAVersionAlreadyOutIsBuiltOnTheDefaultBranch(bool closed)
    {
        var (board, first) = await UnderARelease("1.3.1", branch: false);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "tag", "acme/v1.3.0", first);
        await Shell.Git(seed, "tag", "acme/v1.3.1");
        await Shell.Git(seed, "push", "-q", "origin", "acme/v1.3.0", "acme/v1.3.1");
        var stamp = board.Cards[1].Milestone!.Value;
        if (closed) board.Plans[stamp] = board.Plans[stamp] with { Open = false };
        else Repo.Newest = "acme/v1.3.1";
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Null(Assert.Single(Repo.Onto));
        Assert.Null(await RemoteHead("release/acme/1.3"));
    }

    // An open fix milestone needs no release issue to be built: the first story taken of it opens its line's
    // branch at the line's newest tag and is built there.
    [Fact]
    public async Task TheFirstStoryOfAFixMilestoneWithNoReleaseIssueOpensItsLinesBranch()
    {
        var (board, first) = await UnderARelease("1.3.1", branch: false);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "tag", "acme/v1.3.0", first);
        await Shell.Git(seed, "push", "-q", "origin", "acme/v1.3.0");
        board.Cards.Remove(7);
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(first, await RemoteHead("release/acme/1.3"));
        Assert.Equal("release/acme/1.3", Assert.Single(Repo.Onto));
        Assert.Equal(first, (await Shell.Git(Remote, "rev-parse", $"{seat.Committed.Trim()}^")).Trim());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoryOfAFixReleaseWhoseLineHasNoBranchIsNotBuiltAndSaysSoOnce(bool filed)
    {
        var (board, _) = await UnderARelease("1.3.1", branch: false);
        if (!filed) board.Cards.Remove(7);
        var seat = new Seat("src/fix.txt", null, "fix: the price\n\nWords.");

        var outcome = await Run(seat, board, new Lines(), configure: Releases);
        var again = await Run(seat, board, new Lines(), configure: Releases);

        Assert.True(outcome.Idle);
        Assert.Equal("waits for release/acme/1.3: the line of 1.3.1 has no branch, and no tag to make it at", outcome.Summary);
        Assert.Equal(outcome.Summary, again.Summary);
        Assert.Equal(0, seat.Runs);
        Assert.Empty(Repo.Opened);
        Assert.Equal(Stages.Ready, board.Cards[1].Stage);
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
        var said = Assert.Single(board.Cards[1].Comments).Body;
        Assert.Contains("the fix release `1.3.1`, whose stories are built on `release/acme/1.3`", said);
        Assert.Contains(Markers.LineMissing, said);
    }

    [Fact]
    public async Task AChangeThatBelongsInAnotherRepositoryGoesToTheAnalystWithNoHold()
    {
        await Seed();
        var board = Board();

        var outcome = await Run(new Asking("elsewhere.md", "The column's rule lives in nsail-stack: the Stack change lands first."), board, new Lines());

        Assert.Equal("Reanalyze", outcome.Event);
        Assert.DoesNotContain(Labels.Ruling, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("lives in nsail-stack"));
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnElsewhereOnAnOpenPrMarksTheStoryStalledAndAskedWithNoVoyageCounted()
    {
        await Seed();
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();

        var first = await Run(new Asking("elsewhere.md", "What is left belongs in the harness."), board, new Lines());
        var second = await Run(new Asking("elsewhere.md", "Still the harness's."), board, new Lines());
        var third = await Run(new Asking("elsewhere.md", "Once more."), board, new Lines());

        Assert.All(new[] { first, second, third }, o => Assert.Equal("Reanalyze", o.Event));
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains(Markers.ElsewhereAsked));
        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain(Markers.Voyage, c.Body));
    }

    [Fact]
    public async Task AProductsRedsElsewhereIsAskedWithNoPrAndNoStall()
    {
        await Seed();
        var board = Board();
        board.Cards[1].Title = "Regression red on main (Acme)";

        await Run(new Asking("elsewhere.md", "The fix is the library's."), board, new Lines());

        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains(Markers.ElsewhereAsked));
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    [Fact]
    public async Task AStoryAlreadyOnMainClosesItsPrAndGoesToTheAnalystWithNoVoyageCounted()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();
        var head = await RemoteHead(Story);

        var first = await Run(new Asking("done.md", "main ya tiene esto: `3f1c2a9b` (nsail#4601, PR #4688); cierro #7", "7\nSuperseded by PR #4688."), board, new Lines(), item: Round(head));
        var second = await Run(new Asking("done.md", "main still has it."), board, new Lines());
        var third = await Run(new Asking("done.md", "main still has it, once more."), board, new Lines());

        Assert.Equal("Reanalyze", first.Event);
        Assert.False(first.Failed);
        Assert.Equal([7], Repo.Closed.Select(c => c.Pr));
        Assert.Contains("Superseded by PR #4688.", Repo.Closed[0].Why);
        Assert.Equal("Reanalyze", second.Event);
        Assert.Equal("Reanalyze", third.Event);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("main ya tiene esto: `3f1c2a9b`"));
        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain(Markers.Voyage, c.Body));
    }

    [Fact]
    public async Task ADoneWithAPrStillOpenIsRoutedToTheAnalystWithNoVoyageCounted()
    {
        await Seed();
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();

        var outcome = await Run(new Asking("done.md", "main ya tiene esto: `3f1c2a9b`."), board, new Lines());

        Assert.Equal("Reanalyze", outcome.Event);
        Assert.Empty(Repo.Closed);
        Routed(board, open: true);
    }

    // Held as the analyst's `hand` holds it: with a PR open or none, a release red too.
    [Theory]
    [InlineData("a story", false)]
    [InlineData("a story", true)]
    [InlineData("Regression red on main (Acme)", false)]
    [InlineData("Regression red on main (Acme)", true)]
    public async Task ABuilderThatAsksForAHandHoldsTheStoryAndCountsNoVoyage(string title, bool open)
    {
        await Seed();
        if (open) Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = new MemoryBoard();
        board.Add(1, title: title, stage: Stages.Ready);

        var outcome = await Run(new Asking("hand.md", "Para una mano: agregar `rehearsal` a esta historia.\n\nNo seat sets that label."), board, new Lines());

        Assert.Equal("Held", outcome.Event);
        Assert.False(outcome.Failed);
        await HeldForAHand(board, outcome, "Para una mano: agregar `rehearsal` a esta historia.");
    }

    static async Task HeldForAHand(MemoryBoard board, JobOutcome outcome, string first)
    {
        var card = board.Cards[1];
        Assert.Equal([Stages.Analyze], JobEvents.Actions(WorkerTypes.All["Develop"].Defaults, outcome).Select(a => a.Action.MoveTo));
        Assert.Equal([Labels.Stalled], card.Labels);
        Assert.True(await board.HeldForHand(1, new Markers("harness:review"), "harness"));
        Assert.Equal(first, card.Comments.Single(c => c.Body.Contains(Markers.HandHeld)).Body.Split('\n')[0]);
        Assert.All(card.Comments, c => Assert.DoesNotContain(Markers.Voyage, c.Body));
    }

    [Fact]
    public async Task WhatABuilderThatAsksForAHandCommittedIsPushedFirst()
    {
        await Seed();
        var board = Board();
        var seat = new Seat("src/half.txt", null, meanwhile: dir => File.WriteAllText(Path.Combine(dir, ".voyage", "out", "hand.md"), "Para una mano: la clave."));

        var outcome = await Run(seat, board, new Lines());

        await HeldForAHand(board, outcome, "Para una mano: la clave.");
        Assert.Equal(seat.Committed, await RemoteHead(Story));
        Assert.Empty(Repo.Opened);
    }

    [Fact]
    public async Task ACloseThatNamesAPrNotTheStorysOwnIsRefusedOutLoud()
    {
        await Seed();
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();

        await Run(new Asking("done.md", "main has it.", "9\nSuperseded."), board, new Lines());

        Assert.Empty(Repo.Closed);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("PR #9, which is not a PR of this story"));
    }

    [Fact]
    public async Task ADoneOnAStoryWhoseOwnMergeIsOnMainLands()
    {
        await Seed();
        var board = Board();
        Repo.Merged.Add(new PrRef(7, "done", Story, DateTimeOffset.UtcNow.AddDays(-1), "acme/app"));

        var outcome = await Run(new Asking("done.md", "main has it."), board, new Lines());

        Assert.Equal("Landed", outcome.Event);
    }

    // Every turn that leaves the builder's words says when it started, where its words go: the next turn's dossier is cut there.
    static void SaysItsTurn(string body, DateTimeOffset before)
    {
        var at = new Markers("harness:review").TurnFromOf("harness", body, "harness");
        Assert.NotNull(at);
        Assert.InRange(at.Value, before, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task ATurnThatOpensAPrSaysWhenItStartedInItsDescription()
    {
        await Seed();
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var outcome = await Run(new Seat("src/fix.txt", null, "feat: a story\n\nWords."), Board(), new Lines());

        Assert.Equal("Opened", outcome.Event);
        SaysItsTurn(Assert.Single(Repo.Opened).Body, before);
    }

    [Fact]
    public async Task ATurnThatPushesToAnOpenPrSaysWhenItStartedOnIt()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var outcome = await Run(new Seat("src/fix.txt", null, "Fixed the finding."), Board(), new Lines(), item: Round(await RemoteHead(Story)));

        Assert.Equal("Pushed", outcome.Event);
        var said = Repo.Said[^1];
        Assert.Contains("Fixed the finding.", said.Body);
        SaysItsTurn(said.Body, before);
    }

    // A question is told from the builder's other words by its mark: it binds every later turn.
    [Theory]
    [InlineData("ruling.md")]
    [InlineData("handoff.md")]
    [InlineData("wall.md")]
    public async Task ATurnThatEndsInWordsOnTheStorySaysWhenItStartedAndAQuestionSaysItIsOne(string file)
    {
        await Seed();
        var board = Board();
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        await Run(new Asking(file, "Left at the dossier."), board, new Lines());

        var said = board.Cards[1].Comments.Single(c => c.Body.Contains("Left at the dossier."));
        SaysItsTurn(said.Body, before);
        Assert.Equal(file == "ruling.md", new Markers("harness:review").Says(said, Markers.Asked, "harness"));
    }

    [Fact]
    public async Task AnOrdinaryStorysQuestionStillWaitsForAHand()
    {
        await Seed();
        var board = Board();

        var outcome = await Run(new Asking(), board, new Lines());

        Assert.Equal("Ruling", outcome.Event);
    }

    // `blocked` with nothing linked is lifted by nothing: a wall with no story to link, itself or a number that is none, is a hand's.
    [Theory]
    [InlineData("The store's key expired.")]
    [InlineData("The store's key expired. Blocked by #999")]
    [InlineData("The store's key expired. Blocked by #1")]
    public async Task AWallThatNamesNoStoryIsHeldForAHandWithItsWords(string words)
    {
        await Seed();
        var board = Board();

        var outcome = await Run(new Asking("wall.md", words), board, new Lines());

        Assert.Equal("Held", outcome.Event);
        await HeldForAHand(board, outcome, words);
        Assert.Contains("— Gru", Assert.Single(board.Cards[1].Comments).Body);
        Assert.Empty(board.Cards[1].Blockers);
    }

    // The rule that lifts `blocked` off landed blockers sends it to the analysis.
    [Fact]
    public async Task AWallThatNamesAStoryAlreadyLandedIsLinkedAndWalled()
    {
        await Seed();
        var board = Board();
        board.Add(2, title: "other", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow);

        var outcome = await Run(new Asking("wall.md", "Blocked by #2"), board, new Lines());

        Assert.Equal("Walled", outcome.Event);
        Assert.Equal([2], board.Cards[1].Blockers);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWallOnAReleaseRedGoesToTheAnalystWithNoHold(bool open)
    {
        await Seed();
        if (open) Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = new MemoryBoard();
        board.Add(1, title: "CI red on main", stage: Stages.Ready);

        var outcome = await Run(new Asking("wall.md", "main is red from another story"), board, new Lines());

        Assert.Equal("Reanalyze", outcome.Event);
        Assert.DoesNotContain(Labels.Ruling, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("waits for no hand"));
        Routed(board, open);
    }

    // Before a voyage, words link only where no analysis filed the story's blockers: one a hand took off stays off.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStorysWordsLinkABlockerBeforeItsVoyageOnlyWhereNoAnalysisShapedIt(bool shaped)
    {
        await Seed();
        var board = Board();
        board.Cards[1].Body = "Blocked by #2";
        board.Add(2, title: "other", stage: Stages.Ready);
        if (shaped) board.Cards[1].Comments.Add(new StoryComment(DateTimeOffset.UtcNow, "**Waits** — #2, a rebase, not a wait.\n\n— Timo", board.Actor));

        await Run(new Asking("handoff.md", "Nothing changed."), board, new Lines(), configure: o =>
        {
            o.Seats["timo"] = new AgentOptions { Signature = "— Timo", Model = "m", Prompt = "analyze" };
            o.Workers["analyze"] = new WorkerOptions { Type = "Analyze", Seat = "timo" };
        });

        int[] linked = shaped ? [] : [2];
        Assert.Equal(linked, board.Cards[1].Blockers);
    }

    [Fact]
    public async Task AWallLinksTheBlockerItNamesSoTheBlockedRuleCanLiftIt()
    {
        await Seed();
        var board = Board();
        board.Add(2, title: "other", stage: Stages.Ready);

        var outcome = await Run(new Asking("wall.md", "main is red. Blocked by #2"), board, new Lines());

        Assert.Equal("Walled", outcome.Event);
        Assert.Equal([2], board.Cards[1].Blockers);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    [Fact]
    public async Task AHandOffThatPushedNothingAndNamesAnOpenBlockerIsAWall()
    {
        await Seed();
        var board = Board();
        board.Add(2, title: "other", stage: Stages.Ready);

        var outcome = await Run(new Asking("handoff.md", "Nothing changed: this waits on #2."), board, new Lines());

        Assert.Equal("Walled", outcome.Event);
        Assert.Equal([2], board.Cards[1].Blockers);
        Assert.Contains(Labels.Blocked, board.Cards[1].Labels);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage));
    }

    [Fact]
    public async Task TwoHandOffsInARowThatPushedNothingStallTheStory()
    {
        await Seed();
        var board = Board();

        var first = await Run(new Asking("handoff.md", "Nothing to change yet."), board, new Lines());
        await Run(new Asking("handoff.md", "Still nothing to change."), board, new Lines());
        var third = await Run(new Asking("handoff.md", "never written"), board, new Lines());

        Assert.Equal("HandedOff", first.Event);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Equal("two dead voyages — stalled", third.Summary);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("never written"));
    }

    [Theory]
    [InlineData("wall.md")]
    [InlineData("hand.md")]
    public async Task AWallOrAHandOnAStoryWithNothingToBuildLandsInstead(string file)
    {
        await Seed();
        var board = Board();
        var repo = Repo;
        repo.Merged.Add(new PrRef(7, "done", "story/app-1", DateTimeOffset.UtcNow.AddDays(-1), "acme/app"));

        var outcome = await Run(new Asking(file, "main is red"), board, new Lines());

        Assert.Equal("Landed", outcome.Event);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    [Fact]
    public async Task ACancelledSeatsCommitsReachARescueRefAndTheCancellationPropagates()
    {
        await Seed();
        var seat = new Seat("work.txt", new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(seat, Board(), new Lines()));

        Assert.Equal(seat.Committed, await RemoteHead(Rescue));
        Assert.Null(await RemoteHead(Story));
    }

    // Cancelled because another harness took its story's lock: its commits reach no ref at all.
    [Fact]
    public async Task ASeatCancelledForALostLockPushesNothingNotEvenARescue()
    {
        await Seed();
        var seat = new Seat("work.txt", new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(seat, Board(), new Lines(), lost: true));

        Assert.Null(await RemoteHead(Rescue));
        Assert.Null(await RemoteHead(Story));
    }

    [Fact]
    public async Task ACrashedSeatsRescueTakesTheNextNameWhenTheRefExists()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Rescue}", "refs/heads/main");
        var taken = await RemoteHead(Rescue);
        var seat = new Seat("work.txt", new InvalidOperationException("crashed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(seat, Board(), new Lines()));

        Assert.Equal(taken, await RemoteHead(Rescue));
        Assert.Equal(seat.Committed, await RemoteHead($"{Rescue}-2"));
    }

    [Fact]
    public async Task ARescueTheScreenHoldsPushesNothingAndSaysWhy()
    {
        await Seed();
        var logs = new Lines();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(new Seat(Workflow, new OperationCanceledException()), Board(), logs));

        Assert.Null(await RemoteHead(Rescue));
        var line = Assert.Single(logs.Written, l => l.Level == LogLevel.Warning);
        Assert.Contains("protected path", line.Text);
        Assert.Contains(Labels.AllowProtected, line.Text);
    }

    [Fact]
    public async Task ACancelledSeatWithNothingAheadLogsNothing()
    {
        await Seed();
        var logs = new Lines();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(new Seat(null, new OperationCanceledException()), Board(), logs));

        Assert.Null(await RemoteHead(Rescue));
        Assert.DoesNotContain(logs.Written, l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task ARefusedPushRescuesNamesTheRefAndReleasesTheStory()
    {
        await Seed();
        Refuse("refs/heads/story/*");
        var board = Board();
        var seat = new Seat("work.txt", null);

        var outcome = await Run(seat, board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Equal(seat.Committed, await RemoteHead(Rescue));
        Assert.Null(await RemoteHead(Story));
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains($"`{Rescue}`", StringComparison.Ordinal));
    }

    // While this voyage builds, another job pushes the story's branch and opens PR #5412: this voyage's
    // push is refused, its commits reach the rescue ref, and its words and ending name the parallel build.
    [Fact]
    public async Task ARefusedPushBehindAParallelBuildNamesItAndItsPr()
    {
        await Seed();
        var board = Board();
        var seat = new Seat("work.txt", null);
        var parallel = new Meanwhile(seat, async () =>
        {
            var other = Path.Combine(_root, "seed");
            await Shell.Git(other, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "the other build");
            await Shell.Git(other, "push", "-q", "origin", $"HEAD:refs/heads/{Story}");
            Repo.Open.Add(new PrRef(5412, "app#1: a story", Story, null, "acme/app"));
        });

        var outcome = await Run(parallel, board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Equal(seat.Committed, await RemoteHead(Rescue));
        Assert.Contains("built in parallel by PR #5412", outcome.Summary, StringComparison.Ordinal);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains($"The push to `{Story}` was refused: another job built this story in parallel (PR #5412). This voyage's commits are on `{Rescue}`", StringComparison.Ordinal));
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
    }

    // The other build pushed the branch and opened no PR yet: the branch this voyage found absent names it.
    [Fact]
    public async Task ARefusedPushOnABranchAnotherJobCreatedNamesTheBranch()
    {
        await Seed();
        var board = Board();
        var seat = new Seat("work.txt", null);
        var parallel = new Meanwhile(seat, async () =>
        {
            await Shell.Git(Path.Combine(_root, "seed"), "push", "-q", "origin", $"HEAD:refs/heads/{Story}");
        });

        var outcome = await Run(parallel, board, new Lines());

        Assert.Equal(seat.Committed, await RemoteHead(Rescue));
        Assert.Contains($"built in parallel by `{Story}`", outcome.Summary, StringComparison.Ordinal);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains($"another job built this story in parallel (`{Story}`)", StringComparison.Ordinal));
    }

    // A round on PR #7 whose lock a sweep gave to another machine while it ran: that machine's job moves
    // the branch, this round's push is refused, and its words name the story's PR the other build pushed to.
    [Fact]
    public async Task ARefusedPushOnABranchMovedWhileAnotherMachineTookTheLockNamesTheStorysPr()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();
        var seat = new Seat("work.txt", null);
        var locks = new JobLimitTests.Locks { Held = new LockHolder("other", "1209035920-dev-1", "Dev", DateTimeOffset.UtcNow) };

        var outcome = await Run(new Meanwhile(seat, AnotherMachinePushes), board, new Lines(), item: Round(await RemoteHead(Story)), locks: locks);

        Assert.True(outcome.Failed);
        Assert.Equal(seat.Committed, await RemoteHead(Rescue));
        Assert.Contains("built in parallel by PR #7", outcome.Summary, StringComparison.Ordinal);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains($"another job built this story in parallel (PR #7). This voyage's commits are on `{Rescue}`", StringComparison.Ordinal));
    }

    // The same move under a lock still this machine's is a hand's: the refusal keeps its words.
    [Fact]
    public async Task ARefusedPushOnABranchMovedUnderThisMachinesLockKeepsItsWords()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();
        var seat = new Seat("work.txt", null);
        var locks = new JobLimitTests.Locks { Held = new LockHolder(new HarnessOptions().Machine, "1209035920-dev-1", "Dev", DateTimeOffset.UtcNow) };

        var outcome = await Run(new Meanwhile(seat, AnotherMachinePushes), board, new Lines(), item: Round(await RemoteHead(Story)), locks: locks);

        Assert.Equal(seat.Committed, await RemoteHead(Rescue));
        Assert.DoesNotContain("parallel", outcome.Summary, StringComparison.Ordinal);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("the branch moved past the head the voyage started from", StringComparison.Ordinal));
    }

    // A seat that runs, then does what another job does meanwhile.
    sealed class Meanwhile(IAgent seat, Func<Task> meanwhile) : IAgent
    {
        public string Driver => seat.Driver;

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            var result = await seat.Run(run, ct);
            await meanwhile();
            return result;
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return seat.ScriptEnvironment(name, workDir, ct);
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return seat.Quota(output);
        }
    }

    [Fact]
    public async Task ARefusedPushWhoseRescueFailsSaysTheCommitsStayLocal()
    {
        await Seed();
        Refuse("*");
        var board = Board();

        var outcome = await Run(new Seat("work.txt", null), board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Null(await RemoteHead(Rescue));
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("local branch only", StringComparison.Ordinal));
    }

    // A remote out of reach for its first pushes: nothing answers, nobody refuses.
    sealed class Unreachable(string remote, int pushes) : FileRepository(remote)
    {
        public int Sent { get; private set; }

        public override Task Push(string workDir, string branch, string? startedAt, CancellationToken ct = default)
        {
            if (++Sent <= pushes) throw new ProviderTransportException($"push to {branch} did not reach the remote: Could not resolve host: github.com", new IOException("Could not resolve host: github.com"));
            return base.Push(workDir, branch, startedAt, ct);
        }
    }

    [Fact]
    public async Task APushThatDidNotReachTheRemoteIsSentAgainAndDelivered()
    {
        await Seed();
        var remote = new Unreachable(Remote, pushes: 2);
        _repo = remote;
        var board = Board();
        var seat = new Seat("work.txt", null, "feat: a story\n\nWords.");

        var outcome = await Run(seat, board, new Lines());

        Assert.Equal("Opened", outcome.Event);
        Assert.Equal(seat.Committed, await RemoteHead(Story));
        Assert.Equal(3, remote.Sent);
        Assert.Equal(2, _waits.Count);
        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain("did not reach the remote", c.Body, StringComparison.Ordinal));
    }

    // The outage outlasts the job's tries: the job ends on the provider, as any call GitHub did not answer, with no
    // voyage counted, and the story is told the truth about commits nothing holds.
    [Fact]
    public async Task APushThatNeverReachesTheRemoteEndsOnTheProviderAndCountsNoVoyage()
    {
        await Seed();
        var remote = new Unreachable(Remote, pushes: int.MaxValue);
        _repo = remote;
        var board = Board();

        var ended = await Assert.ThrowsAsync<ProviderTransportException>(() => Run(new Seat("work.txt", null, "feat: a story\n\nWords."), board, new Lines()));

        Assert.NotNull(HarnessLoop.ProviderWait(ended));
        Assert.Equal(3, remote.Sent);
        Assert.Null(await RemoteHead(Story));
        Assert.Null(await RemoteHead(Rescue));
        Assert.Empty(remote.Opened);
        var said = Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("did not reach the remote", StringComparison.Ordinal));
        Assert.Contains("starts from the remote's branch and drops them", said.Body, StringComparison.Ordinal);
        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain(Markers.Voyage, c.Body, StringComparison.Ordinal));
        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain("A hand reconciles", c.Body, StringComparison.Ordinal));
    }

    // The outage is there again on the story's next voyage: that one is the story's, as a refused push is — a dead
    // voyage any machine counts, said with what failed both times. An ordinary death after it is the second.
    [Fact]
    public async Task ASecondPushInARowThatNeverReachesTheRemoteIsADeadVoyage()
    {
        await Seed();
        _repo = new Unreachable(Remote, pushes: int.MaxValue);
        var board = Board();
        var seat = new Seat("work.txt", null, "feat: a story\n\nWords.");
        await Assert.ThrowsAsync<ProviderTransportException>(() => Run(seat, board, new Lines()));

        var second = await Run(seat, board, new Lines());
        var third = await Run(new Acting(_ => Task.CompletedTask, file: null, exit: 1), board, new Lines());

        Assert.True(second.Failed);
        Assert.StartsWith("push did not reach the remote twice in a row", second.Summary, StringComparison.Ordinal);
        var comments = board.Cards[1].Comments.Select(c => c.Body).ToList();
        Assert.Equal(3, comments.Count);
        Assert.DoesNotContain(Markers.Voyage, comments[0], StringComparison.Ordinal);
        Assert.Contains("as the push of the story's voyage before this one did not", comments[1], StringComparison.Ordinal);
        Assert.Contains(Markers.Voyage, comments[1], StringComparison.Ordinal);
        Assert.DoesNotContain("provider-ended", Markers.StripStory(comments[1]), StringComparison.Ordinal);
        Assert.Contains(new HarnessTexts().ThisDeadStalls, comments[2], StringComparison.Ordinal);
        Assert.True(third.Failed);
    }

    // A hand pushed the stranded commits: the next push that does not reach the remote is the first again.
    [Fact]
    public async Task APushDeliveredBetweenTwoThatNeverReachedTheRemoteStartsTheCountOver()
    {
        await Seed();
        _repo = new Unreachable(Remote, pushes: int.MaxValue);
        var board = Board();
        var seat = new Seat("work.txt", null, "feat: a story\n\nWords.");
        await Assert.ThrowsAsync<ProviderTransportException>(() => Run(seat, board, new Lines()));
        Repo.Pushes.Add(DateTimeOffset.UtcNow.AddSeconds(1));

        await Assert.ThrowsAsync<ProviderTransportException>(() => Run(seat, board, new Lines()));

        Assert.Equal(2, board.Cards[1].Comments.Count);
        Assert.All(board.Cards[1].Comments, c =>
        {
            Assert.Contains(Markers.ProviderEnded(Markers.UndeliveredPush), c.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(Markers.Voyage, c.Body, StringComparison.Ordinal);
        });
    }

    // What a hand does on GitHub and the planner then does: `allow-protected` on, the screen's hold lifted.
    static void Allow(MemoryBoard board)
    {
        board.Cards[1].Labels.Add(Labels.AllowProtected);
        board.Cards[1].Labels.ExceptWith([Labels.Ruling, Labels.Screened]);
    }

    // A seat no voyage may call: the kept work goes up without one.
    internal sealed class NoSeat : IAgent
    {
        public string Driver => "test";

        public Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            throw new InvalidOperationException("no seat runs for kept work");
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    [Fact]
    public async Task AProtectedRefusalHoldsTheStoryAsRuling()
    {
        await Seed();
        var board = Board();

        var outcome = await Run(new Seat(Workflow, null, "fix(stack): a workflow\n\nThe words."), board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Null(await RemoteHead(Story));
        Assert.Superset(new HashSet<string> { Labels.Ruling, Labels.Screened }, board.Cards[1].Labels);
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
        Assert.Equal(Stages.Ready, board.Cards[1].Stage);
        var said = Assert.Single(board.Cards[1].Comments);
        Assert.Contains($"`{Workflow}`", said.Body);
        Assert.Contains($"`{Labels.AllowProtected}`", said.Body);
        Assert.DoesNotContain(Markers.Voyage, said.Body);
        Assert.Empty(Repo.Opened);
    }

    [Fact]
    public async Task AProtectedRefusalWhoseWorkCouldNotBeKeptSaysSoAndPromisesNothing()
    {
        await Seed();
        var board = Board();
        var seat = new Seat(Workflow, null, "fix(stack): a workflow\n\nThe words.", work =>
        {
            var common = Shell.GitOut(work, "rev-parse", "--git-common-dir").GetAwaiter().GetResult().Trim();
            File.WriteAllText(Path.Combine(Path.IsPathRooted(common) ? common : Path.Combine(work, common), "harness-kept"), "in the way");
        });

        var outcome = await Run(seat, board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Contains("could not be kept", outcome.Summary);
        Assert.Null(await RemoteHead(Story));
        Assert.Superset(new HashSet<string> { Labels.Ruling, Labels.Screened }, board.Cards[1].Labels);
        var said = Assert.Single(board.Cards[1].Comments);
        Assert.Contains("is lost", said.Body);
        Assert.DoesNotContain("kept work is pushed", said.Body);
    }

    [Fact]
    public async Task AVoyageThatEndsWithNoPrMovesTheStoryOnlyWhereTheWorkersEventsSay()
    {
        await Seed();
        var board = Board();
        var worker = new WorkerOptions { Type = "Develop", Seat = "gru" };
        worker.On["Unfinished"] = [];

        var outcome = await Run(new Seat(Workflow, null, "fix(stack): a workflow\n\nThe words."), board, new Lines(), worker);

        Assert.True(outcome.Failed);
        Assert.Equal(Stages.InProgress, board.Cards[1].Stage);
    }

    [Fact]
    public async Task AProtectedRefusalWithAnOpenPrHoldsTheStoryWhereItStands()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        var head = await RemoteHead(Story);
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();

        var outcome = await Run(new Seat(Workflow, null, "round words"), board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Equal(head, await RemoteHead(Story));
        Assert.Superset(new HashSet<string> { Labels.Ruling, Labels.Screened }, board.Cards[1].Labels);
        Assert.Equal(Stages.InProgress, board.Cards[1].Stage);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains(Labels.AllowProtected, StringComparison.Ordinal));
        Assert.Empty(Repo.Said);
    }

    // A seat that does what it is given in its checkout and ends with a PR's words, or dies after it.
    // Its ending is the file it names (none for a seat that dies with that exit code).
    sealed class Acting(Func<string, Task> act, Exception? dies = null, string? file = "pr.md", int exit = 0, bool timedOut = false) : IAgent
    {
        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            await act(run.WorkDir);
            if (dies is not null) throw dies;
            if (file is not null) await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", file), "fix(stack): words\n\nThe words.", ct);
            return new AgentResult(exit, timedOut, null, false, null);
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    // A round of PR #7 on the story's branch, planned on this head.
    static WorkItem Round(string? planned)
    {
        return new WorkItem(WorkKind.Dev, 1, 7, "round", "round (PR #7: gate red)", Sha: planned, PrRepo: "acme/app", Worker: "develop");
    }

    // Another machine's round pushes a commit on the story's branch.
    async Task AnotherMachinePushes()
    {
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "fetch", "-q", "origin", Story);
        await Shell.Git(seed, "checkout", "-q", "-B", "other", "FETCH_HEAD");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "the fix");
        await Shell.Git(seed, "push", "-q", "origin", $"HEAD:refs/heads/{Story}");
    }

    [Fact]
    public async Task ARoundWhosePrMovedUnderItSaysSoOnceAndDoesNotCountTowardStalled()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();

        for (var i = 1; i <= 3; i++)
        {
            var outcome = await Run(new Acting(_ => AnotherMachinePushes()), board, new Lines(), item: Round(await RemoteHead(Story)));

            Assert.False(outcome.Failed);
            Assert.Contains("moved under the round", outcome.Summary);
            Assert.Equal(i, board.Cards[1].Comments.Count);
        }
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.All(board.Cards[1].Comments, c =>
        {
            Assert.DoesNotContain(Markers.Voyage, c.Body);
            Assert.DoesNotContain("did not advance", c.Body);
            Assert.Contains("the gate judges the new head", c.Body);
        });
        Assert.Empty(Repo.Said);
    }

    [Theory]
    [InlineData("handoff.md", 0, "handed off with nothing pushed")]
    [InlineData(null, 1, "voyage ended (exit 1)")]
    public async Task AHandOffOrADeathWithNothingPushedOnAPrMovedUnderItDoesNotCountTowardStalled(string? file, int exit, string summary)
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();

        for (var i = 1; i <= 3; i++)
        {
            var outcome = await Run(new Acting(_ => AnotherMachinePushes(), file: file, exit: exit), board, new Lines(), item: Round(await RemoteHead(Story)));

            Assert.False(outcome.Failed);
            Assert.StartsWith(summary, outcome.Summary);
            Assert.Contains("moved under the round", outcome.Summary);
            Assert.Equal(i, board.Cards[1].Comments.Count);
        }
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.All(board.Cards[1].Comments, c =>
        {
            Assert.DoesNotContain(Markers.Voyage, c.Body);
            Assert.Contains("the gate judges the new head", c.Body);
        });
    }

    [Fact]
    public async Task AHandOffWithNothingPushedOnAHeadNobodyMovedStillCounts()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();

        var outcome = await Run(new Asking("handoff.md", "The rest is the README."), board, new Lines(), item: Round(await RemoteHead(Story)));

        Assert.Equal("handed off, nothing pushed", outcome.Summary);
        Assert.Contains(Markers.Voyage, board.Cards[1].Comments.Single().Body);
    }

    // With no review's findings at the head to answer (a conflict's round, an unread head), words move nothing.
    [Fact]
    public async Task ARoundWithNothingPushedOnAHeadNobodyMovedStillCountsAndTheSecondStalls()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();
        var head = await RemoteHead(Story);

        var first = await Run(new Asking("pr.md", "Nothing to change."), board, new Lines(), item: Round(head));
        await Run(new Asking("pr.md", "Still nothing."), board, new Lines(), item: Round(head));
        var third = await Run(new Asking("pr.md", "never read"), board, new Lines(), item: Round(head));

        Assert.True(first.Failed);
        Assert.Equal("PR #7 open, nothing pushed — dead", first.Summary);
        Assert.Contains(Markers.Voyage, board.Cards[1].Comments[0].Body);
        Assert.Contains("did not advance", board.Cards[1].Comments[0].Body);
        Assert.Equal("two dead voyages — stalled", third.Summary);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Empty(Repo.Said);
    }

    // PR #7 at the branch's head, gated green there and read with findings: the order of a review round.
    async Task<(MemoryBoard Board, string Head)> ReadWithFindings()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        _repo = new GatedRepository(Remote);
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var head = (await RemoteHead(Story))!;
        await Repo.Comment(7, $"**Gate (harness), green at `{head[..8]}`**\n\n— harness\n{Markers.Gate(true, head)}");
        await Findings(head);
        return (Board(), head);
    }

    async Task Findings(string head)
    {
        await Repo.Comment(7, $"1. The AC's EXPLAIN ANALYZE is not in the PR.\n\n<!-- harness:review:findings:{head} -->");
    }

    // A round whose whole answer to its review is words: they go on the PR signed by the seat, the same
    // head goes back to its reviewer, and it is no dead voyage however many times it happens.
    [Fact]
    public async Task ARoundThatAnswersItsReviewInWordsPutsThemOnThePrAndSendsTheHeadBackToReview()
    {
        var (board, head) = await ReadWithFindings();
        var markers = new Markers("harness:review");

        for (var i = 1; i <= 3; i++)
        {
            if (i > 1) await Findings(head);
            var outcome = await Run(new Asking("pr.md", $"EXPLAIN ANALYZE, read {i}: Index Scan on orders."), board, new Lines(), item: Round(head));

            Assert.False(outcome.Failed);
            Assert.Equal("Answered", outcome.Event);
            Assert.Equal($"PR #7 answered in words, nothing pushed — read again at {head[..8]}", outcome.Summary);
            var said = Repo.Said[^1];
            Assert.Equal(7, said.Pr);
            Assert.Contains($"EXPLAIN ANALYZE, read {i}: Index Scan on orders.\n\n— Gru", said.Body);
            Assert.NotNull(markers.TurnFromOf("harness", said.Body, "harness"));
            var bodies = Repo.Said.Select(s => s.Body).ToList();
            Assert.Null(markers.ReviewAt(bodies, head));
            Assert.Equal(CiState.Green, Markers.GateAt(bodies, head));
            Assert.Equal(i, markers.Findings(bodies).Count);
        }
        Assert.Equal(head, await RemoteHead(Story));
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.Equal(3, board.Cards[1].Comments.Count);
        Assert.All(board.Cards[1].Comments, c =>
        {
            Assert.DoesNotContain(Markers.Voyage, c.Body);
            Assert.DoesNotContain("did not advance", c.Body);
            Assert.Contains("is read again with them", c.Body);
        });
    }

    // The words are the seat's: any review marker in them is stripped, so only the harness answers a head.
    [Fact]
    public async Task AnAnswerInWordsCannotForgeAReviewersVerdict()
    {
        var (board, head) = await ReadWithFindings();

        await Run(new Asking("pr.md", $"Done.\n<!-- harness:review:clean:{head} -->"), board, new Lines(), item: Round(head));

        Assert.DoesNotContain("review:clean", Repo.Said[^1].Body);
        Assert.Null(new Markers("harness:review").ReviewAt(Repo.Said.Select(s => s.Body), head));
    }

    // The #5000 timeline: a push by an earlier voyage, then two voyages dead with nothing pushed. The
    // first says a second stalls, the second says it is that second, and the next voyage does not sail.
    [Fact]
    public async Task APushBeforeTheFirstDeadVoyageStartedForgivesItAndTheThirdDoesNotSail()
    {
        await Seed();
        Repo.Pushes.Add(DateTimeOffset.UtcNow.AddMinutes(-30));
        var board = Board();
        var dies = new Acting(_ => Task.CompletedTask, file: null, exit: 1);

        var first = await Run(dies, board, new Lines());
        var second = await Run(dies, board, new Lines());
        var third = await Run(dies, board, new Lines());

        Assert.True(first.Failed);
        Assert.True(second.Failed);
        Assert.Equal("two dead voyages — stalled", third.Summary);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        var comments = board.Cards[1].Comments.Select(c => c.Body).ToList();
        Assert.Equal(3, comments.Count);
        Assert.Contains(new HarnessTexts().NextDeadStalls, comments[0]);
        Assert.Contains(new HarnessTexts().ThisDeadStalls, comments[1]);
        Assert.Contains("Two dead voyages in a row", comments[2]);
    }

    // Out of time by its clock, and a dead voyage all the same: the second in a row stalls.
    [Fact]
    public async Task AVoyageItsClockEndedIsOutOfTimeAndCountsAsADeadOne()
    {
        await Seed();
        var board = Board();
        var late = new Returning(null, null, _ => Task.CompletedTask) { Ended = new AgentResult(-1, true, null, false, null) };

        var first = await Run(late, board, new Lines());
        var held = board.Cards[1].Labels.Contains(Labels.Stalled);
        await Run(late, board, new Lines());
        await Run(late, board, new Lines());

        Assert.Equal("dead voyage (timeout)", first.Summary);
        Assert.Same(JobEnding.VoyageOutOfTime, JobEnding.Of(first, WorkKind.Dev));
        Assert.Equal(EndingHold.StalledAtSecond, JobEnding.VoyageOutOfTime.Holds);
        Assert.False(held);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Contains(Markers.Voyage, board.Cards[1].Comments[0].Body);
    }

    // A push while a voyage runs is its progress: the dead voyage after it is the first again.
    [Fact]
    public async Task APushWhileADeadVoyageRanForgivesTheOneBefore()
    {
        await Seed();
        var board = Board();

        await Run(new Acting(_ => Task.CompletedTask, file: null, exit: 1), board, new Lines());
        await Run(new Acting(_ =>
        {
            Repo.Pushes.Add(DateTimeOffset.UtcNow);
            return Task.CompletedTask;
        }, file: null, exit: 1), board, new Lines());
        var third = await Run(new Acting(_ => Task.CompletedTask, file: null, exit: 1), board, new Lines());

        Assert.Equal("dead voyage (exit 1)", third.Summary);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.All(board.Cards[1].Comments, c => Assert.Contains(new HarnessTexts().NextDeadStalls, c.Body));
    }

    // Two deaths stall a story once: a second harness that takes it on a read from before the stamp
    // neither stamps nor says it again.
    [Fact]
    public async Task TwoDeadVoyagesStallTheStoryOnceWhicheverHarnessReadsThemAfter()
    {
        await Seed();
        var board = Board();
        var dies = new Acting(_ => Task.CompletedTask, file: null, exit: 1);

        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());
        var stalled = await Run(dies, board, new Lines());
        var again = await Run(dies, board, new Lines());

        Assert.Equal("two dead voyages — stalled", stalled.Summary);
        Assert.Equal("already stalled — the analysis's", again.Summary);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("Two dead voyages in a row"));
        Assert.Equal(3, board.Cards[1].Comments.Count);
    }

    // The analysis clears `stalled` and the next voyage sails, though the lift's read has not caught up
    // with the clear (MemoryBoard records no lift on a removed label); two new deaths stall it again, once.
    [Fact]
    public async Task TheDeathsBeforeAClearedStallDoNotStallTheStoryAgainAndTwoNewOnesDo()
    {
        await Seed();
        var board = Board();
        var dies = new Acting(_ => Task.CompletedTask, file: null, exit: 1);
        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());

        await board.RemoveLabel(1, Labels.Stalled);
        var cleared = await Run(dies, board, new Lines());
        var second = await Run(dies, board, new Lines());
        var stalled = await Run(dies, board, new Lines());

        Assert.Equal("dead voyage (exit 1)", cleared.Summary);
        Assert.Equal("dead voyage (exit 1)", second.Summary);
        Assert.Equal("two dead voyages — stalled", stalled.Summary);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        var comments = board.Cards[1].Comments.Select(c => c.Body).ToList();
        Assert.Equal(6, comments.Count);
        Assert.Contains(new HarnessTexts().NextDeadStalls, comments[3]);
        Assert.Contains(new HarnessTexts().ThisDeadStalls, comments[4]);
        Assert.Equal(2, comments.Count(c => c.Contains("Two dead voyages in a row")));
    }

    // A harness whose label read predates another's stamp, and whose thread read follows it, lets the
    // story go: it neither sails a third voyage nor stamps it again.
    [Fact]
    public async Task AStampLandingBetweenTheLabelReadAndTheThreadReadHoldsTheStory()
    {
        await Seed();
        var board = Board();
        var dies = new Acting(_ => Task.CompletedTask, file: null, exit: 1);
        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());

        board.Cards[1].Stage = Stages.Ready;
        board.NextLabels = board.Cards[1].Labels.Where(l => l != Labels.Stalled).ToHashSet();
        var again = await Run(dies, board, new Lines());

        Assert.Equal("already stalled — the analysis's", again.Summary);
        Assert.Equal(Stages.Ready, board.Cards[1].Stage);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("Two dead voyages in a row"));
        Assert.Equal(3, board.Cards[1].Comments.Count);
    }

    // The harness's own lift between two deaths is no fresh start; a hand's is.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeadVoyageBeforeALiftCountsOnlyWhenTheLiftIsTheHarnesss(bool own)
    {
        await Seed();
        var board = Board();
        var dies = new Acting(_ => Task.CompletedTask, file: null, exit: 1);
        await Run(dies, board, new Lines());
        await board.Lift(1, Labels.Ruling, by: own ? "harness" : "ana", own: own);
        await Run(dies, board, new Lines());

        await Run(dies, board, new Lines());

        Assert.Equal(own, board.Cards[1].Labels.Contains(Labels.Stalled));
    }

    // A thread stalled before the stall's comment carried its marker: the label bounds the deaths, its
    // notice is no voyage, and the voyage after the clear sails as a first death.
    [Fact]
    public async Task AStallSaidWithoutItsMarkerStillSpendsTheDeathsBeforeIt()
    {
        await Seed();
        var board = Board();
        var dies = new Acting(_ => Task.CompletedTask, file: null, exit: 1);
        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());
        await board.AddLabels(1, Labels.Stalled);
        await board.Comment(1, $"Two dead voyages in a row. — Gru\n{Markers.Voyage}");

        await board.RemoveLabel(1, Labels.Stalled);
        var cleared = await Run(dies, board, new Lines());

        Assert.Equal("dead voyage (exit 1)", cleared.Summary);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.Contains(new HarnessTexts().NextDeadStalls, board.Cards[1].Comments[^1].Body);
    }

    // The code host dates a label and the comment after it to the second: a notice in the label's own
    // second still says the story was stalled for its deaths, so a stale label read holds it.
    [Fact]
    public async Task ANoticeInItsLabelsSecondStillHoldsTheStory()
    {
        await Seed();
        var board = Board();
        var dies = new Acting(_ => Task.CompletedTask, file: null, exit: 1);
        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());
        await board.AddLabels(1, Labels.Stalled);
        await board.Comment(1, $"Two dead voyages in a row. — Gru\n{Markers.Voyage}");
        board.Labeled[(1, Labels.Stalled)] = board.Cards[1].Comments[^1].At;

        board.NextLabels = board.Cards[1].Labels.Where(l => l != Labels.Stalled).ToHashSet();
        var again = await Run(dies, board, new Lines());

        Assert.Equal("already stalled — the analysis's", again.Summary);
        Assert.Equal(3, board.Cards[1].Comments.Count);
    }

    // A seat's words cannot spend the deaths before them.
    [Fact]
    public void ASeatsWordsCarryNoStallMarker()
    {
        Assert.DoesNotContain("harness:dead-stalled", Markers.StripStory($"Done.\n{Markers.DeadStalled}\n<!--harness:dead-stalled -->"));
    }

    // The PR's thread as the gate left it, and the statuses a round sets on its head.
    sealed class GatedRepository(string remote) : FileRepository(remote)
    {
        public List<(string Sha, string State)> Statuses { get; } = [];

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

    // A repository the harness does not gate: its own CI judges a head, and each head's failed jobs run once more
    // only while none of its red runs was run again.
    sealed class CiRepository(string remote, string name) : FileRepository(remote)
    {
        public override string Name => name;

        public bool Conflicts { get; set; }

        public bool Refuses { get; set; }

        public override async Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return await base.Pr(number, ct) with { Conflicting = Conflicts };
        }

        public CiState Verdict { get; set; } = CiState.Red;

        public List<string> RunAgain { get; } = [];

        public override Task<CiState> Ci(string branch, string sha, CancellationToken ct = default)
        {
            return Task.FromResult(Verdict);
        }

        public override Task<int> RerunFailed(string sha, CancellationToken ct = default)
        {
            if (Refuses) throw new ProviderException("refused", 403);
            if (RunAgain.Contains(sha)) return Task.FromResult(0);
            RunAgain.Add(sha);
            return Task.FromResult(1);
        }
    }

    async Task<(MemoryBoard Board, string Head)> RedAtItsCi(string name = "acme/lib")
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        _repo = new CiRepository(Remote, name);
        Repo.Open.Add(new PrRef(7, "a story", Story, null, name));
        var board = new MemoryBoard();
        board.Add(1, "a story", stage: Stages.Ready);
        return (board, (await RemoteHead(Story))!);
    }

    static WorkItem CiRound(string head, string name = "acme/lib")
    {
        return new WorkItem(WorkKind.Dev, 1, 7, "round", "round (PR #7: CI red)", Sha: head, PrRepo: name, Worker: "develop");
    }

    // nsail#5488, nsail-stack PR #625: a red of a repository's own CI that its round, pushing nothing, says is
    // not its change (an artifact upload the service dropped) runs its failed jobs once more, with no voyage
    // marker; a second red at the same head buys nothing, and the round is a voyage again.
    // The default repository's own CI counts too in a harness with no PR Verify worker.
    [Theory]
    [InlineData("handoff.md", "acme/lib")]
    [InlineData("pr.md", "acme/lib")]
    [InlineData("handoff.md", "acme/app")]
    public async Task ARoundThatPushedNothingOnItsCisRedAndSaidWhyRunsItsFailedJobsOnceMore(string file, string name)
    {
        var (board, head) = await RedAtItsCi(name);

        var outcome = await Run(new Asking(file, "Only the artifact upload failed: ECONNRESET. Nothing of this change."), board, new Lines(), item: CiRound(head, name));

        Assert.False(outcome.Failed);
        Assert.Equal($"PR #7: nothing pushed on its CI's red, said why — its failed jobs run once more at {head[..8]}", outcome.Summary);
        Assert.Equal([head], ((CiRepository)Repo).RunAgain);
        var told = Assert.Single(board.Cards[1].Comments).Body;
        Assert.DoesNotContain(Markers.Voyage, told);
        Assert.Contains($"The failed jobs run once more at `{head[..8]}`", told);
        Assert.Contains("ECONNRESET", Assert.Single(Repo.Said).Body);

        var again = await Run(new Asking(file, "Still the upload."), board, new Lines(), item: CiRound(head, name));

        Assert.DoesNotContain("once more", again.Summary);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage) || c.Body.Contains("nothing new pushed"));
    }

    // No run is bought on a CI that is not red, on a head that conflicts, where the harness gates the
    // repository, or when the code host refuses it: the round that pushed nothing is a voyage as ever.
    [Theory]
    [InlineData("pending")]
    [InlineData("conflict")]
    [InlineData("gated")]
    [InlineData("refused")]
    public async Task ARoundThatPushedNothingWithNoRunToBuyIsAVoyage(string why)
    {
        var name = why == "gated" ? "acme/app" : "acme/lib";
        var (board, head) = await RedAtItsCi(name);
        var ci = (CiRepository)Repo;
        if (why == "pending") ci.Verdict = CiState.Pending;
        ci.Conflicts = why == "conflict";
        ci.Refuses = why == "refused";

        var outcome = await Run(new Asking("handoff.md", "Nothing to do."), board, new Lines(), item: CiRound(head, name), gate: why == "gated");

        Assert.Equal("handed off, nothing pushed", outcome.Summary);
        Assert.Empty(ci.RunAgain);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage));
    }

    // PR #7 at the branch's head, red at its gate with `own` (and main's NSail.A.T.One) on a main whose red
    // another harness reported on the open red-main story: NSail.A.T.One alone.
    async Task<(MemoryBoard Board, string Head, string Main)> RedOnMainsRed(string title = "a story", params string[] own)
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        _repo = new GatedRepository(Remote);
        Repo.Open.Add(new PrRef(7, title, Story, null, "acme/app"));
        var head = (await RemoteHead(Story))!;
        var main = Guid.NewGuid().ToString("N");
        await Repo.Comment(7, $"**Gate (harness), red at `{head[..8]}`**\n\n— harness\n{Markers.Gate(false, head)}\n{Markers.GateFailed(head, main, own.Append("Failed NSail.A.T.One").ToHashSet())}");
        var board = new MemoryBoard();
        board.Add(1, title, stage: Stages.Ready);
        var red = board.Add(2, "CI red on main: NSail.A.T.One", stage: Stages.Ready);
        red.Author = "harness";
        red.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"`main`'s gate went red\n{Markers.MainRed(main, new HashSet<string> { "Failed NSail.A.T.One" })}\n\n— harness", "harness"));
        return (board, head, main);
    }

    // A round started from a red that is all main's own and that pushes nothing, whatever it ends with, is
    // no voyage: the harness takes the red back, the head waits for main to move, and nothing stalls.
    [Theory]
    [InlineData("pr.md", 0)]
    [InlineData("handoff.md", 0)]
    [InlineData(null, 1)]
    public async Task ARoundThatPushedNothingOnARedThatIsAllMainsWaitsForMainAndIsNoVoyage(string? file, int exit)
    {
        var (board, head, main) = await RedOnMainsRed();

        var outcome = await Run(new Acting(_ => Task.CompletedTask, file: file, exit: exit), board, new Lines(), item: Round(head));

        Assert.False(outcome.Failed);
        Assert.Contains($"red only where main is red at {main[..8]}", outcome.Summary);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        var said = Assert.Single(board.Cards[1].Comments).Body;
        Assert.DoesNotContain(Markers.Voyage, said);
        Assert.Contains("no dead voyage", said);
        var bodies = Repo.Said.Select(s => s.Body).ToList();
        Assert.Equal(CiState.Pending, Markers.GateAt(bodies, head, main));
        Assert.Null(Markers.GateAt(bodies, head, "a1b2c3"));
        Assert.Null(Markers.VerdictAt(bodies, head));
        Assert.Equal((head, "pending"), Assert.Single(((GatedRepository)Repo).Statuses));

        // The planner plans no round on a waiting head; one run anyway is the first voyage, not a stall.
        await Run(new Acting(_ => Task.CompletedTask, file: file, exit: exit), board, new Lines(), item: Round(head));

        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage));
    }

    // The same round on a PR into a line's branch: its base moves by no fix of main's, so the red is the head's own and
    // nothing waits for main.
    [Fact]
    public async Task ARoundThatPushedNothingOnARedOfAPrIntoALinesBranchDoesNotWaitForMain()
    {
        var (board, head, _) = await RedOnMainsRed();
        await Shell.Git(Remote, "update-ref", "refs/heads/release/acme/1.3", "refs/heads/main");
        Repo.Bases[7] = "release/acme/1.3";

        var outcome = await Run(new Acting(_ => Task.CompletedTask, file: "handoff.md"), board, new Lines(), item: Round(head));

        Assert.DoesNotContain("red only where main is red", outcome.Summary);
        Assert.Empty(((GatedRepository)Repo).Statuses);
        Assert.DoesNotContain(Repo.Said, s => s.Body.Contains("harness:gate:waits:", StringComparison.Ordinal));
    }

    // nsail#4817, PR #5354: a red of the head's own (and the red-main story's own red) whose round pushes
    // nothing and says why in words buys the head one more gate: the red is taken back, the status reads
    // pending, and the story is told with no voyage marker.
    [Theory]
    [InlineData("a story", "Failed NSail.A.T.Mine")]
    [InlineData("CI red on main: NSail.A.T.One")]
    public async Task ARoundThatPushedNothingOnARedOfItsOwnAndSaidWhyIsGatedOnceMore(string title, params string[] own)
    {
        var (board, head, main) = await RedOnMainsRed(title, own);

        var outcome = await Run(new Asking("pr.md", "The failing test passes alone, and its project passes 427/427."), board, new Lines(), item: Round(head));

        Assert.False(outcome.Failed);
        Assert.Equal($"PR #7: nothing pushed on its own red, said why — gated once more at {head[..8]}", outcome.Summary);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        var told = Assert.Single(board.Cards[1].Comments).Body;
        Assert.DoesNotContain(Markers.Voyage, told);
        Assert.Contains($"`{head[..8]}` is gated once more", told);
        var bodies = Repo.Said.Select(s => s.Body).ToList();
        Assert.Null(Markers.VerdictAt(bodies, head));
        Assert.Null(Markers.GateAt(bodies, head, main));
        Assert.True(Markers.RerunDue(bodies, head));
        Assert.Contains("passes 427/427", Repo.Said[^1].Body);
        Assert.Equal((head, "pending"), Assert.Single(((GatedRepository)Repo).Statuses));
    }

    // One more gate per head: once its red came back at the same head, a round that pushes nothing there
    // with words is a dead voyage again, and the second in a row stalls.
    [Theory]
    [InlineData("a story", "Failed NSail.A.T.Mine")]
    [InlineData("CI red on main: NSail.A.T.One")]
    public async Task ARoundThatPushedNothingOnARedItsHeadWasGatedAgainForStillCountsAndTheSecondStalls(string title, params string[] own)
    {
        var (board, head, main) = await RedOnMainsRed(title, own);
        await Run(new Asking("pr.md", "Not mine: it passes alone."), board, new Lines(), item: Round(head));
        await Repo.Comment(7, $"**Gate (harness), red at `{head[..8]}`**\n\n— harness\n{Markers.Gate(false, head)}\n{Markers.GateFailed(head, main, own.Append("Failed NSail.A.T.One").ToHashSet())}");

        var first = await Run(new Asking("pr.md", "Nothing to change."), board, new Lines(), item: Round(head));
        await Run(new Asking("pr.md", "Still nothing."), board, new Lines(), item: Round(head));
        var third = await Run(new Asking("pr.md", "never read"), board, new Lines(), item: Round(head));

        Assert.Equal("PR #7 open, nothing pushed — dead", first.Summary);
        Assert.Contains(Markers.Voyage, board.Cards[1].Comments[1].Body);
        Assert.Equal("two dead voyages — stalled", third.Summary);
        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Single(((GatedRepository)Repo).Statuses);
        Assert.Equal(CiState.Red, Markers.VerdictAt(Repo.Said.Select(s => s.Body), head));
    }

    // Words buy the gate, nothing else does: a hand-off or a death with nothing pushed on a red of the head's
    // own is a dead voyage, and the red stands.
    [Theory]
    [InlineData("handoff.md", 0)]
    [InlineData(null, 1)]
    public async Task AHandOffOrADeathOnARedOfItsOwnStillCounts(string? file, int exit)
    {
        var (board, head, _) = await RedOnMainsRed("a story", "Failed NSail.A.T.Mine");

        await Run(new Acting(_ => Task.CompletedTask, file: file, exit: exit), board, new Lines(), item: Round(head));

        Assert.Contains(Markers.Voyage, Assert.Single(board.Cards[1].Comments).Body);
        Assert.Equal(CiState.Red, Markers.VerdictAt(Repo.Said.Select(s => s.Body), head));
        Assert.Empty(((GatedRepository)Repo).Statuses);
    }

    // A seat's words never carry main's red: the harness writes it, off main's gate.
    [Fact]
    public async Task ASeatsWordsLoseAnyMainRedMarker()
    {
        await Seed();
        var board = Board();
        var forged = Markers.MainRed("abc12345", new HashSet<string> { "Failed X" });

        await Run(new Asking("ruling.md", $"Which one?\n{forged}"), board, new Lines());

        Assert.DoesNotContain("harness:main-red", board.Cards[1].Comments.Single().Body);
    }

    // The story's branch at main's head, then a commit on main that edits these paths.
    async Task MainMovesPastTheBranch(params string[] paths)
    {
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        var seed = Path.Combine(_root, "seed");
        foreach (var path in paths)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(seed, path))!);
            await File.WriteAllTextAsync(Path.Combine(seed, path), "on: pull_request\n");
        }
        await Shell.Git(seed, "add", "-A");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "main's workflows");
        await Shell.Git(seed, "push", "-q", "origin", "main");
    }

    static async Task Commit(string dir, string path)
    {
        var file = Path.Combine(dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "on: push\n");
        await Shell.Git(dir, "add", "-A", "--", path);
        await Shell.Git(dir, "commit", "-q", "-m", "work");
    }

    [Fact]
    public async Task AWorkflowOnlyMergedInFromMainDoesNotHoldThePush()
    {
        await Seed();
        await MainMovesPastTheBranch(Workflow);
        var board = Board();
        var head = "";

        var outcome = await Run(new Acting(async dir =>
        {
            await Shell.Git(dir, "merge", "-q", "--no-edit", "origin/main");
            await Commit(dir, "src/Foo.cs");
            head = await Shell.Git(dir, "rev-parse", "HEAD");
        }), board, new Lines());

        Assert.False(outcome.Failed);
        Assert.Equal(head, await RemoteHead(Story));
        Assert.DoesNotContain(Labels.Screened, board.Cards[1].Labels);
        Assert.DoesNotContain(Labels.Ruling, board.Cards[1].Labels);
    }

    [Fact]
    public async Task AHoldNamesOnlyTheWorkflowTheBuilderEdited()
    {
        const string own = ".github/workflows/own.yml";
        await Seed();
        await MainMovesPastTheBranch(Workflow);
        var board = Board();

        var outcome = await Run(new Acting(async dir =>
        {
            await Shell.Git(dir, "merge", "-q", "--no-edit", "origin/main");
            await Commit(dir, own);
        }), board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Superset(new HashSet<string> { Labels.Ruling, Labels.Screened }, board.Cards[1].Labels);
        var said = Assert.Single(board.Cards[1].Comments);
        Assert.Contains($"`{own}`", said.Body);
        Assert.DoesNotContain(Workflow, said.Body);
    }

    [Fact]
    public async Task AWorkflowEditIsHeldThoughTheSeatMovedItsOwnMainRef()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        var head = await RemoteHead(Story);
        var board = Board();

        var outcome = await Run(new Acting(async dir =>
        {
            await Commit(dir, Workflow);
            await Shell.Git(dir, "update-ref", "refs/remotes/origin/main", "HEAD");
        }), board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Equal(head, await RemoteHead(Story));
        Assert.Superset(new HashSet<string> { Labels.Ruling, Labels.Screened }, board.Cards[1].Labels);
        Assert.Contains($"`{Workflow}`", Assert.Single(board.Cards[1].Comments).Body);
    }

    // A new branch: the voyage starts from main, and the seat moves its main past its own workflow edit.
    static Func<string, Task> EditAWorkflowAndHideItBehindMain()
    {
        return async dir =>
        {
            await Commit(dir, Workflow);
            var edit = (await Shell.GitOut(dir, "rev-parse", "HEAD")).Trim();
            await Commit(dir, "src/Foo.cs");
            await Shell.Git(dir, "update-ref", "refs/remotes/origin/main", edit);
        };
    }

    [Fact]
    public async Task AWorkflowEditOnANewBranchIsHeldThoughTheSeatMovedItsMainPastIt()
    {
        await Seed();
        var board = Board();

        var outcome = await Run(new Acting(EditAWorkflowAndHideItBehindMain()), board, new Lines());

        Assert.True(outcome.Failed);
        Assert.Null(await RemoteHead(Story));
        Assert.Superset(new HashSet<string> { Labels.Ruling, Labels.Screened }, board.Cards[1].Labels);
        Assert.Contains($"`{Workflow}`", Assert.Single(board.Cards[1].Comments).Body);
    }

    [Fact]
    public async Task ACrashedSeatsWorkflowEditOnANewBranchStaysLocalThoughItMovedItsMainPastIt()
    {
        await Seed();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Run(new Acting(EditAWorkflowAndHideItBehindMain(), new InvalidOperationException("crashed")), Board(), new Lines()));

        Assert.Null(await RemoteHead(Rescue));
        Assert.Null(await RemoteHead(Story));
    }

    [Fact]
    public async Task ARefusalFollowedByADeadVoyageIsNotStalled()
    {
        await Seed();
        var board = Board();
        await Run(new Seat(Workflow, null), board, new Lines());
        board.Cards[1].Labels.ExceptWith([Labels.Ruling, Labels.Screened]);

        await Run(new Seat(null, null), board, new Lines());
        var outcome = await Run(new Seat(null, null), board, new Lines());

        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.Equal("dead voyage (exit 0)", outcome.Summary);
    }

    [Fact]
    public async Task AReleasedStorysKeptWorkIsPushedWithoutASeat()
    {
        await Seed();
        var board = Board();
        var seat = new Seat(Workflow, null, "fix(stack): a workflow edit\n\nThe first builder's words.");
        await Run(seat, board, new Lines());
        Allow(board);

        var outcome = await Run(new NoSeat(), board, new Lines());

        Assert.Equal(seat.Committed, await RemoteHead(Story));
        var pr = Assert.Single(Repo.Opened);
        Assert.Equal(Story, pr.Branch);
        Assert.Contains("a workflow edit", pr.Title);
        Assert.Contains("The first builder's words.", pr.Body);
        Assert.Equal("Opened", outcome.Event);
    }

    // A carry a builder made and the screen refused is kept as any work: delivered once the screen lifts, its PR names
    // the merges it settles, as the carry of any other voyage does.
    [Fact]
    public async Task ACarrysKeptWorkIsDeliveredNamingTheMergesItSettles()
    {
        var (board, _) = await UnderARelease("1.3.1");
        await MergedOnTheLine();
        await Run(new Seat(Workflow, null, "fix: the price, carried\n\nWords."), board, new Lines(), configure: CarryRead("**/fix.txt"));
        Allow(board);

        var outcome = await Run(new NoSeat(), board, new Lines(), configure: CarryRead("**/fix.txt"));

        Assert.Equal("Opened", outcome.Event);
        var pr = Assert.Single(Repo.Opened);
        Assert.Equal("story/app-1-carry", pr.Branch);
        Assert.Contains(Markers.Carried([8]), pr.Body);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains(Markers.CarryPr(101), StringComparison.Ordinal));
    }

    [Fact]
    public async Task KeptWorkThatNoLongerAppliesIsRebuilt()
    {
        await Seed();
        var board = Board();
        await Run(new Seat(Workflow, null, "fix(stack): a workflow edit\n\nWords."), board, new Lines());
        Allow(board);
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        var seat = new Seat("work.txt", null, "fix(stack): rebuilt\n\nNew words.");

        await Run(seat, board, new Lines());

        Assert.Equal(1, seat.Runs);
        Assert.Equal(seat.Committed, await RemoteHead(Story));
        Assert.Contains("New words.", Assert.Single(Repo.Opened).Body);
    }

    [Fact]
    public async Task KeptWorkForANewBranchIsRebuiltOnceTheStoryMergedSince()
    {
        await Seed();
        var board = Board();
        await Run(new Seat(Workflow, null, "fix(stack): a workflow edit\n\nStale words."), board, new Lines());
        Allow(board);
        Repo.Merged.Add(new PrRef(8, "a story", Story, DateTimeOffset.UtcNow, "acme/app"));
        var seat = new Seat("work.txt", null, "fix(stack): rebuilt\n\nNew words.");

        await Run(seat, board, new Lines());

        Assert.Equal(1, seat.Runs);
        Assert.Equal(seat.Committed, await RemoteHead(Story));
        Assert.Contains("New words.", Assert.Single(Repo.Opened).Body);
    }

    // CloseFixedReds on another machine while the seat builds: the story closes under the voyage.
    sealed class Closing(MemoryBoard board, IAgent inner, DateTimeOffset? wall = null) : IAgent
    {
        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            var result = await inner.Run(run, ct);
            await board.SetStage(1, Stages.Closed, ct);
            await board.Close(1, ct);
            return wall is null ? result : result with { QuotaRefused = true, QuotaUntil = wall };
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    [Fact]
    public async Task AStoryClosedWhileTheSeatRanDeliversNothing()
    {
        await Seed();
        var board = Board();

        var outcome = await Run(new Closing(board, new Seat("work.txt", null, "fix(stack): a fix\n\nWords.")), board, new Lines());

        Assert.True(outcome.Idle);
        Assert.Null(await RemoteHead(Story));
        Assert.Null(await RemoteHead(Rescue));
        Assert.Empty(Repo.Opened);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage, StringComparison.Ordinal));
        Assert.Equal(Stages.Closed, board.Cards[1].Stage);
        Assert.NotNull(board.Cards[1].ClosedAt);
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
    }

    // A seat that commits nothing and meets the usage wall.
    sealed class Walled(DateTimeOffset until) : IAgent
    {
        public string Driver => "test";

        public Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            return Task.FromResult(new AgentResult(1, false, until, true, null));
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    [Fact]
    public async Task TheQuotaCommentSpeaksOnlyOfThisJobsRefusalAndNamesAFarDayAsADay()
    {
        await Seed();
        var board = Board();
        var until = DateTimeOffset.UtcNow.AddDays(3);

        await Run(new Walled(until), board, new Lines());

        var comment = Assert.Single(board.Cards[1].Comments).Body;
        Assert.DoesNotContain("the harness starts nothing", comment, StringComparison.Ordinal);
        Assert.Contains($"until {until:ddd HH:mm} UTC", comment, StringComparison.Ordinal);
    }

    // The board stops answering while the seat builds, as when the network goes down.
    sealed class Dropping(MemoryBoard board, IAgent inner) : IAgent
    {
        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            var result = await inner.Run(run, ct);
            board.LabelsDown = true;
            return result;
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    [Fact]
    public async Task ABoardThatDoesNotAnswerBeforeThePushStillGetsTheWorkPushed()
    {
        await Seed();
        var board = Board();
        var seat = new Seat("work.txt", null, "fix(stack): a fix\n\nWords.");

        await Run(new Dropping(board, seat), board, new Lines());

        Assert.Equal(seat.Committed, await RemoteHead(Story));
    }

    [Fact]
    public async Task AStoryClosedWhileTheSeatMetTheQuotaWallKeepsTheWall()
    {
        await Seed();
        var board = Board();
        var wall = DateTimeOffset.UtcNow.AddHours(3);

        var outcome = await Run(new Closing(board, new Seat("work.txt", null, "fix(stack): a fix\n\nWords."), wall), board, new Lines());

        Assert.True(outcome.Idle);
        Assert.Equal(wall, outcome.QuotaUntil);
        Assert.Empty(JobEvents.Fired(outcome));
        Assert.Empty(Repo.Opened);
    }

    // A seat whose agent's API ended it, as the stream's result reads it (StreamSignals.Read): it commits
    // one file when path is given and leaves the ending file it names, then its API fails it.
    sealed class ApiEnded(AgentApiFailure? failure, string? path = null, string? file = null, bool spent = false) : IAgent
    {
        public string Committed { get; private set; } = "";

        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            if (path is not null)
            {
                var at = Path.Combine(run.WorkDir, path);
                Directory.CreateDirectory(Path.GetDirectoryName(at)!);
                await File.WriteAllTextAsync(at, "work\n", ct);
                await Shell.Git(run.WorkDir, "add", "-A", "--", path);
                await Shell.Git(run.WorkDir, "commit", "-q", "-m", "work");
                Committed = await Shell.Git(run.WorkDir, "rev-parse", "HEAD");
            }
            if (file is not null) await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", file), "fix(stack): words\n\nThe words.", ct);
            return new AgentResult(1, false, null, false, "API Error: Can't reach the API server — check your internet or DNS (EAI_AGAIN)", failure) { TurnsSpent = spent };
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    [Theory]
    [InlineData(null, "did not answer")]
    [InlineData(529, "answered 529")]
    public async Task ASeatItsAgentsApiEndedWithNoEndingFileEndsOnTheProviderAndNeverStalls(int? status, string said)
    {
        await Seed();
        var board = Board();
        var seat = new ApiEnded(new AgentApiFailure(status));

        var first = await Assert.ThrowsAsync<AgentApiException>(() => Run(seat, board, new Lines()));
        await Assert.ThrowsAsync<AgentApiException>(() => Run(seat, board, new Lines()));
        await Assert.ThrowsAsync<AgentApiException>(() => Run(seat, board, new Lines()));

        Assert.Equal(status, first.Failure.Status);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.DoesNotContain(Labels.Claimed, board.Cards[1].Labels);
        Assert.Single(board.Cards[1].Comments);
        Assert.All(board.Cards[1].Comments, c =>
        {
            Assert.DoesNotContain(Markers.Voyage, c.Body, StringComparison.Ordinal);
            Assert.StartsWith($"The voyage ended on the provider on {new HarnessOptions().Machine}: the agent's API {said}. It does not count toward `stalled`", c.Body, StringComparison.Ordinal);
        });
        Assert.Empty(Repo.Opened);
    }

    // An outage of the agent's API is said once, however it reads from one try to the next.
    [Fact]
    public async Task AnOutageOfTheAgentsApiIsSaidOnceOnTheStoryHoweverItReads()
    {
        await Seed();
        var board = Board();

        foreach (int? status in new int?[] { 529, null, 529 })
        {
            await Assert.ThrowsAsync<AgentApiException>(() => Run(new ApiEnded(new AgentApiFailure(status)), board, new Lines()));
        }

        var said = Assert.Single(board.Cards[1].Comments).Body;
        Assert.Contains("the agent's API answered 529", said, StringComparison.Ordinal);
        Assert.DoesNotContain("harness:", Markers.StripStory(said), StringComparison.Ordinal);
    }

    // The outage a review told of speaks for the builder; a seat that left no result ends nothing of it and keeps its
    // own word; one the API answered ends it, whatever became of its work, and the next outage is said anew.
    [Fact]
    public async Task AnOutageStandsAcrossSeatsUntilOneGetsPastTheProvider()
    {
        await Seed();
        var board = Board();
        await board.Comment(1, $"The review of PR #7 ended on the provider on another: the agent's API answered 529. — harness\n{Markers.ProviderEnded(Markers.FailedApi)}\n{Markers.Uncounted}");

        await Assert.ThrowsAsync<AgentApiException>(() => Run(new ApiEnded(new AgentApiFailure(null)), board, new Lines()));
        Assert.Single(board.Cards[1].Comments);
        await Assert.ThrowsAsync<AgentApiException>(() => Run(new ApiEnded(new AgentApiFailure(null, 137)), board, new Lines()));
        Assert.Equal(2, board.Cards[1].Comments.Count);
        await Assert.ThrowsAsync<AgentApiException>(() => Run(new ApiEnded(new AgentApiFailure(529)), board, new Lines()));
        Assert.Equal(2, board.Cards[1].Comments.Count);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains(Markers.ProviderBack, StringComparison.Ordinal));

        await Run(new Asking(), board, new Lines());
        Assert.EndsWith(Markers.ProviderBack, board.Cards[1].Comments[0].Body, StringComparison.Ordinal);
        var before = board.Cards[1].Comments.Count;
        await Assert.ThrowsAsync<AgentApiException>(() => Run(new ApiEnded(new AgentApiFailure(503)), board, new Lines()));

        Assert.Equal(before + 1, board.Cards[1].Comments.Count);
        Assert.Contains("the agent's API answered 503", board.Cards[1].Comments[^1].Body, StringComparison.Ordinal);
    }

    // An outage between two seats that left no result is no word between them.
    [Fact]
    public async Task AnOutageBetweenTwoSeatsThatLeftNoResultDoesNotStartTheirCountOver()
    {
        await Seed();
        var board = Board();
        var silent = new ApiEnded(new AgentApiFailure(null, 137));
        await Assert.ThrowsAsync<AgentApiException>(() => Run(silent, board, new Lines()));
        await Assert.ThrowsAsync<AgentApiException>(() => Run(new ApiEnded(new AgentApiFailure(529)), board, new Lines()));

        var second = await Run(silent, board, new Lines());

        Assert.Equal("dead voyage (exit 1)", second.Summary);
        Assert.Contains(new HarnessTexts().SeatSilentTwice, board.Cards[1].Comments[^1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADeadVoyageWhoseSeatUsedAllItsTurnsSaysSo()
    {
        await Seed();
        var board = Board();

        var outcome = await Run(new ApiEnded(null, spent: true), board, new Lines());

        Assert.Equal("dead voyage (the seat used all its turns)", outcome.Summary);
        var said = Assert.Single(board.Cards[1].Comments).Body;
        Assert.Contains("no PR and no hand-off (the seat used all its turns)", said, StringComparison.Ordinal);
        Assert.DoesNotContain("exit 1", said, StringComparison.Ordinal);
        Assert.Contains(Markers.Voyage, said, StringComparison.Ordinal);
    }

    // A seat whose process left no result is the provider's once: the story's next seat that ends the same way is a
    // dead voyage, said with what failed both times, and the one after it is the second.
    [Fact]
    public async Task ASecondSeatInARowThatLeftNoResultIsADeadVoyage()
    {
        await Seed();
        var board = Board();
        var seat = new ApiEnded(new AgentApiFailure(null, 137));

        await Assert.ThrowsAsync<AgentApiException>(() => Run(seat, board, new Lines()));
        var second = await Run(seat, board, new Lines());
        var third = await Run(seat, board, new Lines());

        Assert.Equal("dead voyage (exit 1)", second.Summary);
        Assert.True(third.Failed);
        var comments = board.Cards[1].Comments.Select(c => c.Body).ToList();
        Assert.Equal(3, comments.Count);
        Assert.StartsWith("The voyage ended on the provider", comments[0], StringComparison.Ordinal);
        Assert.DoesNotContain(Markers.Voyage, comments[0], StringComparison.Ordinal);
        Assert.Contains(new HarnessTexts().SeatSilentTwice, comments[1], StringComparison.Ordinal);
        Assert.Contains(new HarnessTexts().NextDeadStalls, comments[1], StringComparison.Ordinal);
        Assert.Contains(Markers.Voyage, comments[1], StringComparison.Ordinal);
        Assert.Contains(new HarnessTexts().ThisDeadStalls, comments[2], StringComparison.Ordinal);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    // A voyage that ended on its own between two seats that left no result: the second of them is the first again.
    [Fact]
    public async Task AVoyageThatEndedOnItsOwnBetweenTwoSeatsThatLeftNoResultStartsTheCountOver()
    {
        await Seed();
        var board = Board();
        var seat = new ApiEnded(new AgentApiFailure(null, 137));
        await Assert.ThrowsAsync<AgentApiException>(() => Run(seat, board, new Lines()));
        await Run(new Asking(), board, new Lines());

        await Assert.ThrowsAsync<AgentApiException>(() => Run(seat, board, new Lines()));

        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain(Markers.Voyage, c.Body, StringComparison.Ordinal));
        Assert.Equal(2, board.Cards[1].Comments.Count(c => c.Body.Contains(Markers.ProviderEnded(Markers.SilentSeat), StringComparison.Ordinal)));
    }

    // The push comes before the ending: what the seat committed goes up though its API ended it.
    [Fact]
    public async Task ASeatItsAgentsApiEndedStillGetsItsCommitsPushed()
    {
        await Seed();
        var board = Board();
        var seat = new ApiEnded(new AgentApiFailure(null), path: "work.txt");

        await Assert.ThrowsAsync<AgentApiException>(() => Run(seat, board, new Lines()));

        Assert.Equal(seat.Committed, await RemoteHead(Story));
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage, StringComparison.Ordinal));
    }

    // The screen holds for a seat its API ended as for any push: nothing goes up and the story is held.
    [Fact]
    public async Task ASeatItsAgentsApiEndedThatTouchedAProtectedPathPushesNothing()
    {
        await Seed();
        var board = Board();
        var seat = new ApiEnded(new AgentApiFailure(null), path: Workflow);

        var outcome = await Run(seat, board, new Lines());

        Assert.Equal("push refused — protected paths touched, held for a hand", outcome.Summary);
        Assert.Null(await RemoteHead(Story));
        Assert.Contains(Labels.Ruling, board.Cards[1].Labels);
    }

    // A seat that wrote its ending before its API failed it ends by that file.
    [Fact]
    public async Task ASeatThatWroteItsEndingBeforeItsAgentsApiFailedEndsByIt()
    {
        await Seed();
        var board = Board();
        var seat = new ApiEnded(new AgentApiFailure(null), path: "work.txt", file: "pr.md");

        var outcome = await Run(seat, board, new Lines());

        Assert.Equal("PR #101 opened; the gate decides", outcome.Summary);
        Assert.Single(Repo.Opened);
    }

    // A seat that dies with its API answering is a dead voyage: a 400, or no API failure at all.
    [Fact]
    public async Task ASeatThatDiesWithItsApiAnsweringIsStillADeadVoyage()
    {
        await Seed();
        var board = Board();

        var outcome = await Run(new ApiEnded(null), board, new Lines());

        Assert.Equal("dead voyage (exit 1)", outcome.Summary);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains(Markers.Voyage, StringComparison.Ordinal));
    }

    // A seat that leaves what a tool of it may leave in the dossier: a folder without write permission,
    // holding a file, beside its ending. Then what the next seat finds there at its start.
    sealed class Leaving(string? runsAs = null) : IAgent
    {
        public bool? Found { get; private set; }

        public string Driver => "test";

        public string? RunsAs => runsAs;

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            var voyage = Path.Combine(run.WorkDir, ".voyage");
            Found = Directory.Exists(Path.Combine(voyage, "cache")) || File.Exists(Path.Combine(voyage, "out", "handoff.md"));
            var cache = Directory.CreateDirectory(Path.Combine(voyage, "cache")).FullName;
            await File.WriteAllTextAsync(Path.Combine(cache, "kept"), "a tool's", ct);
            File.SetUnixFileMode(cache, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            await File.WriteAllTextAsync(Path.Combine(voyage, "out", "handoff.md"), "Nothing to change yet.", ct);
            return new AgentResult(0, false, null, false, null);
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    [FactOn("unix"), System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task AReadOnlyFolderTheLastSeatLeftInTheDossierIsGoneWhenTheNextSeatStarts()
    {
        await Seed();
        var board = Board();
        await Run(new Leaving(), board, new Lines());
        var next = new Leaving();

        var outcome = await Run(next, board, new Lines());

        Assert.False(next.Found);
        Assert.Equal("HandedOff", outcome.Event);
    }

    [FactOn("unix"), System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task ADossierTheCodeAccountCannotRemoveIsTheMachinesFaultNamingTheStep()
    {
        await Seed();
        var board = Board();
        await Run(new Leaving(), board, new Lines());
        using var sudo = new ChildEnvironmentTests.FakeSudo();
        var next = new Leaving("builder");

        var fault = await Assert.ThrowsAsync<WorkspaceFault>(() => Run(next, board, new Lines(), runCodeAs: "builder"));

        Assert.Equal("reset .voyage", fault.Step);
        Assert.Null(next.Found);
    }

    // The counts line of the story.md a seat finds on disk.
    static string CountsIn(string work)
    {
        return File.ReadAllLines(Path.Combine(work, ".voyage", "story.md")).Single(l => l.StartsWith("Voyages so far:", StringComparison.Ordinal));
    }

    static string Machine => new HarnessOptions().Machine;

    // The account's usage wall meets the seat as it ends.
    sealed class Spent(IAgent inner) : IAgent
    {
        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            return (await inner.Run(run, ct)) with { QuotaRefused = true, QuotaUntil = DateTimeOffset.UtcNow.AddHours(1) };
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return inner.ScriptEnvironment(name, workDir, ct);
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    // The builder committed and wrote its ending, and its closing turn met the usage wall: the voyage ends as that
    // ending, its PR opened or its question asked, and no wall is said on the story.
    [Fact]
    public async Task AnEndingWrittenBeforeTheUsageWallIsTheVoyagesEnding()
    {
        await Seed();
        var board = Board();
        var seat = new Seat("src/a.txt", null, "feat: a story\n\nWords.");

        var opened = await Run(new Spent(seat), board, new Lines());
        var asked = await Run(new Spent(new Asking()), board, new Lines());

        Assert.Equal("Opened", opened.Event);
        Assert.Null(opened.QuotaUntil);
        Assert.Equal(seat.Committed, await RemoteHead(Story));
        Assert.Single(Repo.Opened);
        Assert.Equal("Ruling", asked.Event);
        Assert.Null(asked.QuotaUntil);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("Where does the fix land?", StringComparison.Ordinal));
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("usage limit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AVoyageTheUsageWallEndedWithNoEndingIsTheWalls()
    {
        await Seed();
        var board = Board();

        var walled = await Run(new Spent(new Acting(_ => Task.CompletedTask, file: null, exit: 1)), board, new Lines());

        Assert.Equal("quota", walled.Summary);
        Assert.NotNull(walled.QuotaUntil);
        Assert.Null(walled.Event);
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("usage limit", StringComparison.Ordinal));
        Assert.All(board.Cards[1].Comments, c => Assert.DoesNotContain(Markers.Voyage, c.Body, StringComparison.Ordinal));
    }

    // AC6, AC11: a voyage that opened the PR, one that pushed a round and one that died make three; the
    // quota's ending and the voyage starting make none, and a PR closed unmerged takes none back.
    [Fact]
    public async Task EveryVoyageThatEndedOnItsOwnCountsHoweverItEnded()
    {
        await Seed();
        var board = Board();
        var opened = await Run(new Seat("src/a.txt", null, "feat: a story\n\nWords."), board, new Lines());
        Repo.Open.Add(new PrRef(101, "a story", Story, null, "acme/app"));
        var pushed = await Run(new Seat("src/b.txt", null, "feat: a story\n\nMore."), board, new Lines());
        var dead = await Run(new Acting(_ => Task.CompletedTask, file: null, exit: 1), board, new Lines());
        var walled = await Run(new Spent(new Acting(_ => Task.CompletedTask, file: null, exit: 1)), board, new Lines());
        string? fourth = null;
        await Run(new Seat("src/c.txt", null, "feat: a story\n\nAgain.", w => fourth = CountsIn(w)), board, new Lines());
        Repo.Open.Clear();
        string? fifth = null;
        await Run(new Seat("src/d.txt", null, "feat: a story\n\nOnce more.", w => fifth = CountsIn(w)), board, new Lines());

        Assert.Equal("Opened", opened.Event);
        Assert.Equal("Pushed", pushed.Event);
        Assert.Equal("dead voyage (exit 1)", dead.Summary);
        Assert.Equal("quota", walled.Summary);
        Assert.Equal($"Voyages so far: 3 · dead in a row: 1 · stalls since a person last moved it: 0 · builds today on {Machine}: 0", fourth);
        Assert.StartsWith("Voyages so far: 4 · dead in a row: 1 ·", fifth);
        Assert.Single(board.Cards[1].Comments, c => c.Body.Contains("PR #101 opened"));
    }

    // K6: the comment a voyage leaves only to say it ended is no word between two breaks, as the nothing it
    // said before was not; one that said something on the story still is.
    [Fact]
    public async Task AVoyagesBareEndKeepsTheBreaksInARow()
    {
        await Seed();
        var board = Board();
        var markers = new Markers("review");
        await board.Comment(1, $"The job broke. — harness\n{Markers.Broke}");
        await Run(new Seat("src/a.txt", null, "feat: a story\n\nWords."), board, new Lines());

        Assert.Equal(1, markers.InARow(board.Cards[1].Comments, Markers.Broke, "harness"));

        await Run(new Acting(_ => Task.CompletedTask, file: null, exit: 1), board, new Lines());

        Assert.Equal(0, markers.InARow(board.Cards[1].Comments, Markers.Broke, "harness"));
    }

    // AC12: the builder after a stall's analysis reads the deaths before it spent.
    [Fact]
    public async Task TheBuilderAfterADeadStallReadsNoDeathInARow()
    {
        await Seed();
        var board = Board();
        var dies = new Acting(_ => Task.CompletedTask, file: null, exit: 1);
        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());
        await Run(dies, board, new Lines());
        await board.Lift(1, Labels.Stalled, own: true);

        string? read = null;
        await Run(new Seat("src/a.txt", null, "feat: a story\n\nWords.", w => read = CountsIn(w)), board, new Lines());

        Assert.Equal($"Voyages so far: 2 · dead in a row: 0 · stalls since a person last moved it: 1 · builds today on {Machine}: 0", read);
    }

    // AC6, AC14: this machine's builds of the story against its worker's cap; by hand, the number alone.
    [Fact]
    public async Task TheBuilderReadsThisMachinesBuildsAgainstTheCap()
    {
        await Seed();
        var history = new JobHistory(Path.Combine(_root, "history"));
        for (var i = 0; i < 3; i++)
        {
            var at = DateTimeOffset.UtcNow.AddHours(-i - 1);
            history.Record(new JobRecord($"{i}-dev-1", "dev #1", 1, at, at.AddMinutes(1), "handed off", "x.log", "ok", true));
        }
        var worker = new WorkerOptions { Type = "Develop", Seat = "gru", DailyCap = 6 };
        var board = Board();

        string? capped = null;
        await Run(new Seat("src/a.txt", null, "feat: a story\n\nWords.", w => capped = CountsIn(w)), board, new Lines(), worker);
        string? manual = null;
        await Run(new Seat("src/b.txt", null, "feat: a story\n\nMore.", w => manual = CountsIn(w)), board, new Lines(), worker,
            item: new WorkItem(WorkKind.Dev, 1, null, "manual", "manual", Worker: "develop"));

        Assert.EndsWith($"builds today on {Machine}: 3 of 6", capped);
        Assert.EndsWith($"builds today on {Machine}: 3", manual);
    }
}
