// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Locks;

namespace NSail.Harness.Tests;

// A board written by hand: issues, PRs and what is in flight, nothing read from GitHub.
sealed class Fixture
{
    public const string Repo = "acme/app";
    public const string Stack = "acme/framework";

    readonly List<Issue> _issues = [];
    readonly List<StoryPr> _prs = [];
    readonly List<ReleaseCandidate> _releases = [];
    readonly Dictionary<(int, string), TimeSpan> _ages = [];
    readonly Dictionary<int, LockHolder> _holders = [];
    Flight _flight = Flight.Empty;
    readonly List<string> _due = [];
    DateTimeOffset? _lastQa;
    DateTimeOffset? _lastCut;
    readonly HashSet<int> _merged = [];
    readonly HashSet<int> _awaitingRelease = [];
    readonly HashSet<int> _awaitingPin = [];
    readonly List<string> _unread = [];
    readonly HashSet<int> _shippedFixes = [];
    readonly List<PinBump> _bumps = [];
    readonly Dictionary<string, string> _unshipped = [];
    readonly Dictionary<string, string> _releaseHolds = [];
    readonly Dictionary<int, int> _above = [];
    readonly HashSet<int> _publishedReleases = [];
    readonly Dictionary<int, ReleaseDispatch> _dispatched = [];
    readonly HashSet<int> _unsettled = [];
    readonly Dictionary<int, IReadOnlySet<int>> _analyzed = [];
    readonly List<Repositories.Release> _published = [];
    readonly Dictionary<int, string> _owesMain = [];
    readonly Dictionary<int, string> _wholeOnLine = [];
    readonly HashSet<int> _waived = [];
    readonly List<string> _givenUp = [];
    readonly Dictionary<string, string> _lines = [];
    readonly List<string> _lineBranches = [];

    // The repository has this line's branch.
    public Fixture Branch(string name)
    {
        _lineBranches.Add(name);
        return this;
    }
    readonly List<Milestone> _milestones = [];
    readonly HashSet<int> _stamped = [];
    readonly Dictionary<int, string> _stampedTags = [];
    readonly Dictionary<int, Milestone> _wornAbove = [];
    DateTimeOffset _now = DateTimeOffset.UtcNow;

    // When the board is read: said before anything that counts from it.
    public Fixture At(DateTimeOffset now)
    {
        _now = now;
        return this;
    }

    public Fixture Story(int n, string stage = "Ready", string labels = "", string? title = null,
        int subs = 0, int[]? blockers = null, double parentPercent = -1, int parent = 0, bool milestone = false, double ownPercent = 0, int? blockersTotal = null,
        TimeSpan? quiet = null)
    {
        _issues.Add(new Issue(n, title ?? $"story {n}",
            labels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(),
            stage, subs, blockers ?? [], parentPercent, milestone, parent, ownPercent, blockersTotal ?? (blockers?.Length ?? 0))
        {
            TouchedAt = _now - quiet,
        });
        return this;
    }

    // The milestone the story wears, by its title: opened where the board holds none titled so.
    public Fixture Wears(int story, string title)
    {
        Planned(title);
        var at = _issues.FindIndex(i => i.Number == story);
        _issues[at] = _issues[at] with { Milestone = _milestones.First(m => m.Title == title) };
        return this;
    }

    // An open milestone of the board, whatever wears it; `due`: its date, as the board gives it; `since`: when
    // it was opened; `issues`: how many wear it, the closed ones the board does not read among them.
    public Fixture Planned(string title, DateTimeOffset? due = null, DateTimeOffset? since = null, int issues = 0)
    {
        if (_milestones.All(m => m.Title != title)) _milestones.Add(new Milestone(_milestones.Count + 1, title, Due: due, Issues: issues, Since: since));
        return this;
    }

    // A published release issue the walk of its tag stamped; `tag`: the one the walk named on a preview.
    public Fixture Stamped(int release, string? tag = null)
    {
        _stamped.Add(release);
        if (tag is not null) _stampedTags[release] = tag;
        return this;
    }

    // How many of the story's sub-issues are open, the ones the board does not read among them.
    public Fixture OpenSubIssues(int story, int open)
    {
        var at = _issues.FindIndex(i => i.Number == story);
        _issues[at] = _issues[at] with { OpenSubIssues = open };
        return this;
    }

    // A release the code host published, by its tag.
    public Fixture Tagged(string tag)
    {
        _published.Add(new Repositories.Release(tag, _now.AddDays(-1)));
        return this;
    }

    // A release key whose issue's cut waits for the check its worker needs.
    public Fixture CheckHolds(string workflow, string why)
    {
        _releaseHolds[workflow] = why;
        return this;
    }

    public Fixture Pr(int story, int number, CiState ci = CiState.Green, string? word = null, string repo = Repo, string sha = "abcdef1234567890", CiState? gate = null, TimeSpan? greenFor = null, bool shared = false, bool queued = false)
    {
        _prs.Add(new StoryPr(story, number, sha, ci, repo, word, gate, _now - greenFor, shared, queued, word == "approved"));
        return this;
    }

    public Fixture Flying(int[]? dev = null, int[]? reviewPrs = null, int[]? analyze = null, bool qa = false)
    {
        _flight = new Flight((dev ?? []).ToHashSet(), (reviewPrs ?? []).ToHashSet(), (analyze ?? []).ToHashSet(), qa, new HashSet<string>());
        return this;
    }

    // A Review or a Gate on another repository's PR, by repository and number.
    public Fixture FlyingElsewhere(string repo, int pr)
    {
        _flight = _flight with { ReviewElsewhere = new HashSet<(string, int)>(_flight.ReviewElsewhere) { (repo, pr) } };
        return this;
    }

    public Fixture Release(int story, string workflow = "release-shop.yml", string? sha = "fixfixfixfix")
    {
        _releases.Add(new ReleaseCandidate(story, workflow, sha));
        return this;
    }

    public Fixture Due(string workflow)
    {
        _due.Add(workflow);
        return this;
    }

    public Fixture Published(string product, string tag)
    {
        _unshipped[product] = tag;
        return this;
    }

    public Fixture Shipping(string tag)
    {
        _flight = _flight with { ShipTags = _flight.ShipTags.Append(tag).ToHashSet() };
        return this;
    }

    public Fixture FixShipped(int story)
    {
        _shippedFixes.Add(story);
        return this;
    }

    public Fixture Cutting(string workflow)
    {
        _flight = _flight with { ReleaseWorkflows = _flight.ReleaseWorkflows.Append(workflow).ToHashSet() };
        return this;
    }

    public Fixture LockAge(int story, string label, TimeSpan age)
    {
        _ages[(story, label)] = age;
        return this;
    }

    public Fixture Bump(int number, string version, CiState? gate = null, bool conflict = false, bool waits = false, int? story = null, int? held = null, DateTimeOffset? heldSince = null, int? clash = null)
    {
        _bumps.Add(new PinBump(number, "b0b0b0b0b0b0", version, gate, conflict, waits, story) { Held = held, HeldSince = heldSince, Clash = clash });
        return this;
    }

    public Fixture HeldBy(int story, string machine, string job = "job", DateTimeOffset? at = null)
    {
        _holders[story] = new LockHolder(machine, job, "Dev", at ?? DateTimeOffset.UnixEpoch);
        return this;
    }

    public Fixture MergedPr(int story)
    {
        _merged.Add(story);
        return this;
    }

    // A release issue that pressed its workflow this long ago and has not published; `said`: that nothing
    // came of it; `tag`: the release the code host shows for it.
    public Fixture Pressed(int release, TimeSpan ago, bool said = false, string? tag = null)
    {
        _dispatched[release] = new ReleaseDispatch(new string('a', 40), null, null, _now - ago, said, tag);
        return this;
    }

    // The scope a release issue's last analysis recorded.
    public Fixture Analyzed(int release, params int[] scope)
    {
        _analyzed[release] = scope.ToHashSet();
        return this;
    }

    // A release issue In-Progress that says it published.
    public Fixture Unsettled(int release)
    {
        _unsettled.Add(release);
        return this;
    }

    // A release issue whose cut said it published.
    public Fixture ReleasePublished(int release)
    {
        _publishedReleases.Add(release);
        return this;
    }

    // A closed issue, in no read of the open ones, and what it hangs from.
    public Fixture Above(int closed, int parent)
    {
        _above[closed] = parent;
        return this;
    }

    // The pass could not read what main is owed, and says so.
    public Fixture OwesUnread(string note)
    {
        _unread.Add(note);
        return this;
    }

    // A story whose fix merged into this line's branch and is still owed to main.
    public Fixture OwesMain(int story, string line)
    {
        _owesMain[story] = line;
        return this;
    }

    // A story whose work is whole on this line's branch, its carry alone owed to main.
    public Fixture WholeOnLine(int story, string line)
    {
        _wholeOnLine[story] = line;
        return OwesMain(story, line);
    }

    // A line of a product the newest releases do not name (`shop/1.3`), with its newest version as the code host said it.
    public Fixture Line(string line, string newest)
    {
        _lines[line] = newest;
        return this;
    }

    // A published release whose walk this harness gave up.
    public Fixture WalkGivenUp(string tag)
    {
        _givenUp.Add(tag);
        return this;
    }

    // A story in Ready that wears `no-carry` over a merge into a line's branch nothing settled yet.
    public Fixture Waived(int story)
    {
        _waived.Add(story);
        return this;
    }

    // A closed issue, in no read of the open ones, and the milestone it wears.
    public Fixture ClosedWears(int closed, string title, int parent = 0)
    {
        Planned(title);
        _above[closed] = parent;
        _wornAbove[closed] = _milestones.First(m => m.Title == title);
        return this;
    }

    public Fixture AwaitingRelease(int story)
    {
        _awaitingRelease.Add(story);
        return this;
    }

    public Fixture AwaitingPin(int story)
    {
        _awaitingPin.Add(story);
        return this;
    }

    public Fixture Cuts(DateTimeOffset? lastCut, DateTimeOffset? lastQa)
    {
        _lastCut = lastCut;
        _lastQa = lastQa;
        return this;
    }

    public BoardSnapshot Build()
    {
        return new BoardSnapshot(_issues.OrderBy(i => i.Number).ToList(), _prs, _flight, _releases, _lastQa, _lastCut, _ages, _now, Repo)
        {
            LockHolders = _holders,
            Bumps = _bumps,
            DueReleases = _due,
            MergedStories = _merged,
            AwaitingRelease = _awaitingRelease,
            AwaitingPin = _awaitingPin,
            Unshipped = _unshipped,
            ShippedFixes = _shippedFixes,
            ReleaseHolds = _releaseHolds,
            Above = _above,
            PublishedReleases = _publishedReleases,
            Dispatched = _dispatched,
            UnsettledReleases = _unsettled,
            AnalyzedScopes = _analyzed,
            StampedReleases = _stamped,
            StampedTags = _stampedTags,
            WornAbove = _wornAbove,
            Lines = _lines,
            LineBranches = _lineBranches,
            Milestones = _milestones,
            Published = _published,
            OwesMain = _owesMain,
            WholeOnLine = _wholeOnLine,
            OwesUnread = _unread.Count > 0,
            Unread = _unread,
            Waived = _waived,
            WalksGivenUp = _givenUp,
        };
    }
}
