// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// What waits with no worker to take it is said in the plan's notes, with why: a PR that names no story,
// a PR whose story no gate or review takes, a day's cut held by its check. These lines only list.
public class WaitsTests
{
    const string Sha = "5f0c1a2bcccccccc";
    const string ShopRed = "Regression red on main (Shop)";

    static HarnessOptions Options()
    {
        return new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = Fixture.Repo, Pin = new PinOptions { Branch = "stack/v{version}" } }],
        };
    }

    static OpenPr Open(int number, string title, string head, string headRepo = Fixture.Repo)
    {
        return new OpenPr(number, title, head, Sha, CiState.Green, Fixture.Repo, $"u{number}", HeadRepo: headRepo, CreatedAt: DateTimeOffset.UtcNow.AddDays(-11).AddHours(-1));
    }

    // A repository whose PR threads are kept in memory: a comment is on the thread at the next read.
    sealed class Threads
    {
        public Dictionary<int, List<PrNote>> Said { get; } = [];

        // PRs whose conversation the provider refuses to write on.
        public HashSet<int> Refused { get; } = [];

        public IRepository Repo(params OpenPr[] open)
        {
            return Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
            {
                ["get_Name"] = _ => Fixture.Repo,
                ["get_DefaultBranch"] = _ => "main",
                ["OpenPrs"] = _ => Task.FromResult<IReadOnlyList<OpenPr>>(open),
                ["Login"] = _ => Task.FromResult("harness"),
                ["Thread"] = a => Task.FromResult<IReadOnlyList<PrNote>>(Said.GetValueOrDefault((int)a[0]!)?.ToList() ?? []),
                ["Comment"] = a =>
                {
                    if (Refused.Contains((int)a[0]!)) return Task.FromException(new ProviderException("the conversation is locked", 403));
                    Said.TryAdd((int)a[0]!, []);
                    Said[(int)a[0]!].Add(new PrNote(DateTimeOffset.UtcNow, (string)a[1]!, "harness"));
                    return Task.CompletedTask;
                },
            });
        }
    }

    // The fleet's named locks, shared by every harness that takes one.
    sealed class FleetLocks : IStoryLock
    {
        readonly Dictionary<string, LockHolder> _named = [];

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
            return Task.FromResult(_named.TryAdd(name, holder));
        }

        public Task<bool> Release(string name, LockHolder owner, CancellationToken ct = default)
        {
            return Task.FromResult(_named.Remove(name));
        }

        public Task<bool> Renew(string name, LockHolder owner, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyDictionary<string, LockHolder>> Named(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, LockHolder>>(_named.ToDictionary());
        }
    }

    [Fact]
    public async Task APrThatNamesNoStoryIsReadAndAPinsAMergeBacksAndAForksAreNot()
    {
        var threads = new Threads();
        var repo = threads.Repo(
            Open(6120, "chore: tidy the scripts", "chore/tidy"),
            Open(6121, "stack: v0.1.2", "stack/v0.1.2"),
            Open(6122, "merge release/shop/20261221 back", "release/shop/20261221"),
            Open(6123, "a fork's idea", "idea", headRepo: "someone/app"),
            Open(6124, "app#12: a story", "story/app-12"));
        var options = Options();
        var unlinked = new List<UnlinkedPr>();

        var prs = await new SnapshotReader(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), null!, options).ReadPrs(repo, "main", CancellationToken.None, unlinked: unlinked);

        var pr = Assert.Single(unlinked);
        Assert.Equal((6120, "chore/tidy", false), (pr.Number, pr.Head, pr.Said));
        Assert.Equal(12, Assert.Single(prs).Story);
    }

    [Fact]
    public void TheNotesSayAPrThatNamesNoStoryWithItsAgeAndWhatLinksIt()
    {
        var options = Options();
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Ready").Build(), HarnessLoop.PlannerOptionsOf(options));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("names no story", StringComparison.Ordinal));

        var said = SampleWorkers.Plan(new Fixture().Story(1, "Ready").Build() with
        {
            Unlinked = [new UnlinkedPr(Fixture.Repo, 6120, "chore: tidy", "chore/tidy", DateTimeOffset.UtcNow.AddDays(-11).AddHours(-1), Said: true)],
        }, HarnessLoop.PlannerOptionsOf(options));

        Assert.Contains("PR #6120 names no story, open for 11 days — a title that opens with `app#N:` or a branch named `story/app-N` links it", said.Notes);
        Assert.Equal(plan.Items, said.Items);
        Assert.Equal(plan.Chores, said.Chores);
    }

    // Two passes of one harness, and a second harness that read the PR before the first said it: one word.
    [Fact]
    public async Task APrThatNamesNoStoryIsToldSoOnceWhicheverHarnessOfTheFleetTellsIt()
    {
        var threads = new Threads();
        var repo = threads.Repo();
        var options = Options();
        var repos = new RepositorySet([(repo, options.Repositories[0])]);
        var locks = new FleetLocks();
        var markers = new Markers("<!-- review -->");
        IReadOnlyList<UnlinkedPr> stale = [new UnlinkedPr(Fixture.Repo, 6120, "chore: tidy", "chore/tidy", null, Said: false)];
        LockHolder Box(string machine)
        {
            return new(machine, "unlinked", "Unlinked", DateTimeOffset.UtcNow, machine);
        }

        await HarnessLoop.SayUnlinked(repos, locks, markers, Box("box1"), stale, "names no story", NullLogger.Instance, CancellationToken.None);
        await HarnessLoop.SayUnlinked(repos, locks, markers, Box("box1"), stale, "names no story", NullLogger.Instance, CancellationToken.None);
        await HarnessLoop.SayUnlinked(repos, locks, markers, Box("box2"), stale, "names no story", NullLogger.Instance, CancellationToken.None);

        var said = Assert.Single(threads.Said[6120]);
        Assert.Contains(Markers.UnlinkedPr, said.Body);
        Assert.Empty(await locks.Named());
        Assert.True(Markers.UnlinkedPrSaid([said.Body]));
    }

    // A PR the provider refuses costs neither the pass nor the PRs after it, and leaves no lock behind.
    [Fact]
    public async Task APrThatRefusesTheWordLeavesThePassAndTheOtherPrsGoOn()
    {
        var threads = new Threads { Refused = { 6120 } };
        var options = Options();
        var repos = new RepositorySet([(threads.Repo(), options.Repositories[0])]);
        var locks = new FleetLocks();
        IReadOnlyList<UnlinkedPr> unlinked =
        [
            new UnlinkedPr(Fixture.Repo, 6120, "chore: locked", "chore/locked", null, Said: false),
            new UnlinkedPr(Fixture.Repo, 6121, "chore: tidy", "chore/tidy", null, Said: false),
        ];

        await HarnessLoop.SayUnlinked(repos, locks, new Markers("<!-- review -->"), new LockHolder("box1", "unlinked", "Unlinked", DateTimeOffset.UtcNow, "box1"), unlinked, "names no story", NullLogger.Instance, CancellationToken.None);

        Assert.Equal(6121, Assert.Single(threads.Said).Key);
        Assert.Empty(await locks.Named());
    }

    // Debug mode reads and plans the same and writes nothing (K5).
    [Fact]
    public async Task ADebugPassSaysAPrThatNamesNoStoryInItsNotesAndWritesNothing()
    {
        var hub = new FakeGitHub { Unlinked = 1 };
        using var harness = new FakeGitHub.Harness(hub, new HarnessOptions { Machine = "box", Mode = HarnessMode.Debug, Repositories = [new RepositoryOptions { Name = FakeGitHub.Repo }] });

        var pass = await harness.Start();

        Assert.Contains(pass.Plan!.Notes, n => n.StartsWith("PR #201 names no story, open for ", StringComparison.Ordinal));
        Assert.DoesNotContain(hub.Calls, c => !c.Call.StartsWith("GET ", StringComparison.Ordinal) && (c.Call.Contains("/comments", StringComparison.Ordinal) || c.Call.Contains("/labels", StringComparison.Ordinal)));
    }

    // AC2: a PR whose story stands where no gate or review takes it, is gone from the board, or wears a
    // hold a person owns, is said once; a story another note already names is not said again.
    [Fact]
    public void APrWhoseStoryNoGateOrReviewTakesIsSaidWithItsColumnOrHold()
    {
        var f = new Fixture()
            .Story(1, "Backlog").Pr(1, 10)
            .Story(2, "Released").Pr(2, 20)
            .Pr(3, 30)
            .Story(5, "In-Progress", "blocked").Pr(5, 50)
            .Story(6, "Review", "hand").Pr(6, 60).Pr(6, 61, repo: Fixture.Stack)
            .Story(7, "QA", "stalled").Pr(7, 70)
            .Story(8, "In-Progress").Pr(8, 80);
        foreach (var (at, hold) in Labels.Held.Index())
        {
            f.Story(100 + at, "Review", hold).Pr(100 + at, 900 + at);
        }

        var plan = SampleWorkers.Plan(f.Build());

        Assert.Contains("#1: PR #10 waits — its story stands in Backlog, which no gate or review takes", plan.Notes);
        Assert.Contains("#2: PR #20 waits — its story stands in Released, which no gate or review takes", plan.Notes);
        Assert.Contains("#3: PR #30 waits — its story is closed or not on the board", plan.Notes);
        Assert.Contains("#5: PR #50 waits — its story wears `blocked`", plan.Notes);
        Assert.Contains("#6: PR #60, framework PR #61 waits — its story wears `hand`", plan.Notes);
        foreach (var (at, _) in Labels.Held.Index())
        {
            Assert.Single(plan.Notes, note => note.StartsWith($"#{100 + at}:", StringComparison.Ordinal));
        }
        // K3: the stalled story outside Analyze has its own note, and only that one.
        Assert.Single(plan.Notes, n => n.StartsWith("#7:", StringComparison.Ordinal));
        Assert.Contains("#7: stalled in QA, not Analyze — a hand moves it", plan.Notes);
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("#8:", StringComparison.Ordinal));
    }

    // K1: the notes change nothing the plan does.
    [Fact]
    public void ThoseNotesLeaveThePlansItemsAndChoresAsTheyWere()
    {
        Fixture Board()
        {
            return new Fixture().Story(1, "In-Progress").Pr(1, 10, CiState.Red).Story(2, "Ready", "p1").Due("release-shop.yml");
        }
        var plain = SampleWorkers.Plan(Board().Build());
        var said = SampleWorkers.Plan(Board().Story(5, "Backlog").Pr(5, 50).Story(6, "Review", "hand").Pr(6, 60).Build() with
        {
            ReleaseNotes = ["Shop's day's cut waits for its Integration check: red at abcdef12"],
            Unlinked = [new UnlinkedPr(Fixture.Repo, 6120, "chore", "chore/x", null, false)],
        });

        Assert.Equal(plain.Items, said.Items);
        Assert.Equal(plain.Chores, said.Chores);
        Assert.Contains("Shop's day's cut waits for its Integration check: red at abcdef12", said.Notes);
        Assert.Contains("PR #6120 names no story — a title that opens with its story's reference or a branch named for its story links it", said.Notes);
    }

    // AC3: the day's cut that waits for its check is said, with why, the firing in the schedule's zone.
    [Fact]
    public void ADayCutThatWaitsForItsCheckIsSaidWithWhy()
    {
        var options = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "harness-settings.json"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Harness:Repositories:0:Build:Integration:0"] = "Acme.Data.Testing",
                ["Harness:Workers:integration:Type"] = "Release",
                ["Harness:Workers:integration:Product"] = "Integration",
                ["Harness:Workers:integration:Integration"] = "true",
                ["Harness:Workers:integration:When:Schedule:Start"] = "0 2 * * *",
                ["Harness:Workers:release-shop:Needs"] = "Integration",
                ["Harness:Workers:release-shop:When:Schedule:Start"] = "0 9 * * *",
                ["Harness:Workers:release-shop:When:Schedule:End"] = "",
                ["Harness:Workers:release-shop:When:Schedule:TimeZone"] = "America/Argentina/Buenos_Aires",
            }).Build()
            .GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        foreach (var w in options.Workers.Values.Where(w => !w.Enabled)) w.Enabled = true;
        var workers = Workers.Worker.Compile(options).Where(w => w.Options.Product == "Shop").ToList();
        var now = new DateTimeOffset(2026, 12, 26, 20, 0, 0, TimeSpan.Zero);
        var fired = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        StatusMark Said(bool ok, DateTimeOffset at)
        {
            return new("abcdef1234567890", Markers.SuiteContext("integration"), ok, at);
        }
        var none = new Dictionary<string, IReadOnlyList<StatusMark>>();

        var (dueRed, red) = HarnessLoop.DueReleases(workers, [Said(false, fired.AddHours(1))], none, now);
        var (_, silent) = HarnessLoop.DueReleases(workers, [], none, now);
        var (_, old) = HarnessLoop.DueReleases(workers, [Said(true, fired.AddHours(-20))], none, now);
        var (due, met) = HarnessLoop.DueReleases(workers, [Said(true, fired.AddHours(1))], none, now);

        Assert.Empty(dueRed);
        Assert.Equal(["Shop's day's cut waits for its Integration check: red at abcdef12"], red);
        Assert.Equal(["Shop's day's cut waits for its Integration check: no verdict since the firing at 09:00"], silent);
        Assert.Equal(silent, old);
        Assert.Equal(["release-shop.yml"], due);
        Assert.Empty(met);
    }

    static async Task<List<ReleaseCandidate>> RedFixes(string labels)
    {
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = Fixture.Repo }] };
        options.Workers["release-shop"] = new WorkerOptions { Type = "Release", Enabled = true, Product = "Shop", Workflow = "release-shop.yml" };
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["MergeOf"] = _ => Task.FromResult<Merge?>(new Merge("fixsha", DateTimeOffset.UtcNow.AddHours(-1))),
            ["RunsSince"] = _ => Task.FromResult(0),
            ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
            ["Login"] = _ => Task.FromResult("harness"),
        });
        var reader = new SnapshotReader(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), null!, options);
        var issues = new Fixture().Story(1, "Merged", labels, title: ShopRed).Build().Issues.ToList();
        return (await reader.ReadRedFixes(issues, Flight.Empty, [], CancellationToken.None)).Candidates;
    }

    // AC5: a red fix's cut that could not publish waits for a hand; lifted, it is a candidate again.
    [Fact]
    public async Task ARedFixsCutOnHandIsNoCandidateUntilAHandLiftsIt()
    {
        Assert.Empty(await RedFixes("hand"));
        Assert.Equal(1, Assert.Single(await RedFixes("")).Story);
    }

    // K4: the product's day's cut goes on by its schedule while its red wears `hand`.
    [Fact]
    public void TheDaysCutGoesOnWhileItsRedWearsHand()
    {
        var plan = SampleWorkers.Plan(new Fixture().Story(1, "Merged", "hand", title: ShopRed).Due("release-shop.yml").Build());

        Assert.Contains(plan.Items, i => i is { Kind: WorkKind.Release, Story: null, Product: "shop" });
    }
}
