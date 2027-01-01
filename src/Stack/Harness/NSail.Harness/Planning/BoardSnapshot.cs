// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Locks;

namespace NSail.Harness.Planning;

public sealed record BoardSnapshot(
    IReadOnlyList<Issue> Issues,
    IReadOnlyList<StoryPr> Prs,
    Flight Flight,
    IReadOnlyList<ReleaseCandidate> Releases,
    DateTimeOffset? LastQaAt,
    DateTimeOffset? LastCutAt,
    IReadOnlyDictionary<(int Story, string Label), TimeSpan> LockAges,
    DateTimeOffset ReadAt,
    string Repo)
{
    // The holder of each story's lock: a harness's job.
    public IReadOnlyDictionary<int, LockHolder> LockHolders { get; init; } = new Dictionary<int, LockHolder>();

    // The release buttons whose day's cut is due on this machine's clock (Steps.Release).
    public IReadOnlyList<string> DueReleases { get; init; } = [];

    // What the read says of a day's cut that waits for its check (HarnessLoop.DueReleases).
    public IReadOnlyList<string> ReleaseNotes { get; init; } = [];

    // The parent of each closed issue an open story hangs from, where the board says one
    // (SnapshotReader.ReadAbove); none where no issue may be a release.
    public IReadOnlyDictionary<int, int> Above { get; init; } = new Dictionary<int, int>();

    // The milestone each of those closed issues wears, where it wears one (SnapshotReader.ReadWorn).
    public IReadOnlyDictionary<int, Milestone> WornAbove { get; init; } = new Dictionary<int, Milestone>();

    // The release issues that published and stand open where stories are walked (SnapshotReader.ReadPublished).
    public IReadOnlySet<int> PublishedReleases { get; init; } = new HashSet<int>();

    // The scope each armed release issue in Ready counts as read (SnapshotReader.ReadAnalyzed, ReleaseIssues.Counted).
    public IReadOnlyDictionary<int, IReadOnlySet<int>> AnalyzedScopes { get; init; } = new Dictionary<int, IReadOnlySet<int>>();

    // The press each release issue In-Progress waits on (SnapshotReader.ReadDispatched).
    public IReadOnlyDictionary<int, ReleaseDispatch> Dispatched { get; init; } = new Dictionary<int, ReleaseDispatch>();

    // Where each open release issue of a product whose releases have rings stands (SnapshotReader.ReadRuns).
    public IReadOnlyDictionary<int, ReleaseRun> Runs { get; init; } = new Dictionary<int, ReleaseRun>();

    // The milestone each open release issue recorded at its cut — with its press, its published word or its walk
    // (SnapshotReader.Recorded).
    public IReadOnlyDictionary<int, int> RecordedMilestones { get; init; } = new Dictionary<int, int>();

    // The milestone the walk of each stamped release gave to what shipped (SnapshotReader.StampedIn).
    public IReadOnlyDictionary<int, int> StampedMilestones { get; init; } = new Dictionary<int, int>();

    // The release issues that say they published and still stand In-Progress (SnapshotReader.Unsettled).
    public IReadOnlySet<int> UnsettledReleases { get; init; } = new HashSet<int>();

    // The release issues walked build by build whose product has no Ring configured here (SnapshotReader.WalkedElsewhere).
    public IReadOnlySet<int> WalkedElsewhere { get; init; } = new HashSet<int>();

    // The published release issues the walk of their tag has stamped (SnapshotReader.ReadStamped).
    public IReadOnlySet<int> StampedReleases { get; init; } = new HashSet<int>();

    // The tag each of those that is a preview was cut as, which the walk said with its stamp.
    public IReadOnlyDictionary<int, string> StampedTags { get; init; } = new Dictionary<int, string>();

    // The board's open milestones (IBoard.Milestones); none where no issue may be a release.
    public IReadOnlyList<Milestone> Milestones { get; init; } = [];

    // The newest published version of each product the newest releases name nowhere and an open milestone
    // reads as a version of (SnapshotReader.ReadNewest).
    public IReadOnlyDictionary<string, string> NewestVersions { get; init; } = new Dictionary<string, string>();

    // Per line of a product (`{product}/{X.Y}`) an open milestone names a version of, under the product's newest,
    // and the newest releases name nowhere: its newest version, empty where the line has its branch and no version yet; none for a line the
    // repository never had (SnapshotReader.ReadLines).
    public IReadOnlyDictionary<string, string> Lines { get; init; } = new Dictionary<string, string>();

    // The release keys whose issue's cut waits for the check its worker needs, and why
    // (HarnessLoop.ReleaseHolds).
    public IReadOnlyDictionary<string, string> ReleaseHolds { get; init; } = new Dictionary<string, string>();

    // The release keys whose rehearsal's newest firing is due (HarnessLoop.DueRehearsals), and what the
    // read says of a firing it holds back or one already skipped.
    public IReadOnlyList<string> DueRehearsals { get; init; } = [];
    public IReadOnlyList<string> RehearsalNotes { get; init; } = [];

    // The Watch workers whose next pass is due and that run nowhere here, and the scheduled workers
    // (Standup, Packages) whose firing is due.
    public IReadOnlyList<string> DueWatches { get; init; } = [];
    public IReadOnlyList<string> DueScheduled { get; init; } = [];

    // main's head, and the last head of main a harness's gate judged or is judging (null: none yet).
    public string? MainSha { get; init; }
    public string? MainGated { get; init; }

    // The stories In-Progress with no open PR whose PR has merged (FilterOptions.PrMerged).
    public IReadOnlySet<int> MergedStories { get; init; } = new HashSet<int>();

    // The Merged stories of a pinned repository whose merge no release of it holds yet: as blockers
    // they have not landed (SnapshotReader.ReadAwaitingRelease).
    public IReadOnlySet<int> AwaitingRelease { get; init; } = new HashSet<int>();

    // The Merged stories of a pinned repository whose merge the default branch's pin does not hold yet: for a
    // release cut from that branch they have not landed (SnapshotReader.ReadAwaitingPin).
    public IReadOnlySet<int> AwaitingPin { get; init; } = new HashSet<int>();

    // Whether the read of what the default branch is owed failed on this pass (SnapshotReader.ReadOwes): OwesMain is
    // the last answer, no release that opens a line is cut on it, and whether a story's PR merged is not known
    // (StoryLookup.Merged).
    public bool OwesUnread { get; init; }

    // The reads the code host failed on this pass that hold something, as the plan notes them.
    public IReadOnlyList<string> Unread { get; init; } = [];

    // The red-main stories in Ready whose newest merge no finished gate of main has judged yet: the
    // red that sent them back may be from a head older than the fix (SnapshotReader.ReadUnjudged).
    public IReadOnlySet<int> UnjudgedFixes { get; init; } = new HashSet<int>();

    // The `stalled` stories held for a hand: no analysis takes one until a hand lifts the label
    // (SnapshotReader.ReadHandHeld).
    public IReadOnlySet<int> HandHeld { get; init; } = new HashSet<int>();

    // The red-suite stories in Merged whose product published a release after their fix merged: out,
    // whatever the walk of that release has moved (SnapshotReader.ReadRedFixes).
    public IReadOnlySet<int> ShippedFixes { get; init; } = new HashSet<int>();

    // Per open red-suite story, when its newest red was reported: the andon's two hours run from it
    // (SnapshotReader.ReadRedFixes).
    public IReadOnlyDictionary<int, DateTimeOffset> RedsLit { get; init; } = new Dictionary<int, DateTimeOffset>();

    // Per open red-suite story, the open PR of its own its two hours wait for, as a person reads it
    // (SnapshotReader.ReadRedFixes).
    public IReadOnlyDictionary<int, string> RedsAwaited { get; init; } = new Dictionary<int, string>();

    // The open PRs of the default repository that move a pin (SnapshotReader.ReadPrs).
    public IReadOnlyList<PinBump> Bumps { get; init; } = [];

    // The crew's open PRs of the default repository that merge into the branch of a pin PR no longer open, each
    // with the pinned repository (SnapshotReader.ReadPrs).
    public IReadOnlyList<(int Pr, string Repository)> PinOrphans { get; init; } = [];

    // The open PRs of the crew that name no story and are no pin's (SnapshotReader.ReadPrs).
    public IReadOnlyList<UnlinkedPr> Unlinked { get; init; } = [];

    // The default repository's newest published releases, newest first (IRepository.Releases).
    public IReadOnlyList<Repositories.Release> Published { get; init; } = [];

    // Per product (lowercase), the next of its published releases to walk: the oldest published since the last
    // one walked (SnapshotReader.ReadUnshipped).
    public IReadOnlyDictionary<string, string> Unshipped { get; init; } = new Dictionary<string, string>();

    // The published releases whose walk this harness started SnapshotReader.WalksMost times with none finished: it
    // goes on to the ones after them, whose walk ends theirs too.
    public IReadOnlyList<string> WalksGivenUp { get; init; } = [];

    // The lines' branches of the default repository (`release/{product}/{X.Y}`), as the code host lists them
    // (SnapshotReader.ReadLineBranches).
    public IReadOnlyList<string> LineBranches { get; init; } = [];

    // The stories not yet landed whose fix merged into a line's branch and is still owed to the default one, each
    // with that branch (SnapshotReader.ReadOwesMain): its builder's next voyage is the carry.
    public IReadOnlyDictionary<int, string> OwesMain { get; init; } = new Dictionary<int, string>();

    // Those of them whose work is whole on that branch (Carries.Whole): a fix of the line is cut with only their carry owed.
    public IReadOnlyDictionary<int, string> WholeOnLine { get; init; } = new Dictionary<int, string>();

    // The stories in Ready whose merge into a line's branch `no-carry` makes their landing, not yet said
    // (SnapshotReader.ReadWaived): no new work, as a carry is none.
    public IReadOnlySet<int> Waived { get; init; } = new HashSet<int>();
}
