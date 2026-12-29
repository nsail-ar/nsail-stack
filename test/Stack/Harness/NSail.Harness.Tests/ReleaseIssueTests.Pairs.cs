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

    // The milestones a pass finds owed a release issue.
    static async Task<IReadOnlyList<(Milestone Milestone, string Product, bool Published)>> Unfiled(MemoryBoard board, PlannerOptions? options = null, params string[] tags)
    {
        var snapshot = await Read(board, tags);
        return WorkerPlanner.Released(snapshot, snapshot.Issues, SampleWorkers.Workers, options ?? Asking).Unfiled();
    }

    static Task Keep(MemoryBoard board, IStoryLock locks, string machine, IReadOnlyList<(Milestone Milestone, string Product, bool Published)> unfiled, ISet<int>? settled = null, IReadOnlyList<Milestone>? closed = null,
        IReadOnlyList<int>? columnless = null, Func<Milestone, string, CancellationToken, Task<bool>>? asked = null, Func<CancellationToken, Task>? pause = null)
    {
        return ReleasePairs.Keep(board, locks, Box(machine), unfiled, closed ?? [], "release", Asking.Products, new HarnessTexts(), settled ?? new HashSet<int>(), NullLogger.Instance, CancellationToken.None,
            columnless, asked, pause ?? (_ => Task.CompletedTask));
    }

    // A release pressed with its milestone, which a person then took off it: the press recorded it, so the milestone
    // has its issue and no second one is filed for it.
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task AMilestoneAnOpenReleaseIssueRecordedAtItsCutIsOwedNoSecondIssue(bool pressed, int owed)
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

    // The pass read the releases before the tag published and the milestones after its walk opened the
    // stamp: under the lock the code host is asked again, and the stamp of a tag just published gets no issue.
    [Theory]
    [InlineData("shop/v1.3.0", false)]
    [InlineData("shop/v1.4.0", false)]
    [InlineData("shop/v1.2.9", true)]
    [InlineData(null, true)]
    public async Task UnderTheLockTheCodeHostIsAskedAgainAndAVersionJustPublishedGetsNoIssue(string? newest, bool filed)
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var asked = new List<string>();
        var repo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["LatestRelease"] = a =>
            {
                asked.Add((string)a[0]!);
                return Task.FromResult(newest is null ? null : new Release(newest, DateTimeOffset.UtcNow));
            },
        });
        var prefixes = new Dictionary<string, string> { ["Shop"] = "shop/" };
        var settled = new HashSet<int>();
        var stale = await Unfiled(board);

        await Keep(board, new PairLocks(), "box1", stale, settled, asked: (m, p, ct) => ReleasePairs.Published(repo, prefixes, m, p, ct));
        await Keep(board, new PairLocks(), "box1", stale, settled, asked: (m, p, ct) => ReleasePairs.Published(repo, prefixes, m, p, ct));

        Assert.False(Assert.Single(stale).Published);
        Assert.Equal(filed ? 1 : 0, board.Cards.Count);
        Assert.Equal(filed ? [] : [plan.Number], settled);
        Assert.Equal(["shop/v"], asked);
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

    // The issue is filed and its column write fails: the next pass puts it in Backlog, unless a person
    // placed it meanwhile; a release issue of no version's milestone is not the keeper's to place.
    // `dash`: the board answers "no column" as the code host's does.
    [Theory]
    [InlineData(false, Stages.Backlog, false)]
    [InlineData(true, Stages.Analyze, false)]
    [InlineData(false, Stages.Backlog, true)]
    public async Task AFiledReleaseIssueLeftInNoColumnIsPutInBacklogByTheNextPass(bool placed, string stage, bool dash)
    {
        var none = dash ? GitHubBoard.StageIn(JsonDocument.Parse("""{"projectItems":null}""").RootElement, 1) : "";
        var board = new MemoryBoard();
        board.Plan(M13);
        board.Add(9, "a release of no milestone, by hand", stage: "", labels: ["release", "area:shop"]);
        board.NextSetStageThrows = new ProviderException("the board refused the column", 502);
        await Keep(board, new PairLocks(), "box1", await Unfiled(board));
        var (number, filed) = Assert.Single(board.Cards, c => c.Key != 9);
        var left = filed.Stage;
        filed.Stage = none;
        board.Cards[9].Stage = none;

        var columnless = await Columnless(board);
        if (placed) filed.Stage = Stages.Analyze;
        await Keep(board, new PairLocks(), "box1", await Unfiled(board), columnless: columnless);

        Assert.Equal("", left);
        Assert.Equal([number], columnless);
        Assert.Equal(stage, filed.Stage);
        Assert.Equal(none, board.Cards[9].Stage);
        Assert.Equal(2, board.Cards.Count);
    }

    [Fact]
    public async Task AnOpenVersionMilestoneWithNoReleaseIssueGetsOneFiledInBacklog()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13, due: DateTimeOffset.UtcNow.AddDays(20));
        board.Plan("Sprint 12");
        board.Plan("books/v1.0");
        board.Plan("shop/v2.0-rc1");
        board.Plan("clinic/v0.9", open: false);
        board.Add(41, "a story of the version", labels: ["area:shop"]).Milestone = plan.Number;

        await Keep(board, new PairLocks(), "box1", await Unfiled(board));

        var (number, filed) = Assert.Single(board.Cards, c => c.Key != 41);
        Assert.Equal("Release shop/v1.3", filed.Title);
        Assert.Equal(["area:shop", "release"], filed.Labels.Order());
        Assert.Equal(plan.Number, filed.Milestone);
        Assert.Equal(Stages.Backlog, filed.Stage);
        Assert.Null(filed.ClosedAt);
        Assert.Contains("`shop/v1.3`", filed.Body);
        Assert.Equal([plan.Number], board.WearingAsked.Distinct());
        // The harness opens no milestone and removes none.
        Assert.Equal(5, board.Plans.Count);
        Assert.Equal(4, board.Plans.Values.Count(m => m.Open));
        // The pair is in step: the next pass finds nothing owed, and the plan reads the issue as that version's release.
        Assert.Empty(await Unfiled(board));
        Assert.Equal(number, Assert.Single(await board.Stories(), i => i.Has("release")).Number);
    }

    // Two passes of one harness, and a second harness that read the board before the first filed: one issue.
    // A title with no product's prefix is no version, the default product's neither: the sample's Shop is one.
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

    // Two machines read the milestone bare. The second one's pass runs while the first holds the lock, its
    // issue filed and not yet in the milestone's list, and again once the list shows it: one issue.
    [Fact]
    public async Task TwoMachinesPassesFileOneReleaseIssue()
    {
        var board = new MemoryBoard { ListsLate = true };
        board.Plan(M13);
        var locks = new PairLocks();
        var stale = await Unfiled(board);
        var during = new List<int>();

        await Keep(board, locks, "box1", stale, pause: async _ =>
        {
            await Keep(board, locks, "box2", stale);
            during.Add(board.Cards.Count);
            board.Unlisted.Clear();
        });
        await Keep(board, locks, "box2", stale);
        await Keep(board, locks, "box1", stale);

        Assert.Equal([1], during);
        Assert.Equal("Release shop/v1.3", Assert.Single(board.Cards).Value.Title);
        Assert.Empty(await locks.Named());
    }

    // The list never shows the issue: the lock is let go after a bounded number of asks, the column write
    // refused or not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheLockOfAFiledIssueTheListNeverShowsIsLetGoAfterABoundedNumberOfAsks(bool refused)
    {
        var board = new MemoryBoard { ListsLate = true };
        var plan = board.Plan(M13);
        var locks = new PairLocks();
        var pauses = 0;
        var held = new List<bool>();
        if (refused) board.NextSetStageThrows = new ProviderException("the board refused the column", 502);

        await Keep(board, locks, "box1", await Unfiled(board), pause: async _ =>
        {
            pauses++;
            held.Add((await locks.Named()).ContainsKey($"milestone-{plan.Number}"));
        });

        Assert.Equal(ReleasePairs.ShownAsks - 1, pauses);
        Assert.DoesNotContain(false, held);
        Assert.Single(board.Cards);
        Assert.Empty(await locks.Named());
    }

    // While another harness holds the milestone's lock it is that one's to file.
    [Fact]
    public async Task AMilestoneAnotherMachineIsFilingForIsLeftToIt()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var locks = new PairLocks();
        await locks.TryAcquire($"milestone-{plan.Number}", Box("box1"));

        await Keep(board, locks, "box2", await Unfiled(board));

        Assert.Empty(board.Cards);
        Assert.Empty(board.WearingAsked);
    }

    // A release issue closes with its version walked, or by a hand: its milestone is closed then, and no
    // issue is filed for a milestone that had one.
    [Fact]
    public async Task WhenAReleaseIssueClosesItsMilestoneIsClosedAndNoOtherIssueIsFiled()
    {
        var board = new MemoryBoard();
        var plan = board.Plan(M13);
        var release = board.Add(7, "Release shop/v1.3", stage: Stages.Qa, labels: ["release", "area:shop"]);
        release.Milestone = plan.Number;
        board.Add(41, "walked", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow).Milestone = plan.Number;
        var open = await Unfiled(board);
        release.ClosedAt = DateTimeOffset.UtcNow;

        await Keep(board, new PairLocks(), "box1", await Unfiled(board));

        Assert.Empty(open);
        Assert.False(board.Plans[plan.Number].Open);
        Assert.Equal([7, 41], board.Cards.Keys.Order());
        Assert.Empty(await Unfiled(board));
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
        Assert.Contains("milestone `shop/v1.3` reads as Shop 1.3.0, and Harness:Products names no label of Shop — no release issue is filed for it", plan.Notes);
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
}
