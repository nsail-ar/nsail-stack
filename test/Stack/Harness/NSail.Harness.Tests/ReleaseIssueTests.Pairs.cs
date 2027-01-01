// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.GitHub;
using NSail.Harness.Planning;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// A version's milestone and its release issue, kept in step: the issue filed once for a milestone that
// has none, the milestone closed with its issue, and the pair a person must fix said and left alone.
public partial class ReleaseIssueTests
{
    // The fleet's named locks, shared by every harness that takes one.
    sealed class PairLocks : IStoryLock
    {
        readonly Dictionary<string, LockHolder> _named = [];

        // The stories' locks a job of the fleet holds.
        public Dictionary<int, LockHolder> Stories { get; } = [];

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
            return Task.FromResult<IReadOnlyDictionary<int, LockHolder>>(Stories);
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

    // A reader of this board's stamps, as a harness that signs as the board's actor.
    internal static SnapshotReader Stamps(MemoryBoard board)
    {
        var options = Scheduleless(label: true, check: true);
        var repos = new RepositorySet([(Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>> { ["get_Name"] = _ => "acme/app", ["Login"] = _ => Task.FromResult(board.Actor) }), options.Repositories[0])]);
        return new SnapshotReader(board, repos, null!, options);
    }

    // Whether a pass of this reader closes the published release: its stamps are read at one instant and
    // the issues at a later one, and `between` is what happens on the board from one to the other.
    internal static async Task<bool> Closes(SnapshotReader reader, MemoryBoard board, int release, Action? between = null)
    {
        await reader.ReadStamps();
        between?.Invoke();
        var issues = await board.Stories();
        var stamped = reader.StampedBefore(await reader.ReadStamped(issues, new HashSet<int> { release }));
        var snapshot = new BoardSnapshot(issues, [], Flight.Empty, [], null, null, new Dictionary<(int, string), TimeSpan>(), DateTimeOffset.UtcNow, Fixture.Repo)
        {
            Milestones = await board.Milestones(),
            PublishedReleases = new HashSet<int> { release },
            StampedReleases = stamped,
            StampedTags = reader.StampedAs(stamped),
            StampedMilestones = reader.StampedIn(stamped),
        };
        return WorkerPlanner.Make(snapshot, ClosingEpics, Asking).Chores.Any(c => c.Story == release && c.Kind == ChoreKind.Close);
    }

    // Whether the pass after the one that found the release published closes it.
    internal static async Task<bool> Closes(MemoryBoard board, int release)
    {
        var reader = Stamps(board);
        await Closes(reader, board, release);
        return await Closes(reader, board, release);
    }

    // The walk stamps between a pass's read of the issues and its read of the stamps: the story it gave the
    // milestone to is not in that list, and the release is not closed against it.
    [Fact]
    public async Task AStampSaidAfterTheIssuesWereReadClosesNothingUntilTheNextPass()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13).Number;
        board.Add(7, "Shop 1.3", stage: Stages.Qa, labels: ["release", "area:shop"]).Milestone = plan;
        board.Add(41, "shipped, to be walked", stage: Stages.Qa, labels: ["area:shop"]);
        var reader = Stamps(board);
        void Walk()
        {
            board.Cards[41].Milestone = plan;
            board.Cards[7].Comments.Add(new(DateTimeOffset.UtcNow, $"The walk is done.\n{Markers.ReleaseStamped}", board.Actor));
        }

        await reader.ReadStamps();
        var issues = await board.Stories();
        Walk();
        var stamped = await reader.ReadStamped(issues, new HashSet<int> { 7 });
        var early = reader.StampedBefore(stamped);
        var next = await Closes(reader, board, 7);
        board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        var walked = await Closes(reader, board, 7);

        Assert.Equal([7], stamped);
        Assert.Empty(early);
        Assert.False(next);
        Assert.True(walked);
    }

    // The same, the walk falling between the two reads of one pass: the stamp is not there yet.
    [Fact]
    public async Task AWalkBetweenAPasssReadOfTheStampsAndOfTheIssuesIsJudgedByTheNextPass()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13).Number;
        board.Add(7, "Shop 1.3", stage: Stages.Qa, labels: ["release", "area:shop"]).Milestone = plan;
        var reader = Stamps(board);
        await Closes(reader, board, 7);

        var during = await Closes(reader, board, 7, () => board.Cards[7].Comments.Add(new(DateTimeOffset.UtcNow, $"The walk is done.\n{Markers.ReleaseStamped}", board.Actor)));
        var next = await Closes(reader, board, 7);

        Assert.False(during);
        Assert.True(next);
    }

    static LockHolder Box(string machine)
    {
        return new(machine, "milestones", "Milestones", DateTimeOffset.UtcNow, machine);
    }

    // The board as a pass reads it; `tags`: the releases published.
    static async Task<BoardSnapshot> Read(MemoryBoard board, params string[] tags)
    {
        return new BoardSnapshot(await board.Stories(), [], Flight.Empty, [], null, null, new Dictionary<(int, string), TimeSpan>(), DateTimeOffset.UtcNow, Fixture.Repo)
        {
            Milestones = await board.Milestones(),
            Published = [.. tags.Select(t => new Release(t, DateTimeOffset.UtcNow.AddDays(-1)))],
        };
    }

    // The open version milestones a pass finds with no release issue.
    static async Task<IReadOnlyList<(Milestone Milestone, string Product, bool Published)>> Unfiled(MemoryBoard board, PlannerOptions? options = null, params string[] tags)
    {
        var snapshot = await Read(board, tags);
        return WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, options ?? Asking).Unfiled();
    }

    static Task Keep(MemoryBoard board, IStoryLock locks, string machine, IReadOnlyList<(Milestone Milestone, string Product, bool Published)> unfiled, ISet<int>? settled = null, IReadOnlyList<Milestone>? closed = null,
        IReadOnlyList<int>? columnless = null, IReadOnlyList<(int Release, string Label)>? unlabelled = null)
    {
        return ReleasePairs.Keep(board, locks, Box(machine), unfiled, closed ?? [], "release", settled ?? new HashSet<int>(), NullLogger.Instance, CancellationToken.None,
            columnless, unlabelled, (release, ct) => ReleaseIssues.SaysPublished(board, release, new Markers("review"), board.Actor, ct));
    }

    // A release pressed with its milestone, which a person then took off it: the press recorded it, so the milestone
    // has its issue and is none still being filled.
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task AMilestoneAnOpenReleaseIssueRecordedAtItsCutHasItsIssue(bool pressed, int owed)
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var release = board.Add(7, "Shop 1.3", stage: Stages.InProgress, labels: ["release", "area:shop"]);
        if (pressed) release.Comments.Add(new(DateTimeOffset.UtcNow, $"Pressed.\n{Markers.ReleaseDispatched("abcdef0", "1.3.0", "shop/v1.0.0")}\n{Markers.ReleaseMilestone(plan.Number)}", "harness"));
        var options = Scheduleless(label: true, check: true);
        var repos = new RepositorySet([(Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>> { ["get_Name"] = _ => "acme/app", ["Login"] = _ => Task.FromResult("harness") }), options.Repositories[0])]);
        var reader = new SnapshotReader(board, repos, null!, options);
        var issues = await board.Stories();
        await reader.ReadDispatched(issues, []);

        var snapshot = await Read(board) with { RecordedMilestones = reader.Recorded(issues) };

        Assert.Equal(owed, WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Unfiled().Count);
    }

    // The milestones are listed before the releases are: a stamp opened after its tag published is read
    // against releases that name the tag.
    [Fact]
    public async Task APassListsTheMilestonesBeforeItReadsTheReleases()
    {
        var board = new MemoryBoard();
        board.Plan(M13);
        var listed = -1;

        await Passes(board, "shop/v91.0.0", () => listed = board.MilestonesAsked).Read(Flight.Empty);

        Assert.Equal(1, listed);
    }

    // The release issues of a version's milestone a pass finds in no column.
    static async Task<IReadOnlyList<int>> Columnless(MemoryBoard board)
    {
        var snapshot = await Read(board);
        return WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Columnless();
    }

    // A release issue created in no column is sent: the pass puts it in Analyze, a version's or a preview's,
    // unless a person placed it meanwhile — Backlog is how a person parks one. One whose milestone reads as
    // no version is left where it stands. `dash`: the board answers "no column" as the code host's does.
    [Theory]
    [InlineData(false, Stages.Analyze, false)]
    [InlineData(true, Stages.Backlog, false)]
    [InlineData(false, Stages.Analyze, true)]
    public async Task AReleaseIssueCreatedInNoColumnIsPutInAnalyze(bool parked, string stage, bool dash)
    {
        var none = dash ? GitHubBoard.StageIn(JsonDocument.Parse("""{"projectItems":null}""").RootElement, 1) : "";
        var board = new MemoryBoard();
        var created = board.Add(7, "Shop 1.3", stage: none, labels: ["release", "area:shop"]);
        created.Milestone = board.Plan(M13).Number;
        var preview = board.Add(8, "a preview of Shop", stage: none, labels: ["release", "area:shop"]);
        board.Add(9, "a release of a sprint", stage: none, labels: ["release", "area:shop"]).Milestone = board.Plan("Sprint 12").Number;
        board.Add(10, "a story in no column", stage: none, labels: ["area:shop"]);

        var columnless = await Columnless(board);
        if (parked) created.Stage = Stages.Backlog;
        await Keep(board, new PairLocks(), "box1", await Unfiled(board), columnless: columnless);

        Assert.Equal([7, 8], columnless);
        Assert.Equal(stage, created.Stage);
        Assert.Equal(Stages.Analyze, preview.Stage);
        Assert.Equal(none, board.Cards[9].Stage);
        Assert.Equal(none, board.Cards[10].Stage);
        Assert.Equal(4, board.Cards.Count);
    }

    static async Task<IReadOnlyList<(int Release, int Story)>> Unstarted(MemoryBoard board, params string[] tags)
    {
        var snapshot = await Read(board, tags);
        return WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Unstarted();
    }

    // A fix sent by its release issue takes its stories along: the ones that stand in Backlog go to Analyze, but
    // what something holds, a red, an epic and what another milestone places.
    [Fact]
    public async Task ASentFixPutsItsStoriesInAnalyze()
    {
        var board = new MemoryBoard();
        var fix = board.Plan("shop/v1.3.1").Number;
        board.Add(7, "Shop 1.3.1", stage: Stages.Ready, labels: ["release", "area:shop"]).Milestone = fix;
        void Story(int n, string stage = Stages.Backlog, params string[] labels)
        {
            board.Add(n, $"story {n}", stage: stage, labels: ["area:shop", .. labels]).Milestone = fix;
        }
        Story(20);
        Story(21, Stages.Ready);
        Story(22, Stages.Backlog, Labels.Hand);
        Story(23, Stages.Backlog, Labels.Stalled);
        Story(24);
        board.Cards[24].Blockers.Add(21);
        board.Cards[24].OpenBlockers.Add(21);
        Story(25);
        board.Cards[25].Children.Add(26);
        board.Add(26, "a part, placed by its epic", stage: Stages.Backlog, labels: ["area:shop"]);
        board.Add(27, "of no milestone", stage: Stages.Backlog, labels: ["area:shop"]);
        Story(28);

        var unstarted = await Unstarted(board, "shop/v1.3.0");
        // A person holds one between the read and the write.
        board.Cards[28].Labels.Add(Labels.Hand);
        await ReleasePairs.Start(board, unstarted, NullLogger.Instance, CancellationToken.None);

        Assert.Equal([(7, 20), (7, 26), (7, 28)], unstarted);
        Assert.Equal([20, 26], board.Cards.Where(c => c.Value.Stage == Stages.Analyze).Select(c => c.Key).Order());
    }

    // Nothing is sent by a version that opens a line, a fix nobody created the release issue of, one a person parked or
    // stopped, or one whose version is out. One that waits for a blocker still has its stories built.
    [Theory]
    [InlineData("shop/v1.3.1", Stages.Analyze, null, "shop/v1.3.0", true)]
    [InlineData("shop/v1.3.1", Stages.Ready, Labels.Blocked, "shop/v1.3.0", true)]
    [InlineData("shop/v1.4", Stages.Ready, null, "shop/v1.3.0", false)]
    [InlineData("shop/v1.3.1", null, null, "shop/v1.3.0", false)]
    [InlineData("shop/v1.3.1", Stages.Backlog, null, "shop/v1.3.0", false)]
    [InlineData("shop/v1.3.1", Stages.Ready, Labels.Hand, "shop/v1.3.0", false)]
    [InlineData("shop/v1.3.1", Stages.Ready, null, "shop/v1.3.1", false)]
    public async Task OnlyASentFixStartsItsStories(string milestone, string? stage, string? hold, string newest, bool starts)
    {
        var board = new MemoryBoard();
        var plan = board.Plan(milestone).Number;
        if (stage is not null) board.Add(7, "Shop, the next one", stage: stage, labels: hold is null ? ["release", "area:shop"] : ["release", "area:shop", hold]).Milestone = plan;
        board.Add(20, "a story", stage: Stages.Backlog, labels: ["area:shop"]).Milestone = plan;

        Assert.Equal(starts, (await Unstarted(board, newest)).Count == 1);
    }

    // The keeper that puts whatever stands in no column in Backlog, as the host's configuration has it, takes
    // no release issue: the pass's own step is the only one that places it, in Analyze.
    [Fact]
    public async Task TheKeeperOfWhatStandsInNoColumnTakesNoReleaseIssue()
    {
        var keeper = Assert.Single(SampleWorkers.Workers, w => w.Name == "no-column");
        var f = new Fixture().Story(7, "-", Release, title: "Shop 1.3").Wears(7, M13).Story(8, "-", Release, title: "a preview").Story(10, "-", "area:shop");

        var plan = Plan(f);

        Assert.Equal(("none", "Backlog"), (keeper.Filter.Status, Assert.Single(keeper.On["Executed"]).MoveTo));
        Assert.Equal([10], plan.Chores.Where(c => c.Kind == ChoreKind.MoveStage).Select(c => c.Story));
        Assert.DoesNotContain(plan.Chores, c => c.Story is 7 or 8);
    }

    // Creating a release issue takes the release label and the milestone: the product's label is the pass's
    // to add, from the milestone's title. One that wears another product's label is a person's to fix, and
    // one that wears no milestone names no product.
    [Fact]
    public async Task AReleaseIssueThatWearsNoProductsLabelIsGivenItsMilestones()
    {
        var board = new MemoryBoard();
        var m13 = board.Plan(M13).Number;
        board.Add(7, "Shop 1.3", stage: "", labels: ["release"]).Milestone = m13;
        board.Add(8, "Clinic's label on Shop's milestone", labels: ["release", "area:clinic"]).Milestone = board.Plan("shop/v1.4").Number;
        board.Add(9, "no milestone, no product", labels: ["release"]);
        board.Add(10, "a sprint's", labels: ["release"]).Milestone = board.Plan("Sprint 12").Number;
        var snapshot = await Read(board);
        var read = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking);

        var unlabelled = read.Unlabelled();
        await Keep(board, new PairLocks(), "box1", read.Unfiled(), columnless: read.Columnless(), unlabelled: unlabelled);
        var after = await Read(board);
        var plan = SampleWorkers.Plan(after, Asking);

        Assert.Equal([(7, "area:shop")], unlabelled);
        Assert.Equal(["area:shop", "release"], board.Cards[7].Labels.Order());
        Assert.Equal(Stages.Analyze, board.Cards[7].Stage);
        Assert.Equal(["area:clinic", "release"], board.Cards[8].Labels.Order());
        Assert.Equal(["release"], board.Cards[9].Labels);
        Assert.Equal(["release"], board.Cards[10].Labels);
        Assert.Empty(WorkerPlanner.Released(after, after.Issues, SampleWorkers.Workers, Asking).Unlabelled());
        Assert.Contains("analyze #7 (analyze)", plan.Items.Select(i => i.ToString()));
        Assert.Contains("release #8 (Clinic's label on Shop's milestone): its milestone `shop/v1.4` is Shop's, and the issue wears Clinic's label — no release job takes it until a person fixes it", plan.Notes);
    }

    // A title with no product's prefix is no version, the default product's neither: the sample's Shop is one.
    // An open version milestone that no release issue wears is still being filled: the harness files none
    // for it, closes nothing, and asks the board about it once.
    [Fact]
    public async Task AnOpenVersionMilestoneWithNoReleaseIssueGetsNoneFiled()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13, due: DateTimeOffset.UtcNow.AddDays(20));
        board.Plan("Sprint 12");
        board.Plan("books/v1.0");
        board.Plan("shop/v2.0-rc1");
        board.Plan("clinic/v0.9", open: false);
        board.Add(41, "a story of the version", labels: ["area:shop"]).Milestone = plan.Number;
        var settled = new HashSet<int>();
        var locks = new PairLocks();

        await Keep(board, locks, "box1", await Unfiled(board), settled);
        await Keep(board, locks, "box1", await Unfiled(board), settled);

        Assert.Equal([41], board.Cards.Keys);
        Assert.Equal([plan.Number], board.WearingAsked);
        Assert.Equal(5, board.Plans.Count);
        Assert.Equal(4, board.Plans.Values.Count(m => m.Open));
        Assert.Equal(plan.Number, Assert.Single(await Unfiled(board)).Milestone.Number);
        Assert.Empty(await locks.Named());
    }

    [Fact]
    public async Task AMilestoneTitledWithNoProductGetsNoReleaseIssue()
    {
        var board = new MemoryBoard();
        var draft = board.Plan("1.0").Number;
        board.Plan("v1.0");
        board.Plan("1.0.0");
        board.Add(41, "a story of the draft", labels: ["area:shop"]).Milestone = draft;
        board.Add(42, "another, of no product").Milestone = draft;
        Assert.Contains(SampleWorkers.Options.Products.Values, p => p.Default);

        var unfiled = await Unfiled(board);
        await Keep(board, new PairLocks(), "box1", unfiled);

        Assert.Empty(unfiled);
        Assert.Equal([41, 42], board.Cards.Keys.Order());
        Assert.Empty(board.WearingAsked);
    }

    // While another harness holds the milestone's lock it is that one's to keep.
    [Fact]
    public async Task AMilestoneAnotherMachineHoldsIsLeftToIt()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var locks = new PairLocks();
        await locks.TryAcquire($"milestone-{plan.Number}", Box("box1"));

        await Keep(board, locks, "box2", await Unfiled(board));

        Assert.Empty(board.Cards);
        Assert.Empty(board.WearingAsked);
    }

    // A hand closes a release issue. One that published closes its milestone with it. One that never did
    // gives its version back: the milestone stays open and is being filled again, asked about once, and the
    // release issue a person creates for it next is its one release — the closed one is no second issue.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAReleaseIssueThatPublishedClosesItsMilestone(bool published)
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var release = board.Add(7, "Shop 1.3", stage: published ? Stages.Qa : Stages.Ready, labels: ["release", "area:shop"]);
        release.Milestone = plan.Number;
        if (published) release.Comments.Add(new(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", board.Actor));
        board.Add(41, "of the version", stage: Stages.Merged).Milestone = plan.Number;
        var open = await Unfiled(board);
        release.ClosedAt = DateTimeOffset.UtcNow;
        var settled = new HashSet<int>();

        await Keep(board, new PairLocks(), "box1", await Unfiled(board), settled);
        await Keep(board, new PairLocks(), "box1", await Unfiled(board), settled);

        Assert.Empty(open);
        Assert.Equal(!published, board.Plans[plan.Number].Open);
        Assert.Equal([7, 41], board.Cards.Keys.Order());
        Assert.Equal([plan.Number], board.WearingAsked);
        if (published) return;

        var again = board.Add(9, "Shop 1.3, sent again", labels: ["release", "area:shop"]);
        again.Milestone = plan.Number;
        var sent = await Read(board);
        var read = WorkerPlanner.Released(sent, sent.Issues, SampleWorkers.Workers, Asking);
        await Keep(board, new PairLocks(), "box1", read.Unfiled(), settled);
        again.ClosedAt = DateTimeOffset.UtcNow;
        again.Comments.Add(new(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", board.Actor));
        await Keep(board, new PairLocks(), "box1", await Unfiled(board), settled);

        Assert.Empty(read.Unfiled());
        Assert.Null(read.Mispaired(sent.Issues.Single(i => i.Number == 9)));
        Assert.False(board.Plans[plan.Number].Open);
        Assert.Equal([plan.Number, plan.Number], board.WearingAsked);
    }

    // The board refuses the close of a milestone whose release published: the milestone is not settled by
    // the call that failed, and the next pass closes it.
    [Fact]
    public async Task AMilestoneWhoseCloseTheBoardRefusedIsClosedByTheNextPass()
    {
        var board = new MemoryBoard { RefusedCloses = 1 };
        var plan = board.Plan(M13);
        var release = board.Add(7, "Shop 1.3", stage: Stages.Qa, closedAt: DateTimeOffset.UtcNow, labels: ["release", "area:shop"]);
        release.Milestone = plan.Number;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", board.Actor));
        board.Add(41, "of the version", stage: Stages.Merged).Milestone = plan.Number;
        var settled = new HashSet<int>();

        await Keep(board, new PairLocks(), "box1", await Unfiled(board), settled);
        var refused = board.Plans[plan.Number].Open;
        await Keep(board, new PairLocks(), "box1", await Unfiled(board), settled);

        Assert.True(refused);
        Assert.False(board.Plans[plan.Number].Open);
    }

    // The pass whose keeper closes a walked release closes its milestone with it, and leaves the milestone
    // open where the issue's close did not land.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePassThatClosesAWalkedReleaseClosesItsMilestoneWithIt(bool landed)
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var release = board.Add(7, "Release shop/v1.3", stage: Stages.Qa, labels: ["release", "area:shop"]);
        release.Milestone = plan.Number;
        board.Add(8, "an epic done", stage: Stages.Qa).Milestone = board.Plan("Sprint 12").Number;
        var snapshot = await Read(board) with { PublishedReleases = new HashSet<int> { 7 }, StampedReleases = new HashSet<int> { 7 } };

        var chores = WorkerPlanner.Make(snapshot, ClosingEpics, Asking).Chores;
        var closed = WorkerPlanner.Released(snapshot, snapshot.Issues, ClosingEpics, Asking).MilestonesOf(chores.Where(c => c.Kind == ChoreKind.Close).Select(c => c.Story).Append(8));
        if (landed) release.ClosedAt = DateTimeOffset.UtcNow;
        await Keep(board, new PairLocks(), "box1", [], closed: closed);

        Assert.Equal([plan.Number], closed.Select(m => m.Number));
        Assert.Equal(!landed, board.Plans[plan.Number].Open);
        Assert.Equal([7, 8], board.Cards.Keys.Order());
    }

    // A release closes with the milestone its walk stamped, though a person took it off the issue since:
    // no open issue wears it, and the pass that closes the issue closes it.
    [Fact]
    public async Task TheMilestoneAReleasesWalkStampedClosesWithItThoughTheIssueNoLongerWearsIt()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var release = board.Add(7, "Release shop/v1.3", stage: Stages.Qa, labels: ["release", "area:shop"]);
        var story = board.Add(41, "shipped, to be walked", stage: Stages.Qa, labels: ["area:shop"]);
        story.Milestone = plan.Number;
        async Task<BoardSnapshot> Stamped()
        {
            return await Read(board) with { PublishedReleases = new HashSet<int> { 7 }, StampedReleases = new HashSet<int> { 7 }, StampedMilestones = new Dictionary<int, int> { [7] = plan.Number } };
        }

        var waiting = WorkerPlanner.Make(await Stamped(), ClosingEpics, Asking).Chores;
        story.ClosedAt = DateTimeOffset.UtcNow;
        var snapshot = await Stamped();
        var chores = WorkerPlanner.Make(snapshot, ClosingEpics, Asking).Chores;
        var closed = WorkerPlanner.Released(snapshot, snapshot.Issues, ClosingEpics, Asking).MilestonesOf(chores.Where(c => c.Kind == ChoreKind.Close).Select(c => c.Story));
        release.ClosedAt = DateTimeOffset.UtcNow;
        await Keep(board, new PairLocks(), "box1", [], closed: closed);

        Assert.DoesNotContain(waiting, c => c.Story == 7 && c.Kind == ChoreKind.Close);
        Assert.Contains(chores, c => c.Story == 7 && c.Kind == ChoreKind.Close);
        Assert.Equal([plan.Number], closed.Select(m => m.Number));
        Assert.False(board.Plans[plan.Number].Open);
    }

    // The walk's word names the tag it walked: the tag is walked by that word, whatever the issue wears since.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATagIsWalkedByTheWordOfTheReleaseThatNamesItWhateverTheIssueWearsSince(bool stamped)
    {
        var board = new MemoryBoard();
        board.Plan("shop/v81.0");
        var release = board.Add(7, "Shop, the next one", stage: Stages.Qa, labels: ["release", "area:shop"]);
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}\n{Markers.ReleaseTag("shop/v81.0.0")}\n{Markers.ReleaseMilestone(1)}", board.Actor));
        if (stamped) release.Comments.Add(new(DateTimeOffset.UtcNow, $"The walk is done.\n{Markers.ReleaseStamped}\n{Markers.ReleaseTag("shop/v81.0.0")}\n{Markers.ReleaseMilestone(1)}", board.Actor));
        var reader = Passes(board, "shop/v81.0.0");

        await reader.Read(Flight.Empty);
        var read = await reader.Read(Flight.Empty);

        Assert.Equal(!stamped, read.Unshipped.ContainsKey("shop"));
        Assert.Equal(stamped ? [1] : [], read.StampedMilestones.Values);
    }

    // The stamp of a cut already made may be left open: its version is published, so it is owed no issue,
    // and it is asked about once.
    [Fact]
    public async Task AnOpenMilestoneOfAPublishedVersionGetsNoReleaseIssue()
    {
        var board = new MemoryBoard();
        var stamp = board.Plan("shop/v0.15.2");
        var newest = board.Plan("shop/v1.5.0");
        board.Add(41, "shipped long ago", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow).Milestone = stamp.Number;
        var settled = new HashSet<int>();
        var locks = new PairLocks();

        var unfiled = await Unfiled(board, null, "shop/v1.5.0", "shop/v1.4.0", "clinic/v0.1.0");
        await Keep(board, locks, "box1", unfiled, settled);
        await Keep(board, locks, "box1", unfiled, settled);

        Assert.Equal([(stamp.Number, true), (newest.Number, true)], unfiled.Select(u => (u.Milestone.Number, u.Published)));
        Assert.Equal([41], board.Cards.Keys);
        Assert.True(board.Plans[stamp.Number].Open);
        Assert.Equal([stamp.Number, newest.Number], board.WearingAsked);
    }

    // An older harness of the fleet files a release issue in Backlog for a milestone a person sent one
    // for: the pair is refused as two issues of one milestone are, and the refusal of each names the one
    // in Backlog as the one to close.
    [Fact]
    public void OfTwoReleaseIssuesOfAMilestoneTheOneInBacklogIsNamedAsTheOneToClose()
    {
        var plan = Plan(new Fixture().Story(41, "Merged").Wears(41, M13).Story(7, "Ready", Release, title: "Shop 1.3").Wears(7, M13).Story(8, "Backlog", Release, title: "Release shop/v1.3").Wears(8, M13));

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Contains("release #7 (Shop 1.3): #8 is a release of the milestone `shop/v1.3` too, and a milestone has one release issue: #8 stands in Backlog, and is the one to close if it is a spare — no release job takes it until a person fixes it", plan.Notes);
        Assert.Contains("release #8 (Release shop/v1.3): #7 is a release of the milestone `shop/v1.3` too, and a milestone has one release issue: #8 stands in Backlog, and is the one to close if it is a spare — no release job takes it until a person fixes it", plan.Notes);
    }

    // A pair no release job can cut is a person's to fix: said in the plan, cut by nobody, and the keeper
    // neither files for the milestone nor closes it. The pass says it once on the armed issue, with `hand`:
    // not again on a later pass, nor when the label is lifted with the pair as it was.
    [Theory]
    [InlineData("twins", "release #7 (Shop 1.3): #8 is a release of the milestone `shop/v1.3` too, and a milestone has one release issue — no release job takes it until a person fixes it")]
    [InlineData("twins", "release #8 (Shop 1.3 again): #7 is a release of the milestone `shop/v1.3` too, and a milestone has one release issue — no release job takes it until a person fixes it")]
    [InlineData("other", "release #7 (Shop 1.3): its milestone `clinic/v2.0` is Clinic's, and the issue wears Shop's label — no release job takes it until a person fixes it")]
    [InlineData("unread", "release #7 (Shop 1.3): its milestone `Sprint 12` reads as no version of Shop (`shop/v1.3`, `shop/v1.3.0`) — no release job takes it until a person fixes it")]
    public async Task AReleaseIssueAndAMilestoneThatAreNoPairAreSaidAndPlannedByNoPass(string pair, string note)
    {
        var title = pair switch { "other" => "clinic/v2.0", "unread" => "Sprint 12", _ => M13 };
        var fixture = new Fixture().Story(41, "Merged").Wears(41, title).Story(7, "Ready", Release, title: "Shop 1.3").Wears(7, title);
        if (pair == "twins") fixture.Story(8, "Ready", Release, title: "Shop 1.3 again").Wears(8, title);
        var board = new MemoryBoard();
        board.Plan(title);
        board.Add(7, "Shop 1.3", labels: ["release", "area:shop"]).Milestone = 1;
        if (pair == "twins") board.Add(8, "Shop 1.3 again", labels: ["release", "area:shop"]).Milestone = 1;

        var plan = Plan(fixture);
        await Keep(board, new PairLocks(), "box1", await Unfiled(board));

        Assert.DoesNotContain(plan.Items, i => i.Kind == WorkKind.Release);
        Assert.Contains(note, plan.Notes);
        Assert.Equal(pair == "twins" ? [7, 8] : [7], board.Cards.Keys.Order());
        Assert.True(board.Plans[1].Open);
        Assert.Empty(board.WearingAsked);
        Assert.All(board.Cards.Values, c => Assert.Empty(c.Comments));

        var locks = new PairLocks();
        var first = await Refuse(board, locks);
        var second = await Refuse(board, locks);
        foreach (var card in board.Cards.Values) card.Labels.Remove(Labels.Hand);
        var lifted = await Refuse(board, locks);

        Assert.Equal(pair == "twins" ? [7, 8] : [7], first);
        Assert.Empty(second);
        Assert.Equal(first, lifted);
        Assert.Empty(await locks.Named());
        foreach (var n in first)
        {
            var why = pair == "twins"
                ? $"#{(n == 7 ? 8 : 7)} is a release of the milestone `shop/v1.3` too, and a milestone has one release issue"
                : note[(note.IndexOf("): ", StringComparison.Ordinal) + 3)..note.IndexOf(" — no release job", StringComparison.Ordinal)];
            Assert.StartsWith($"This release is not cut: {why}.", Assert.Single(board.Cards[n].Comments).Body);
            Assert.Contains(Labels.Hand, board.Cards[n].Labels);
        }
    }

    // A story back from QA still wears the milestone of the version that shipped it: that version's release
    // issue says so once, however many passes and machines read it, and says nothing of a story still walked.
    [Fact]
    public async Task AStoryWorkedAgainInAPublishedReleasesMilestoneIsSaidOnceOnThatRelease()
    {
        var board = new MemoryBoard();
        var worn = board.Plan(M13).Number;
        var release = board.Add(7, "Shop 1.3", stage: Stages.Qa, labels: ["release", "area:shop"]);
        release.Milestone = worn;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", board.Actor));
        board.Add(3, "a story", stage: Stages.Ready, labels: ["area:shop"]).Milestone = worn;
        board.Add(4, "a story still walked", stage: Stages.Qa, labels: ["area:shop"]).Milestone = worn;
        var locks = new PairLocks();

        for (var pass = 0; pass < 2; pass++)
        {
            var snapshot = await Read(board) with { PublishedReleases = new HashSet<int> { 7 } };
            var words = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Words(new HarnessTexts());
            await ReleasePairs.Tell(board, locks, Box("box1"), new Markers("review"), _ => Task.FromResult(board.Actor), words, new HarnessTexts(), new HashSet<string>(), NullLogger.Instance, CancellationToken.None);
        }

        var said = Assert.Single(release.Comments, c => c.Body.Contains("harness:release-returned", StringComparison.Ordinal));
        Assert.StartsWith("#3 is being worked on and wears the milestone of this version, which is published — QA sent it back, or it was put there since", said.Body);
        Assert.Contains(Markers.ReleaseReturned(3), said.Body);
    }

    // The work of a story whose carry is owed, or whose carry a job is landing, is in the version that published: nobody
    // is told to move it to a new patch.
    [Theory]
    [InlineData("owes", false)]
    [InlineData("landing", false)]
    [InlineData("again", true)]
    public void AStoryWhoseCarryIsStillOwedIsNotSaidAsWorkedAgain(string state, bool said)
    {
        var fixture = new Fixture().Story(7, Stages.Qa, Release).Wears(7, "shop/v1.3.1").Story(3, Stages.Review, "area:shop").Wears(3, "shop/v1.3.1").ReleasePublished(7).Tagged("shop/v1.3.1");
        if (state == "owes") fixture.WholeOnLine(3, "release/shop/1.3");
        if (state == "landing") fixture.HeldBy(3, "box2", at: DateTimeOffset.UtcNow.AddMinutes(-5));
        var snapshot = fixture.Build();

        var words = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Words(new HarnessTexts());

        Assert.Equal(said, words.Any(w => w.Marker == Markers.ReleaseReturned(3)));
    }

    // A fix was walked while its story still owed main the carry; the carry landed since. The pass puts the story in
    // Released where the fix's tag holds its merge, once, and leaves every other where it is.
    [Theory]
    [InlineData("landed", Stages.Released)]
    [InlineData("unstamped", Stages.Merged)]
    [InlineData("opens", Stages.Merged)]
    [InlineData("again", Stages.Merged)]
    [InlineData("moved", Stages.Ready)]
    public async Task AStoryWhoseCarryLandsAfterItsFixWasWalkedIsReleased(string state, string stage)
    {
        var version = state == "opens" ? "shop/v1.3.0" : "shop/v1.3.1";
        var board = new MemoryBoard();
        var worn = board.Plan(version).Number;
        board.Add(7, "the fix", stage: Stages.Qa, labels: ["release", "area:shop"]).Milestone = worn;
        board.Add(3, "a story", stage: Stages.Merged, labels: ["area:shop"]).Milestone = worn;
        var fixture = new Fixture().Story(7, Stages.Qa, Release).Wears(7, version).Story(3, Stages.Merged, "area:shop").Wears(3, version).ReleasePublished(7).Tagged(version);
        if (state != "unstamped") fixture.Stamped(7, version);
        var snapshot = fixture.Build();
        if (state == "moved") board.Cards[3].Stage = Stages.Ready;
        var asks = 0;
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_DefaultBranch"] = _ => "main",
            ["PrsOf"] = _ => Task.FromResult<IReadOnlyList<PrRef>>([new PrRef(14, "t", "story/app-3", at, "acme/app", "online", "release/shop/1.3"), new PrRef(15, "t", "story/app-3-carry", at.AddHours(1), "acme/app", "carry", "main")]),
            ["Holds"] = a => { asks++; return Task.FromResult(state != "again" && (string)a[0]! == version && (string)a[1]! == "online"); },
        });
        var repos = new RepositorySet([(repo, new RepositoryOptions { Name = "acme/app" })]);
        repos.Lines();
        var carried = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Carried();
        var asked = new HashSet<string>();

        for (var pass = 0; pass < 2; pass++)
        {
            await ReleasePairs.Release(board, repos, new StoryNames("app", ["story"]), carried, snapshot.Issues, asked, NullLogger.Instance, CancellationToken.None);
        }

        Assert.Equal(state is "landed" or "again" or "moved", carried.Count == 1);
        Assert.Equal(stage, board.Cards[3].Stage);
        Assert.Equal(worn, board.Cards[3].Milestone);
        if (state == "again") Assert.Equal(1, asks);
    }

    // Two releases wait for the same story's carry: each is told, by the same word.
    [Fact]
    public async Task AWordOwedToTwoReleasesForTheSameStoryIsSaidOnEach()
    {
        var board = new MemoryBoard();
        var first = board.Add(7, "Shop 1.4", stage: Stages.Ready, labels: ["release", "area:shop"]);
        var second = board.Add(8, "Shop 2.0", stage: Stages.Ready, labels: ["release", "area:shop"]);
        var told = new HashSet<string>();
        IReadOnlyList<(int, string, string)> words = [(7, Markers.ReleaseLacks(3), "It waits for #3."), (8, Markers.ReleaseLacks(3), "It waits for #3.")];

        for (var pass = 0; pass < 2; pass++)
        {
            await ReleasePairs.Tell(board, new PairLocks(), Box("box1"), new Markers("review"), _ => Task.FromResult(board.Actor), words, new HarnessTexts(), told, NullLogger.Instance, CancellationToken.None);
        }

        Assert.Single(first.Comments, c => c.Body.Contains(Markers.ReleaseLacks(3), StringComparison.Ordinal));
        Assert.Single(second.Comments, c => c.Body.Contains(Markers.ReleaseLacks(3), StringComparison.Ordinal));
    }

    // What a pass tells the armed release issues of no pair, and to which.
    static async Task<IReadOnlyList<int>> Refuse(MemoryBoard board, IStoryLock locks)
    {
        var snapshot = await Read(board);
        var refusals = WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Refusals();
        await ReleasePairs.Refuse(board, locks, Box("box1"), new Markers("review"), _ => Task.FromResult(board.Actor), refusals, new HarnessTexts(), NullLogger.Instance, CancellationToken.None);
        return [.. refusals.Select(r => r.Release)];
    }

    // A milestone titled as a version of a product a Release worker cuts and Harness:Products does not
    // name: said in the plan's notes, owed no issue, and nothing is asked of the board for it.
    [Fact]
    public async Task AVersionMilestoneOfAProductHarnessProductsDoesNotNameIsSaidAndOwedNoIssue()
    {
        var board = new MemoryBoard();
        board.Plan(M13);
        var unnamed = new PlannerOptions { ReleaseLabel = "release", Products = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase) };
        var locks = new PairLocks();

        var named = await Unfiled(board);
        var unfiled = await Unfiled(board, unnamed);
        var plan = SampleWorkers.Plan(await Read(board), unnamed);
        await Keep(board, locks, "box1", unfiled);

        Assert.Single(named);
        Assert.Empty(unfiled);
        Assert.Contains("milestone `shop/v1.3` reads as Shop 1.3.0, and Harness:Products names no label of Shop — a release issue of it would be no product's", plan.Notes);
        Assert.DoesNotContain(SampleWorkers.Plan(await Read(board), Asking).Notes, n => n.StartsWith("milestone ", StringComparison.Ordinal));
        Assert.Empty(board.Cards);
        Assert.Empty(board.WearingAsked);
    }

    // With no release label no milestone is read into anything: none is asked for, none is owed an issue,
    // and a story is built whatever it wears.
    [Fact]
    public async Task WithNoReleaseLabelNoMilestoneIsReadAndNoIssueIsFiled()
    {
        var board = new MemoryBoard();
        board.Plan(M13);
        board.Plan(M20);
        board.Add(81, "a story", labels: ["area:shop"]).Milestone = 2;
        var off = Scheduleless(label: false, check: true);

        var read = await new SnapshotReader(board, null!, null!, off).ReadMilestones();
        var asked = board.MilestonesAsked;
        var unfiled = await Unfiled(board, HarnessLoop.PlannerOptionsOf(off));
        var plan = SampleWorkers.Plan(new Fixture().Planned(M13).Story(81, "Ready").Wears(81, M20).Build());

        Assert.Empty(read);
        Assert.Equal(0, asked);
        Assert.Empty(unfiled);
        Assert.Null(HarnessLoop.PlannerOptionsOf(off).ReleaseLabel);
        Assert.Empty(HarnessLoop.PlannerOptionsOf(off).ReleasePrefixes);
        Assert.True(Built(plan, 81));
        Assert.DoesNotContain(board.Cards, c => c.Key != 81);
    }

    // The list of the open milestones serves a machine's passes for Board:MilestonesMinutes.
    [Theory]
    [InlineData(5, 1)]
    [InlineData(0, 3)]
    public async Task WithAReleaseLabelTheOpenMilestonesAreListedOnceAndServeTheNextPasses(int minutes, int asked)
    {
        var board = new MemoryBoard();
        board.Plan(M13);
        board.Plan("done", open: false);
        var on = Scheduleless(label: true, check: true);
        on.Board.MilestonesMinutes = minutes;
        var reader = new SnapshotReader(board, null!, null!, on);

        var read = await reader.ReadMilestones();
        await reader.ReadMilestones();
        await reader.ReadMilestones();

        Assert.Equal([M13], read.Select(m => m.Title));
        Assert.Equal(asked, board.MilestonesAsked);
        Assert.Equal(5, new BoardOptions().MilestonesMinutes);
        Assert.Equal("shop/", HarnessLoop.PlannerOptionsOf(on).ReleasePrefixes["Shop"]);
    }

    // A milestone this harness closed is still in the list it keeps for a few minutes: it is not asked about again.
    [Fact]
    public async Task AMilestoneClosedWithItsIssueIsNotAskedAboutAgainWhileTheListStillNamesIt()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var release = board.Add(7, "Release shop/v1.3", stage: Stages.Closed, labels: ["release", "area:shop"], closedAt: DateTimeOffset.UtcNow);
        release.Milestone = plan.Number;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", board.Actor));
        var stale = await Unfiled(board);
        var settled = new HashSet<int>();
        var locks = new PairLocks();

        await Keep(board, locks, "box1", stale, settled);
        await Keep(board, locks, "box1", stale, settled);

        Assert.Equal(plan.Number, Assert.Single(stale).Milestone.Number);
        Assert.False(board.Plans[plan.Number].Open);
        Assert.Equal([plan.Number], board.WearingAsked);
    }

    // A reader of everything a pass reads, over this board and a repository whose newest release is `tag`;
    // `listing` runs when the repository's releases are asked for.
    static SnapshotReader Passes(MemoryBoard board, string tag, Action? listing = null)
    {
        var options = Scheduleless(label: true, check: true);
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Branches"] = _ => Task.FromResult<IReadOnlyList<string>>([]),
            ["get_Name"] = _ => "acme/app",
            ["get_DefaultBranch"] = _ => "main",
            ["RunningWorkflows"] = _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()),
            ["Head"] = _ => Task.FromResult("1111111111111111111111111111111111111111"),
            ["OpenPrs"] = _ => Task.FromResult<IReadOnlyList<OpenPr>>([]),
            ["Login"] = _ => Task.FromResult(board.Actor),
            ["Releases"] = _ =>
            {
                listing?.Invoke();
                return Task.FromResult<IReadOnlyList<Release>>([new Release(tag, DateTimeOffset.UtcNow.AddHours(-1))]);
            },
            ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
            ["NewestTag"] = _ => Task.FromResult<string?>(null),
            ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
            ["Statuses"] = _ => Task.FromResult<IReadOnlyList<StatusMark>>([]),
        });
        var locks = Stub<IStoryLock>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Holders"] = _ => Task.FromResult<IReadOnlyDictionary<int, LockHolder>>(new Dictionary<int, LockHolder>()),
        });
        return new SnapshotReader(board, new RepositorySet([(repo, options.Repositories[0])]), locks, options);
    }

    // A repository where no issue is a release: the milestones are listed once for its passes, and the
    // short title of a tag still to walk is asked for once — a pass with nothing to walk asks for no version.
    [Fact]
    public async Task ARepositoryWithNoReleaseIssuePaysOneListOfMilestonesAndOneAskOfATagsShortTitle()
    {
        var board = new MemoryBoard();
        board.Add(41, "a story", labels: ["area:shop"]);
        var reader = Passes(board, "shop/v71.0.0");

        for (var pass = 0; pass < 3; pass++) Assert.Equal("shop/v71.0.0", (await reader.Read(Flight.Empty)).Unshipped["shop"]);
        var waiting = board.VersionsAsked.ToList();
        SnapshotReader.MarkShipped("shop/v71.0.0");
        var walked = await reader.Read(Flight.Empty);

        Assert.Equal(1, board.MilestonesAsked);
        Assert.Equal(["shop/v71.0.0", "shop/v71.0", "shop/v71.0.0", "shop/v71.0.0"], waiting);
        Assert.Equal(waiting, board.VersionsAsked);
        Assert.Empty(walked.Unshipped);
    }

    // A closed milestone says its tag was walked where the walk's word says so or no release issue ever
    // wore it: one a person closed before the walk, its release issue open or closed, leaves the tag to walk.
    [Theory]
    [InlineData("shop/v72.0", "shop/v72.0.0", "open", false, false)]
    [InlineData("shop/v73.0.1", "shop/v73.0.1", "open", false, false)]
    [InlineData("shop/v74.0.1", "shop/v74.0.1", "open", true, true)]
    [InlineData("shop/v75.0", "shop/v75.0.0", "closed", false, false)]
    [InlineData("shop/v76.0", "shop/v76.0.0", "closed", true, true)]
    [InlineData("shop/v77.0.1", "shop/v77.0.1", "closed", true, true)]
    [InlineData("shop/v78.0", "shop/v78.0.0", "none", false, true)]
    [InlineData("shop/v79.0.1", "shop/v79.0.1", "none", false, true)]
    public async Task AClosedMilestoneSaysItsTagWasWalkedOnlyByTheWalksWordOrWhereNoReleaseIssueWoreIt(string milestone, string tag, string issue, bool stamped, bool walked)
    {
        var board = new MemoryBoard();
        var closed = board.Plan(milestone, open: false).Number;
        if (issue != "none")
        {
            var release = board.Add(7, "Shop, the next one", stage: issue == "open" ? Stages.Qa : Stages.Closed, labels: ["release", "area:shop"], closedAt: issue == "open" ? null : DateTimeOffset.UtcNow);
            release.Milestone = closed;
            release.Comments.Add(new(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}", board.Actor));
            if (stamped) release.Comments.Add(new(DateTimeOffset.UtcNow, $"The walk is done.\n{Markers.ReleaseStamped}", board.Actor));
        }
        var reader = Passes(board, tag);

        await reader.Read(Flight.Empty);
        var read = await reader.Read(Flight.Empty);

        Assert.Equal(!walked, read.Unshipped.ContainsKey("shop"));
    }

    // The walk of a published tag says it stamped the release on the issue: that word, and not a closed
    // milestone, is what says the tag was walked, and it is read once. On a preview it names the tag too.
    [Fact]
    public async Task ThePublishedReleasesTheWalkOfTheirTagStampedAreRead()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13).Number;
        StoryComment Stamped(string by)
        {
            return new(DateTimeOffset.UtcNow, $"The walk is done.\n{Markers.ReleaseStamped}", by);
        }
        board.Add(7, "Shop 1.3", stage: Stages.Qa, labels: ["release", "area:shop"]).Comments.Add(Stamped("harness"));
        board.Cards[7].Milestone = plan;
        board.Add(8, "Shop 1.4", stage: Stages.Qa, labels: ["release", "area:shop"]).Comments.Add(Stamped("someone"));
        board.Cards[8].Milestone = board.Plan(M14).Number;
        board.Add(9, "a preview", stage: Stages.Qa, labels: ["release", "area:shop"]).Comments.Add(new(DateTimeOffset.UtcNow, $"The walk is done.\n{Markers.ReleaseStamped}\n{Markers.ReleaseTag("shop/v1.0.1")}", "harness"));
        board.Add(10, "a preview nobody walked", stage: Stages.Qa, labels: ["release", "area:shop"]);
        var options = Scheduleless(label: true, check: true);
        var repos = new RepositorySet([(Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>> { ["get_Name"] = _ => "acme/app", ["Login"] = _ => Task.FromResult("harness") }), options.Repositories[0])]);
        var reader = new SnapshotReader(board, repos, null!, options);
        var issues = await board.Stories();

        var stamped = await reader.ReadStamped(issues, new HashSet<int> { 7, 8, 9, 10 });
        board.Cards[7].Comments.Clear();
        var again = await reader.ReadStamped(issues, new HashSet<int> { 7, 8, 9, 10 });
        var unpublished = await reader.ReadStamped(issues, new HashSet<int>());

        Assert.Equal([7, 9], stamped.Order());
        Assert.Equal([7, 9], again.Order());
        Assert.Equal("shop/v1.0.1", Assert.Single(reader.StampedAs(again)).Value);
        Assert.Empty(unpublished);
    }

    // The press a release In-Progress waits on is read from its thread once, until something touches the
    // issue; the release it came out as is found among the releases the pass read — a version's by its
    // tag, a preview's by asking the code host once whether each release since the press holds its commit.
    [Fact]
    public async Task ThePressAReleaseInProgressWaitsOnIsReadWithTheReleaseItCameOutAs()
    {
        var board = new MemoryBoard();
        var sha = new string('c', 40);
        var at = DateTimeOffset.UtcNow.AddMinutes(-30);
        StoryComment Pressed(string? version, string by = "harness")
        {
            return new(at, $"Pressed.\n{Markers.ReleaseDispatched(sha, version, "shop/v1.0.0")}", by);
        }
        MemoryBoard.Card Card(int n, string stage, string? milestone, params StoryComment[] said)
        {
            var card = board.Add(n, $"Shop {n}", stage: stage, labels: ["release", "area:shop"]);
            card.TouchedAt = at;
            card.Comments.AddRange(said);
            if (milestone is not null) card.Milestone = board.Titled(milestone).Number;
            return card;
        }
        Card(7, Stages.InProgress, M13, Pressed("1.3.0"));
        Card(8, Stages.InProgress, M14, Pressed("1.4.0"));
        Card(9, Stages.InProgress, null, Pressed(null));
        Card(10, Stages.InProgress, null, Pressed(null, "someone"));
        Card(11, Stages.InProgress, null);
        Card(12, Stages.Qa, null, Pressed(null), new(at, $"Published.\n{Markers.ReleasePublished}", "harness"));
        var asked = new List<string>();
        var options = Scheduleless(label: true, check: true);
        var repos = new RepositorySet([(Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Branches"] = _ => Task.FromResult<IReadOnlyList<string>>([]),
            ["get_Name"] = _ => "acme/app",
            ["Login"] = _ => Task.FromResult("harness"),
            ["Holds"] = args =>
            {
                asked.Add((string)args[0]!);
                return Task.FromResult((string)args[0]! == "shop/v1.3.1");
            },
        }), options.Repositories[0])]);
        var reader = new SnapshotReader(board, repos, null!, options);
        IReadOnlyList<Release> releases = [new("shop/v1.3.1", at.AddMinutes(20)), new("shop/v1.3.0", at.AddMinutes(10)), new("shop/v1.0.5", at.AddMinutes(5)), new("shop/v1.0.4", at.AddMinutes(-5)), new("clinic/v2.0.0", at.AddMinutes(8))];

        var read = await reader.ReadDispatched(await board.Stories(), releases);
        var threads = board.ThreadReads.Count;
        var again = await reader.ReadDispatched(await board.Stories(), releases);
        board.Cards[8].Comments.Add(new(DateTimeOffset.UtcNow, $"Nothing came out.\n{Markers.ReleaseOverdue(sha)}", "harness"));
        board.Cards[8].TouchedAt = DateTimeOffset.UtcNow;
        var touched = await reader.ReadDispatched(await board.Stories(), releases);

        Assert.Equal([7, 8, 9], read.Keys.Order());
        Assert.Equal(new ReleaseDispatch(sha, "1.3.0", "shop/v1.0.0", at, false, "shop/v1.3.0"), read[7]);
        Assert.Equal(new ReleaseDispatch(sha, "1.4.0", "shop/v1.0.0", at), read[8]);
        Assert.Equal(new ReleaseDispatch(sha, null, "shop/v1.0.0", at, false, "shop/v1.3.1"), read[9]);
        Assert.Equal(read, again);
        Assert.Equal(threads, board.ThreadReads.Count - 1);
        Assert.Equal([8], board.ThreadReads.Skip(threads));
        Assert.Equal(["shop/v1.0.5", "shop/v1.3.0", "shop/v1.3.1"], asked);
        Assert.True(touched[8].Said);
    }

    // The code host's answer for a product is kept, none included, until a release of the product shows among the
    // newest; one it fails to give fails no pass.
    [Theory]
    [InlineData("shop/v1.5.0", "1.5.0")]
    [InlineData(null, null)]
    [InlineData("fails", null)]
    public async Task TheNewestVersionOfAProductIsAskedForOnceUntilAReleaseOfItShows(string? answer, string? version)
    {
        var asked = 0;
        var options = Scheduleless(label: true, check: true);
        var repos = new RepositorySet([(Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/app",
            ["LatestRelease"] = _ =>
            {
                asked++;
                if (answer == "fails") throw new ProviderException("repos/acme/app/releases: more than 30 pages; refusing to answer with a prefix");
                return Task.FromResult(answer is null ? null : new Release(answer, DateTimeOffset.UtcNow.AddDays(-40)));
            },
        }), options.Repositories[0])]);
        var reader = new SnapshotReader(new MemoryBoard(), repos, null!, options);
        IReadOnlyList<Milestone> milestones = [new Milestone(1, "shop/v0.15.2")];
        IReadOnlyList<Release> others = [new Release("clinic/v2.0.0", DateTimeOffset.UtcNow)];

        var first = await reader.ReadNewest(others, milestones);
        var second = await reader.ReadNewest(others, milestones);
        var once = asked;
        await reader.ReadNewest([new Release("shop/v1.6.0", DateTimeOffset.UtcNow)], milestones);
        await reader.ReadNewest(others, milestones);

        Assert.Equal(version, first.GetValueOrDefault("Shop"));
        Assert.Equal(first, second);
        Assert.Equal(1, once);
        Assert.Equal(2, asked);
    }

    // A product idle past the newest page of releases is asked for by its prefix where an open milestone
    // reads as a version of it, so the stamp of its last cut is not read as a version still to come.
    [Fact]
    public async Task TheNewestVersionOfAProductTheNewestReleasesDoNotNameIsAskedForWhereAMilestoneNamesIt()
    {
        var asked = new List<string>();
        var options = Scheduleless(label: true, check: true);
        var repos = new RepositorySet([(Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Branches"] = _ => Task.FromResult<IReadOnlyList<string>>([]),
            ["get_Name"] = _ => "acme/app",
            ["LatestRelease"] = a =>
            {
                asked.Add((string)a[0]!);
                return Task.FromResult<Release?>(new Release("shop/v1.5.0", DateTimeOffset.UtcNow.AddDays(-40)));
            },
        }), options.Repositories[0])]);
        var reader = new SnapshotReader(new MemoryBoard(), repos, null!, options);
        IReadOnlyList<Milestone> milestones = [new Milestone(1, "shop/v0.15.2"), new Milestone(2, "Sprint 12")];

        var newest = await reader.ReadNewest([new Release("clinic/v2.0.0", DateTimeOffset.UtcNow)], milestones);
        var named = await reader.ReadNewest([new Release("shop/v1.6.0", DateTimeOffset.UtcNow)], milestones);
        var none = await reader.ReadNewest([], [new Milestone(2, "Sprint 12")]);

        Assert.Equal("1.5.0", Assert.Single(newest).Value);
        Assert.Empty(named);
        Assert.Empty(none);
        Assert.Equal(["shop/v"], asked);
    }

    static async Task<IReadOnlyList<(int Release, IReadOnlyList<int> Joined)>> Regrown(MemoryBoard board, SnapshotReader reader)
    {
        var snapshot = await Read(board) with { AnalyzedScopes = await reader.ReadAnalyzed(await board.Stories()) };
        return WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, Asking).Regrown();
    }

    static Task Return(MemoryBoard board, IStoryLock locks, IReadOnlyList<(int Release, IReadOnlyList<int> Joined)> grown, Dictionary<int, (string Joined, DateTimeOffset Since)> seen, DateTimeOffset now)
    {
        return ReleasePairs.Return(board, locks, Box("box1"), new Markers("review"), _ => Task.FromResult(board.Actor), grown, new HarnessTexts(), seen, now, NullLogger.Instance, CancellationToken.None);
    }

    // A few stories added in a row to a release in Ready cost one analysis: it goes back to Analyze, said
    // once with their numbers, once its scope has stood the same for ReleasePairs.Still — a story that
    // joins meanwhile starts the wait again. The analysis that follows records them, and nothing sends the
    // release back after it.
    [Fact]
    public async Task AReleaseInReadyGoesBackToItsAnalysisOnceTheStoriesThatJoinedItStandStill()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13).Number;
        var release = board.Add(7, "Shop 1.3", labels: ["release", "area:shop"]);
        release.Milestone = plan;
        board.Add(3, "read by the analysis", stage: Stages.Merged).Milestone = plan;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Ready.\n\n{Markers.ReleaseAnalyzed("1.3.0")}\n{Markers.ReleaseScope([3])}", board.Actor));
        var reader = Passes(board, "shop/v1.2.0");
        var locks = new PairLocks();
        var seen = new Dictionary<int, (string Joined, DateTimeOffset Since)>();
        var at = DateTimeOffset.UtcNow;

        await Return(board, locks, await Regrown(board, reader), seen, at);
        board.Add(4, "added by a person", stage: Stages.Ready).Milestone = plan;
        await Return(board, locks, await Regrown(board, reader), seen, at);
        await Return(board, locks, await Regrown(board, reader), seen, at.AddMinutes(6));
        board.Add(5, "added a little later", stage: Stages.Merged).Milestone = plan;
        await Return(board, locks, await Regrown(board, reader), seen, at.AddMinutes(8));
        await Return(board, locks, await Regrown(board, reader), seen, at.AddMinutes(8) + ReleasePairs.Still - TimeSpan.FromSeconds(1));
        var early = release.Stage;
        await Return(board, locks, await Regrown(board, reader), seen, at.AddMinutes(8) + ReleasePairs.Still);

        Assert.Equal(Stages.Ready, early);
        Assert.Equal(Stages.Analyze, release.Stage);
        var said = Assert.Single(release.Comments, c => c.Body.Contains("harness:release-joined", StringComparison.Ordinal)).Body;
        Assert.StartsWith("#4, #5 joined this release's scope after its analysis read it: nothing is cut, and it goes back to Analyze.", said);
        Assert.EndsWith(Markers.ReleaseJoined([4, 5]), said);
        Assert.Empty(seen);
        Assert.Empty(await locks.Named());

        release.Stage = Stages.Ready;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Ready again.\n\n{Markers.ReleaseAnalyzed("1.3.0")}\n{Markers.ReleaseScope([3, 4, 5])}", board.Actor));
        release.TouchedAt = DateTimeOffset.UtcNow;

        Assert.Empty(await Regrown(board, reader));
    }

    // A release goes back to its analysis once for a set of stories, whatever the analysis that follows
    // records: sent back for #4 and armed again by an analysis whose record lacks it, it is neither held
    // nor sent back for #4 again — by the pass that reads the board, or by one that still carries the
    // older reading. A story that joins after that is a new set, and sends it back.
    [Fact]
    public async Task AReleaseIsNotSentBackTwiceForTheSameStoriesWhateverItsAnalysisRecords()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13).Number;
        var release = board.Add(7, "Shop 1.3", labels: ["release", "area:shop"]);
        release.Milestone = plan;
        board.Add(3, "read by the analysis", stage: Stages.Merged).Milestone = plan;
        board.Add(4, "added by a person", stage: Stages.Merged).Milestone = plan;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Ready.\n\n{Markers.ReleaseAnalyzed("1.3.0")}\n{Markers.ReleaseScope([3])}", board.Actor));
        var reader = Passes(board, "shop/v1.2.0");
        var locks = new PairLocks();
        var seen = new Dictionary<int, (string Joined, DateTimeOffset Since)>();
        var at = DateTimeOffset.UtcNow;
        var stale = await Regrown(board, reader);
        await Return(board, locks, stale, seen, at);
        await Return(board, locks, stale, seen, at + ReleasePairs.Still);
        var sent = release.Stage;
        release.Stage = Stages.Ready;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Ready again.\n\n{Markers.ReleaseAnalyzed("1.3.0")}\n{Markers.ReleaseScope([3])}", board.Actor));
        release.TouchedAt = DateTimeOffset.UtcNow.AddSeconds(1);

        var again = await Regrown(board, reader);
        await Return(board, locks, stale, seen, at.AddHours(1));
        await Return(board, locks, stale, seen, at.AddHours(1) + ReleasePairs.Still);
        var held = release.Stage;
        board.Add(5, "added after it came back", stage: Stages.Merged).Milestone = plan;
        var grown = await Regrown(board, reader);
        await Return(board, locks, grown, seen, at.AddHours(2));
        await Return(board, locks, grown, seen, at.AddHours(2) + ReleasePairs.Still);

        Assert.Equal([4], Assert.Single(stale).Joined);
        Assert.Equal(Stages.Analyze, sent);
        Assert.Empty(again);
        Assert.Equal(Stages.Ready, held);
        Assert.Equal([5], Assert.Single(grown).Joined);
        Assert.Equal(Stages.Analyze, release.Stage);
        Assert.Equal([Markers.ReleaseJoined([4]), Markers.ReleaseJoined([5])], release.Comments.Where(c => c.Body.Contains("harness:release-joined", StringComparison.Ordinal)).Select(c => c.Body[c.Body.IndexOf("<!--", StringComparison.Ordinal)..]));
    }

    // The board refuses the move back to Analyze: nothing is said on the issue, so the stories that joined
    // are not counted as read by a release that never left Ready, and a later pass sends it back.
    [Fact]
    public async Task AReleaseTheBoardDidNotMoveIsNotSaidToHaveGoneBack()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13).Number;
        var release = board.Add(7, "Shop 1.3", labels: ["release", "area:shop"]);
        release.Milestone = plan;
        board.Add(3, "read by the analysis", stage: Stages.Merged).Milestone = plan;
        board.Add(4, "added by a person", stage: Stages.Merged).Milestone = plan;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Ready.\n\n{Markers.ReleaseAnalyzed("1.3.0")}\n{Markers.ReleaseScope([3])}", board.Actor));
        var reader = Passes(board, "shop/v1.2.0");
        var locks = new PairLocks();
        var seen = new Dictionary<int, (string Joined, DateTimeOffset Since)>();
        var at = DateTimeOffset.UtcNow;

        await Return(board, locks, await Regrown(board, reader), seen, at);
        board.NextSetStageThrows = new ProviderException("the board refused the move", 502);
        await Return(board, locks, await Regrown(board, reader), seen, at + ReleasePairs.Still);
        var refused = (release.Stage, release.Comments.Count);
        await Return(board, locks, await Regrown(board, reader), seen, at.AddHours(1));
        await Return(board, locks, await Regrown(board, reader), seen, at.AddHours(1) + ReleasePairs.Still);

        Assert.Equal((Stages.Ready, 1), refused);
        Assert.Equal(Stages.Analyze, release.Stage);
        Assert.Single(release.Comments, c => c.Body.Contains(Markers.ReleaseJoined([4]), StringComparison.Ordinal));
        Assert.Empty(await locks.Named());
    }

    // The release was moved, or began its cut, while its scope stood still: it is left where it stands.
    // One whose last analysis recorded no scope — an older harness's — is left as it is, whatever an
    // earlier analysis recorded.
    [Theory]
    [InlineData("moved")]
    [InlineData("older")]
    public async Task AReleaseAPersonMovedOrAnOlderHarnessAnalyzedIsNotSentBack(string how)
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13).Number;
        var release = board.Add(7, "Shop 1.3", labels: ["release", "area:shop"]);
        release.Milestone = plan;
        board.Add(3, "read by the analysis", stage: Stages.Merged).Milestone = plan;
        board.Add(4, "added by a person", stage: Stages.Merged).Milestone = plan;
        release.Comments.Add(new(DateTimeOffset.UtcNow, $"Ready.\n\n{Markers.ReleaseAnalyzed("1.3.0")}\n{Markers.ReleaseScope([3])}", board.Actor));
        if (how == "older") release.Comments.Add(new(DateTimeOffset.UtcNow, $"Ready, by an older harness.\n\n{Markers.ReleaseAnalyzed("1.3.0")}", board.Actor));
        var reader = Passes(board, "shop/v1.2.0");
        var seen = new Dictionary<int, (string Joined, DateTimeOffset Since)>();
        var at = DateTimeOffset.UtcNow;

        var grown = await Regrown(board, reader);
        await Return(board, new PairLocks(), grown, seen, at);
        if (how == "moved") release.Stage = Stages.InProgress;
        await Return(board, new PairLocks(), grown, seen, at + ReleasePairs.Still);

        Assert.Equal(how == "older" ? 0 : 1, grown.Count);
        Assert.Equal(how == "moved" ? Stages.InProgress : Stages.Ready, release.Stage);
        Assert.DoesNotContain(release.Comments, c => c.Body.Contains("harness:release-joined", StringComparison.Ordinal));
    }
}
