// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Agents;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A release job on a real remote, with a code host that merges, a board in memory and scripted seats. The
// product's suite is the checkout's tests/ folder: each file is a test by its name, red when its text says
// so, and a filter runs the ones it names. The gate's own run is red while a file named gate-red is there.
sealed class RedRig : IDisposable
{
    public const string ShopRed = "Regression red on main (Shop)";
    public const string Price = "Acme.Shop.E2E.Tests.PriceTests.KeepsItsRow";
    public const string Title = "Acme.Shop.E2E.Tests.TitleTests.Opens";
    public const string Pin = "pin.props";
    public const string Lib = "acme/lib";

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "harness-red-" + Guid.NewGuid().ToString("N"));

    public string Remote => Path.Combine(Root, "remote.git");
    public string Seed => Path.Combine(Root, "seed");
    public string Log => Path.Combine(Root, "job.log");

    // One line a run of the suite or of the gate's own: what it was asked, on which commit, and whether its turn was held.
    string RanFile => Path.Combine(Root, "ran");

    public MemoryBoard Board { get; } = new();
    public Host Repo { get; }
    public LibHost LibRepo { get; } = new();
    public Crew Seats { get; } = new();
    public BuildLeases Leases { get; }
    public HarnessOptions Options { get; }
    public JobContext Ctx { get; private set; } = null!;

    // The fleet's locks as the jobs reach them, where a test holds any.
    public IStoryLock? Locks { get; init; }

    public RedRig(int builds = 1)
    {
        Repo = new Host(Remote, Path.Combine(Root, "host"));
        Leases = new BuildLeases(builds);
        var suite = Path.Combine(Root, "suite.sh");
        var gate = Path.Combine(Root, "gate.sh");
        Options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(Root, "work"),
            CommitName = "harness",
            CommitEmail = "harness@example.com",
            RedLabels = ["p1"],
            Repositories =
            [
                new RepositoryOptions { Name = "acme/app" },
                new RepositoryOptions { Name = Lib, BranchPrefix = "lib", Label = "area:lib", Pin = new PinOptions { File = Pin, Pattern = "<V>([^<]+)</V>", Ref = "v{version}" } },
            ],
            Seats =
            {
                ["timo"] = new AgentOptions { Signature = "— Timo", Model = "m", Prompt = "analyze" },
                ["gru"] = new AgentOptions { Signature = "— Gru", Model = "m", Prompt = "build" },
                ["vigia"] = new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "read" },
            },
            Workers =
            {
                ["analyze"] = new WorkerOptions { Type = "Analyze", Seat = "timo" },
                ["develop"] = new WorkerOptions { Type = "Develop", Seat = "gru" },
                ["review"] = new WorkerOptions { Type = "Review", Seat = "vigia" },
                ["verify-pr"] = new WorkerOptions { Type = "Verify", Command = gate },
                ["release"] = Release("Shop", suite),
                ["release-clinic"] = Release("Clinic", suite),
            },
        };
    }

    static WorkerOptions Release(string product, string suite)
    {
        return new WorkerOptions
        {
            Type = "Release", Product = product, Workflow = $"release-{product.ToLowerInvariant()}.yml", Paths = "shop.paths", Command = suite,
            When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 2 * * *" } },
            Rehearse = new ScheduleCondition { Start = "0 */4 * * *" },
        };
    }

    public void Dispose()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(Root, true);
    }

    // The remote with both tests green on main and tagged as Shop's last release.
    public async Task<string> Start(ILaneEnvironment? dotnet = null)
    {
        Directory.CreateDirectory(Root);
        const string run = """
            if [ -f suite-broken ]; then echo "MSBUILD : error MSB4177: Invalid property."; exit 1; fi
            found=0; red=0
            for f in tests/*; do
              t=$(basename "$f")
              case "$filter" in ''|*"~$t"|*"~$t|"*|*"=$t"|*"=$t|"*) ;; *) whole=${t%%(*}; case "$filter" in *"~$whole"|*"~$whole|"*) ;; *) continue;; esac;; esac
              found=1
              if grep -q red "$f"; then red=1; echo "  Failed $t [1 s]"; else echo "  Passed $t [1 s]"; fi
            done
            [ $found = 1 ] || echo "No test matches the given testcase filter \`$filter\` in Shop.dll"
            exit $red
            """;
        string Script(string filter)
        {
            return $"#!/bin/sh\nfilter=\"{filter}\"\necho \"suite $(git rev-parse HEAD) $HARNESS_LEASE_HELD $filter\" >> '{RanFile}'\n{run}\n";
        }
        Executable.Write(Path.Combine(Root, "suite.sh"), Script("$2"));
        Executable.Write(Path.Combine(Root, "gate.sh"), $"#!/bin/sh\necho \"gate $(git rev-parse HEAD) $HARNESS_LEASE_HELD\" >> '{RanFile}'\nif [ -f gate-red ]; then echo '  Failed Acme.Other.Tests.Breaks [1 s]'; exit 1; fi\nexit 0\n");
        // The browser project's runner: only its test runs are the suite's, its filter after --filter.
        var bin = Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName;
        Executable.Write(Path.Combine(bin, "dotnet"), $"#!/bin/sh\n[ \"$1\" = test ] || exit 0\nfilter=''\nwhile [ $# -gt 0 ]; do if [ \"$1\" = --filter ]; then filter=$(printf %s \"$2\" | tr -d '\\\\'); fi; shift; done\necho \"suite $(git rev-parse HEAD) $HARNESS_LEASE_HELD $filter\" >> '{RanFile}'\n{run}\n");
        await Shell.Git(Root, "init", "-q", "--bare", "-b", "main", Remote);
        await Shell.Git(Root, "clone", "-q", Remote, Seed);
        await Shell.Git(Seed, "checkout", "-q", "-B", "main");
        var workspace = new Workspace(Path.Combine(Root, "ws"), Remote, null, 1, "Gru", "gru@example.com");
        Ctx = new JobContext(Board, new RepositorySet([(Repo, Options.Repositories[0]), (LibRepo, Options.Repositories[1])]), new Dictionary<string, Workspace> { [Repo.Name] = workspace, [Lib] = workspace },
            Seats, Options, dotnet is null ? [] : [dotnet], NullLoggerFactory.Instance, Leases)
        {
            Builder = Builders.For(Options.Repositories[0].Build, () => Options.BuildNodes),
            Locks = Locks,
        };
        Seats.Leases = Leases;
        await Write("shop.paths", "shop/\ntests/\n");
        await Write(Pin, "<V>1.0.0</V>\n");
        await Write($"tests/{Price}", "green\n");
        await Write($"tests/{Title}", "green\n");
        await Write("shop/price.txt", "1\n");
        await Write("test/Shop.E2E/Shop.E2E.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        var first = await Commit("the start");
        await Shell.Git(Seed, "tag", "shop/v1.0.0");
        await Shell.Git(Seed, "push", "-q", "origin", "shop/v1.0.0");
        Repo.Newest = new Release("shop/v1.0.0", DateTimeOffset.UtcNow.AddDays(-1));
        Repo.Marks.Add(new StatusMark(first, Markers.SuiteContext("shop"), true, DateTimeOffset.UtcNow.AddDays(-1)));
        return first;
    }

    // The product's suite as a browser project the builder runs, its dotnet the rig's.
    public sealed class RigDotnet(RedRig rig) : ILaneEnvironment
    {
        public void Lane(IDictionary<string, string> env, bool credentials)
        {
            env["PATH"] = $"{Path.Combine(rig.Root, "bin")}:{env["PATH"]}";
        }

        public void Seat(IDictionary<string, string> env)
        {
        }
    }

    public async Task Write(string file, string? text)
    {
        var path = Path.Combine(Seed, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (text is null) File.Delete(path);
        else await File.WriteAllTextAsync(path, text);
    }

    // What is written, committed on the seed's branch and pushed to `branch`.
    public async Task<string> Commit(string message, string branch = "main")
    {
        await Shell.Git(Seed, "add", "-A");
        await Shell.Git(Seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", message);
        await Shell.Git(Seed, "push", "-q", "origin", $"HEAD:refs/heads/{branch}");
        return (await Shell.Git(Seed, "rev-parse", "HEAD")).Trim();
    }

    // The price's row broken by a commit of main: the red every test here starts from.
    public async Task<string> Break(string message = "feat(shop): the price moves (#40)")
    {
        await Write($"tests/{Price}", "red\n");
        await Write("shop/price.txt", "2\n");
        return await Commit(message);
    }

    public WorkItem DaysCut(string product = "Shop")
    {
        return Item(ReleaseJob.DaysCut, null, product);
    }

    public WorkItem Rehearsal()
    {
        return Item(ReleaseJob.Rehearsal, null, "Shop");
    }

    // The red an earlier job left, as the planner gives it to the product's next release job.
    public WorkItem GoesOn(int story, string product = "Shop")
    {
        return Item($"the red #{story} goes on", story, product);
    }

    static WorkItem Item(string why, int? story, string product)
    {
        return new WorkItem(WorkKind.Release, story, null, "release", why, $"release-{product.ToLowerInvariant()}.yml", Worker: product == "Shop" ? "release" : $"release-{product.ToLowerInvariant()}", ProductName: product);
    }

    public Task<JobOutcome> Run(WorkItem item, CancellationToken ct = default)
    {
        return new ReleaseJob(item, Ctx, new JobHistory(Path.Combine(Root, "history"))).Run(1, Log, ct);
    }

    // The red's story, as the job that found it filed it: failed when, and at which commit.
    public MemoryBoard.Card Red(string? at, TimeSpan age = default, string stage = Stages.Analyze, string title = ShopRed, params string[] labels)
    {
        var card = Board.Add(5, title, stage: stage, labels: ["p1", .. labels]);
        card.Comments.Add(new StoryComment(DateTimeOffset.UtcNow - age, $"Red.\n{ReleaseJob.FailedMarker} {Price} -->{(at is null ? "" : $"\n{Markers.RedAt(at)}")}", "harness"));
        return card;
    }

    // A commit of main as the squash of the red's own PR.
    public async Task<string> Land(string message = "app#5: the price keeps its row", int number = 70, int story = 5)
    {
        var sha = await Commit($"{message} (#{number})");
        Repo.Merged.Add(new PrRef(number, message, $"story/app-{story}", DateTimeOffset.UtcNow, "acme/app", sha));
        return sha;
    }

    // The workflow a cut pressed made its release: the tag on the commit, and the code host shows it.
    public async Task Released(string tag, string sha)
    {
        await Shell.Git(Remote, "tag", tag, sha);
        if (ReleaseVersion.PreRelease(tag)) Repo.Builds.Add(new Release(tag, DateTimeOffset.UtcNow));
        else Repo.Newest = new Release(tag, DateTimeOffset.UtcNow);
    }

    public Task Push(string sha, string branch)
    {
        return Shell.Git(Seed, "push", "-q", "origin", $"{sha}:refs/heads/{branch}");
    }

    public async Task Say(string body, TimeSpan age = default)
    {
        Board.Clock = DateTimeOffset.UtcNow - age;
        await Board.Comment(5, body);
        Board.Clock = null;
    }

    public static string Sorted(string kind, string? culprit = null, string test = Price)
    {
        return $"Sorted.\n{RedTriage.Marker(new Triage([new TriagedTest(test, kind, Culprit: culprit, Said: kind == RedTriage.Obvious ? "the price is 2" : null)]))}";
    }

    public IReadOnlyList<string> Ran => File.Exists(RanFile) ? File.ReadAllLines(RanFile) : [];

    public IReadOnlyList<string> Suites => [.. Ran.Where(l => l.StartsWith("suite ", StringComparison.Ordinal))];

    public int Gates => Ran.Count(l => l.StartsWith("gate ", StringComparison.Ordinal));

    // The filter of a run of the suite.
    public static string FilterOf(string ran)
    {
        return ran.Split(' ', 4)[3];
    }

    public Task<string?> Head(string branch)
    {
        return HeadOf(Remote, branch);
    }

    public static async Task<string?> HeadOf(string remote, string branch)
    {
        var r = await Shell.Run("git", ["rev-parse", "-q", "--verify", $"refs/heads/{branch}"], remote);
        return r.ExitCode == 0 ? r.Output.Trim() : null;
    }

    public async Task<string> At(string reference, string file)
    {
        return (await Shell.Git(Remote, "show", $"{reference}:{file}")).Trim();
    }

    // The day branches on the remote: a line's branch is none of them.
    public async Task<string> Branch()
    {
        var branches = (await Shell.Git(Remote, "for-each-ref", "--format=%(refname:short)", "refs/heads/release")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join('\n', branches.Where(ReleaseJob.IsDayBranch));
    }

    public string Thread => string.Join("\n====\n", Board.Cards[5].Comments.Select(c => c.Body));

    // A code host that keeps its PRs, their threads and its statuses, and squashes a merge onto the PR's base.
    public sealed class Host(string remote, string clone) : DevJobRunTests.FileRepository(remote), IRepository
    {
        readonly Dictionary<int, List<PrNote>> _threads = [];

        // Every write to the host, in order.
        public List<string> Acts { get; } = [];

        public List<StatusMark> Marks { get; } = [];

        public Release? Newest { get; set; }

        // The releases published before the newest, newest first.
        public List<Release> Older { get; } = [];

        // The pre-releases, which no list of the releases shows.
        public List<Release> Builds { get; } = [];

        public async Task<Release?> ReleaseAt(string tag, CancellationToken ct = default)
        {
            return (await Releases(ct)).Concat(Builds).FirstOrDefault(r => r.Tag == tag);
        }

        public List<(string Workflow, string Inputs)> Dispatched { get; } = [];

        // What happens on main right after a merge, and before the merges are read.
        public Func<string, Task>? Merging { get; set; }

        public Func<Task>? Asked { get; set; }

        public new async Task<IReadOnlyList<PrRef>> PrsOf(int story, string state, CancellationToken ct = default)
        {
            if (state == "merged" && Asked is { } first) await first();
            return [.. (state == "open" ? Open : state == "merged" ? Merged : []).Where(p => p.Head.EndsWith($"-{story}", StringComparison.Ordinal) || p.Head.EndsWith($"-{story}-carry", StringComparison.Ordinal))];
        }

        public override async Task<IReadOnlyList<OpenPr>> OpenPrs(CancellationToken ct = default)
        {
            var open = new List<OpenPr>();
            foreach (var p in Open) open.Add(new OpenPr(p.Number, p.Title, p.Head, await HeadOf(remote, p.Head) ?? "", CiState.Pending, Name, Guid.NewGuid().ToString(), HeadRepo: Name));
            return open;
        }

        public override async Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            var pr = Open.Concat(Merged).Single(p => p.Number == number);
            return new PullRequest(number, pr.Title, Open.Contains(pr), pr.Head, await HeadOf(remote, pr.Head) ?? "", false, Bodies.GetValueOrDefault(number, ""), Base: "main") { Merged = Merged.Contains(pr) };
        }

        public new Task<int> CreatePr(string branch, string title, string body, CancellationToken ct = default, string? onto = null)
        {
            var number = 70 + Opened.Count;
            Opened.Add((branch, title, body));
            Onto.Add(onto);
            Open.Add(new PrRef(number, title, branch, null, Name));
            Acts.Add($"opened #{number}");
            return Task.FromResult(number);
        }

        public new Task Comment(int pr, string body)
        {
            Said.Add((pr, body));
            if (!_threads.TryGetValue(pr, out var thread)) _threads[pr] = thread = [];
            thread.Add(new PrNote(DateTimeOffset.UtcNow, body, "harness"));
            Acts.Add($"said on #{pr}");
            return Task.CompletedTask;
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>(_threads.TryGetValue(pr, out var thread) ? [.. thread] : []);
        }

        public override async Task<IReadOnlyList<string>> Files(int pr, CancellationToken ct = default)
        {
            var of = Open.Concat(Merged).Single(p => p.Number == pr);
            return (await Shell.Git(remote, "diff", "--name-only", of.MergeSha is { } landed ? $"{landed}~1..{landed}" : $"main...{of.Head}")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }

        public override async Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            var open = Open.Single(p => p.Number == pr);
            if (!Directory.Exists(clone)) await Shell.Git(Path.GetDirectoryName(clone)!, "clone", "-q", remote, clone);
            await Shell.Git(clone, "fetch", "-q", "origin");
            await Shell.Git(clone, "checkout", "-q", "-B", "main", "origin/main");
            await Shell.Git(clone, "-c", "user.name=t", "-c", "user.email=t@example.com", "merge", "-q", "--squash", sha);
            await Shell.Git(clone, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", $"{open.Title} (#{pr})");
            await Shell.Git(clone, "push", "-q", "origin", "main");
            var landed = (await Shell.Git(clone, "rev-parse", "HEAD")).Trim();
            Open.Remove(open);
            Merged.Add(open with { MergedAt = DateTimeOffset.UtcNow, MergeSha = landed });
            Acts.Add($"merged #{pr}");
            if (Merging is { } then) await then(landed);
        }

        public new async Task<Merge?> MergeOf(int story, CancellationToken ct = default)
        {
            return (await PrsOf(story, "merged", ct)).Where(p => p.OntoDefault(DefaultBranch)).MaxBy(p => p.MergedAt) is { MergeSha: { } sha, MergedAt: { } at } ? new Merge(sha, at) : null;
        }

        public new async Task<string> Head(string branch, CancellationToken ct = default)
        {
            return await HeadOf(remote, branch) ?? "";
        }

        // What a PR's description says, for the ones that say anything.
        public Dictionary<int, string> Bodies { get; } = [];

        public override Task<IReadOnlyList<MergedPr>> MergedPrs(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<MergedPr>>([.. Merged.Select(pr => new MergedPr(pr, Bodies.GetValueOrDefault(pr.Number, "")))]);
        }

        // What happens on the code host when a status of this context is written.
        public Action<string>? Marking { get; set; }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Marking?.Invoke(context);
            Marks.Add(new StatusMark(sha, context, state == "success", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }

        // Main's commits, newest first, each with its marks as the newest write of a context left them.
        public new async Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            var main = (await Shell.Git(remote, "rev-list", "main")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return [.. main.SelectMany(sha => Marks.Where(m => m.Sha == sha).GroupBy(m => m.Context).Select(g => g.Last()))];
        }

        public new Task<IReadOnlySet<string>> RunningWorkflows(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        }

        public new Task<int> RunsSince(string workflow, DateTimeOffset at, CancellationToken ct = default)
        {
            return Task.FromResult(0);
        }

        public Exception? NextDispatchThrows { get; set; }

        public new Task Dispatch(string workflow, object inputs, CancellationToken ct = default)
        {
            var refused = NextDispatchThrows;
            NextDispatchThrows = null;
            if (refused is not null) throw refused;
            Dispatched.Add((workflow, inputs.ToString()!));
            Acts.Add($"dispatched {workflow}");
            return Task.CompletedTask;
        }

        // The tags a release's page was published for, with no file.
        public List<string> Pages { get; } = [];

        public new Task CreateRelease(string tag, CancellationToken ct = default, string? previous = null, bool latest = true)
        {
            Pages.Add(tag);
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<Release>>(Newest is { } newest ? [newest, .. Older] : [.. Older]);
        }

        public new async Task<IReadOnlyList<Merge>> Changes(string path, DateTimeOffset since, CancellationToken ct = default)
        {
            var log = await Shell.Git(remote, "log", "--format=%H %cI", "main", "--", path);
            return [.. log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')).Select(l => new Merge(l[0], DateTimeOffset.Parse(l[1], System.Globalization.CultureInfo.InvariantCulture)))];
        }

        public override async Task<string?> FileAt(string path, string reference, CancellationToken ct = default)
        {
            var r = await Shell.Run("git", ["show", $"{reference}:{path}"], remote);
            return r.ExitCode == 0 ? r.Output : null;
        }
    }

    // The pinned repository: a part of story `n` is merged there once it is in Merges, and every version holds it.
    public sealed class LibHost() : DevJobRunTests.FileRepository(""), IRepository
    {
        public override string Name => Lib;

        public new Task<Merge?> MergeOf(int story, CancellationToken ct = default)
        {
            return Task.FromResult(Merges.GetValueOrDefault(story));
        }

        public new Task<bool> Holds(string reference, string sha, CancellationToken ct = default)
        {
            return Task.FromResult(reference == "v1.0.1");
        }

        public new Task<IReadOnlyList<PrRef>> PrsOf(int story, string state, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrRef>>([.. (state == "open" ? Open : state == "merged" ? Merged : []).Where(p => p.Head != "leo/part")]);
        }

        // What it answers of a commit where it is not Holds: null, it knows no such commit or reference.
        public Func<string, bool?>? Knows { get; set; }

        public async Task<bool?> Reaches(string reference, string sha, CancellationToken ct = default)
        {
            return Knows is null ? await Holds(reference, sha, ct) : Knows(reference);
        }
    }

    // The seats by their prompt; each says in Took who ran, in which slot, and whether a second turn was free or asked.
    public sealed class Crew : IAgent
    {
        public BuildLeases? Leases { get; set; }

        public Func<AgentRun, int, Task>? Analyst { get; set; }

        public Func<AgentRun, int, Task>? Builder { get; set; }

        public Func<AgentRun, int, Task>? Reviewer { get; set; }

        public List<string> Took { get; } = [];

        public List<AgentRun> Runs { get; } = [];

        public List<int> Held { get; } = [];

        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            var who = run.Prompt.StartsWith("analyze", StringComparison.Ordinal) ? "analyst" : run.Prompt.StartsWith("build", StringComparison.Ordinal) ? "builder" : "reviewer";
            Took.Add(who);
            Runs.Add(run);
            Held.Add(Leases!.Held);
            var act = who switch { "analyst" => Analyst, "builder" => Builder, _ => Reviewer };
            if (act is null) throw new InvalidOperationException($"no {who} was expected");
            await act(run, Took.Count(t => t == who));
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

    // An analyst's Ready with this sort of the price's test, or none.
    public static Func<AgentRun, int, Task> Ready(string? triage = null, string body = "The shaped body.")
    {
        return async (run, _) =>
        {
            var dir = Path.Combine(run.WorkDir, ".analysis");
            await File.WriteAllTextAsync(Path.Combine(dir, "verdict.txt"), "VERDICT: ready\n");
            await File.WriteAllTextAsync(Path.Combine(dir, "body.md"), body);
            await File.WriteAllTextAsync(Path.Combine(dir, "comment.md"), "Claim, Done, Readers.");
            if (triage is not null) await File.WriteAllTextAsync(Path.Combine(dir, "triage.txt"), triage);
        };
    }

    // An analyst that files the fix in the pinned repository.
    public static Func<AgentRun, int, Task> Away()
    {
        return async (run, _) =>
        {
            var dir = Path.Combine(run.WorkDir, ".analysis");
            await File.WriteAllTextAsync(Path.Combine(dir, "verdict.txt"), "VERDICT: elsewhere\n");
            await File.WriteAllTextAsync(Path.Combine(dir, "body.md"), "The app's own half.");
            await File.WriteAllTextAsync(Path.Combine(dir, "comment.md"), "The fix goes in the library.");
            var part = Directory.CreateDirectory(Path.Combine(dir, "parts", "1")).FullName;
            await File.WriteAllTextAsync(Path.Combine(part, "title.txt"), "fix: the library's price");
            await File.WriteAllTextAsync(Path.Combine(part, "body.md"), "The library's half.");
            await File.WriteAllTextAsync(Path.Combine(part, "comment.md"), "Claim, Done, Readers.");
            await File.WriteAllTextAsync(Path.Combine(part, "labels.txt"), "area:lib\n");
        };
    }

    // A builder that writes these files, commits them and leaves the PR's words; a null text deletes one.
    public static Func<AgentRun, int, Task> BuildsIt(params (string File, string? Text)[] files)
    {
        return (run, _) => Build(run, files);
    }

    public static async Task Build(AgentRun run, params (string File, string? Text)[] files)
    {
        foreach (var (file, text) in files)
        {
            var path = Path.Combine(run.WorkDir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (text is null) File.Delete(path);
            else await File.WriteAllTextAsync(path, text);
        }
        await Shell.Git(run.WorkDir, ["add", "-A", "--", .. files.Select(f => f.File)]);
        await Shell.Git(run.WorkDir, "commit", "-q", "-m", "work");
        await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".voyage", "out", "pr.md"), "fix(shop): the price keeps its row\n\nBuilt.");
    }

    public static Func<AgentRun, int, Task> Reads(params string[] verdicts)
    {
        return (run, nth) => File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".review.md"), $"VERDICT: {verdicts[Math.Min(nth, verdicts.Length) - 1]}\nRead.");
    }
}
