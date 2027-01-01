// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using NSail.Harness.Board;
using NSail.Harness.Locks;
using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// Every read the planner needs, in one pass, from the board, the repositories and the locks. Each
// one answers whole or throws: a half read must never reach the planner as an empty queue.
public sealed class SnapshotReader(IBoard board, RepositorySet repos, IStoryLock locks, HarnessOptions options)
{
    readonly StoryNames _names = options.Names();
    readonly Markers _markers = new(options.ReviewMarker, options.MarkerAuthors);

    public async Task<BoardSnapshot> Read(Flight own, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var home = repos.Default;
        var running = await home.RunningWorkflows(ct);
        var flight = own with { ReleaseWorkflows = own.ReleaseWorkflows.Union(running.Where(Release)).ToHashSet() };
        await ReadStamps(ct);
        var issues = (await board.Stories(ct)).ToList();
        repos.Fixes(!string.IsNullOrWhiteSpace(options.Board.ReleaseLabel) && issues.Any(i => NamesFix(i.Milestone) || NamesFix(i.ParentMilestone)));
        var runs = await ReadRuns(issues, ct);
        // A build left its line's branch, where what is found in it is fixed.
        if (runs.Values.Any(r => r.Last is not null)) repos.Lines();
        var prs = new List<StoryPr>();
        var bumps = new List<PinBump>();
        var main = await home.Head(home.DefaultBranch, ct);
        var unlinked = new List<UnlinkedPr>();
        var orphans = new List<(int Pr, string Repository)>();
        foreach (var repo in repos.All) prs.AddRange(await ReadPrs(repo, main, ct, bumps, unlinked: unlinked, orphans: orphans));
        // Before the releases: the stamp of a tag is opened after the tag publishes, so a milestone in this
        // list is never newer than the releases it is read against.
        var milestones = await ReadMilestones(ct);
        var releases = await home.Releases(ct);
        var lit = new Dictionary<int, DateTimeOffset>();
        var awaited = new Dictionary<int, string>();
        var unread = new List<string>();
        var (candidates, shipped) = await ReadRedFixes(issues, flight, WithBuilds(releases, issues, runs), ct, now, lit, prs, awaited, unread);
        var (lineBranches, owes, owesUnread) = await ReadOwes(issues, unread, ct);
        var givenUp = new List<string>();
        var published = await ReadPublished(issues, ct);
        var stamped = await ReadStamped(issues, published, ct);
        var above = await ReadAbove(issues, ct);
        var newest = await ReadNewest(releases, milestones, ct);
        return new BoardSnapshot(issues, prs, flight, candidates, null, releases.FirstOrDefault()?.PublishedAt,
            await ReadLockAges(issues, flight, now, ct), now, home.Name)
        {
            LockHolders = await locks.Holders(ct),
            MainSha = main,
            Bumps = bumps,
            PinOrphans = orphans,
            Unlinked = unlinked,
            MergedStories = owesUnread ? new HashSet<int>() : await ReadMerged(issues, prs, flight, owes, ct),
            AwaitingRelease = await ReadAwaitingRelease(issues, ct),
            AwaitingPin = await ReadAwaitingPin(issues, ct, unread),
            OwesUnread = owesUnread,
            Unread = unread,
            Above = above,
            WornAbove = ReadWorn(issues, above),
            PublishedReleases = published,
            StampedReleases = StampedBefore(stamped),
            StampedTags = StampedAs(StampedBefore(stamped)),
            StampedMilestones = StampedIn(StampedBefore(stamped)),
            Dispatched = await ReadDispatched(issues, releases, ct),
            AnalyzedScopes = await ReadAnalyzed(issues, ct),
            Runs = runs,
            RecordedMilestones = Recorded(issues),
            UnsettledReleases = Unsettled(issues),
            WalkedElsewhere = await ReadWalkedElsewhere(issues, ct, unread),
            Milestones = milestones,
            NewestVersions = newest,
            Lines = await ReadLines(releases, milestones, newest, ct),
            LineBranches = lineBranches,
            HandHeld = await ReadHandHeld(issues, ct),
            Unshipped = await ReadUnshipped(releases, ct, flight.ShipTags, givenUp, issues, stamped),
            WalksGivenUp = givenUp,
            OwesMain = owes,
            WholeOnLine = await ReadWhole(issues, owes, ct),
            Waived = await ReadWaived(issues, ct),
            Published = releases,
            ShippedFixes = shipped,
            RedsLit = lit,
            RedsAwaited = awaited,
        };
    }

    // What each closed issue hangs from, as the board last said it: asked again once the answer is old,
    // since a hand may hang a closed issue elsewhere.
    readonly ConcurrentDictionary<int, (int Parent, DateTimeOffset At)> _above = new();

    static readonly TimeSpan AboveFresh = TimeSpan.FromMinutes(15);

    // The parent of each closed issue an open story hangs from, and of the closed ones above it: a closed
    // issue is in no read of the open ones, and a release's tree goes on through it (ReleaseIssues). Read
    // only where an issue may be a release; one the board fails to answer for is asked again next pass.
    internal async Task<IReadOnlyDictionary<int, int>> ReadAbove(IReadOnlyList<Issue> issues, CancellationToken ct = default)
    {
        var above = new Dictionary<int, int>();
        if (string.IsNullOrWhiteSpace(options.Board.ReleaseLabel)) return above;
        var open = issues.Select(i => i.Number).ToHashSet();
        foreach (var start in issues.Select(i => i.Parent).Where(p => p != 0 && !open.Contains(p)).Distinct())
        {
            var at = start;
            for (var depth = 0; depth < AboveMost && at != 0 && !open.Contains(at) && !above.ContainsKey(at); depth++)
            {
                if (!_above.TryGetValue(at, out var known) || DateTimeOffset.UtcNow - known.At > AboveFresh)
                {
                    try
                    {
                        var parent = await board.Parent(at, ct);
                        known = (parent?.Number ?? 0, DateTimeOffset.UtcNow);
                        if (parent is not null) _worn[parent.Number] = parent.Milestone;
                    }
                    catch (ProviderException)
                    {
                        break;
                    }
                    _above[at] = known;
                }
                above[at] = known.Parent;
                at = known.Parent;
            }
        }
        return above;
    }

    // The milestone of each issue the board answered as a parent, as it last said it.
    readonly ConcurrentDictionary<int, Milestone?> _worn = new();

    // The milestone each of those closed issues wears, where it wears one: a story with no milestone of its
    // own is placed by its nearest ancestor's (ReleaseIssues.ReleaseOf), closed or not. The parent of an open
    // story comes with the story's own read, the ones above it with the answer that named them.
    internal IReadOnlyDictionary<int, Milestone> ReadWorn(IReadOnlyList<Issue> issues, IReadOnlyDictionary<int, int> above)
    {
        var worn = new Dictionary<int, Milestone>();
        foreach (var closed in above.Keys)
        {
            var milestone = issues.FirstOrDefault(i => i.Parent == closed) is { } child ? child.ParentMilestone : _worn.GetValueOrDefault(closed);
            if (milestone is not null) worn[closed] = milestone;
        }
        return worn;
    }

    // A release that published stays published: it is not asked again.
    readonly HashSet<int> _published = [];

    // The release issues that stand where stories are walked and say they published (ReleaseIssues.SaysPublished):
    // the stage alone says nothing, a hand may have put one there.
    internal async Task<IReadOnlySet<int>> ReadPublished(IReadOnlyList<Issue> issues, CancellationToken ct = default)
    {
        var published = new HashSet<int>();
        if (options.Board.ReleaseLabel is not { Length: > 0 } label) return published;
        foreach (var i in issues.Where(i => i.Stage == Stages.Qa && i.Has(label)))
        {
            if (!_published.Contains(i.Number))
            {
                var login = await repos.Default.Login(ct);
                var said = await board.Comments(i.Number, ct);
                if (!said.Any(c => _markers.Says(c, Markers.ReleasePublished, login))) continue;
                Record(i.Number, said, login);
            }
            _published.Add(i.Number);
            published.Add(i.Number);
        }
        return published;
    }

    // What each release issue In-Progress last said of a press, by when the issue was last touched: it is
    // asked again only once something touches it.
    readonly Dictionary<int, (DateTimeOffset? Touched, ReleaseDispatch? Last, bool Published, bool Walked)> _dispatched = [];

    // Whether a tag holds a commit, as the code host answered: neither moves.
    readonly Dictionary<(string Tag, string Sha), bool> _holds = [];

    // The press each release issue In-Progress waits on (ReleaseDispatch), with the release it came out as
    // once the releases this pass read show it: a version's by its tag; a preview's is asked of the code
    // host, once for each release of its product since the press.
    internal async Task<IReadOnlyDictionary<int, ReleaseDispatch>> ReadDispatched(IReadOnlyList<Issue> issues, IReadOnlyList<Release> releases, CancellationToken ct = default)
    {
        var dispatched = new Dictionary<int, ReleaseDispatch>();
        if (options.Board.ReleaseLabel is not { Length: > 0 } label) return dispatched;
        var products = ReleaseIssues.Products(options);
        var prefixes = Prefixes();
        foreach (var i in issues.Where(i => i.Stage == Stages.InProgress && i.Has(label)))
        {
            if (!_dispatched.TryGetValue(i.Number, out var known) || i.TouchedAt is null || known.Touched != i.TouchedAt)
            {
                var said = await board.Comments(i.Number, ct);
                var login = await repos.Default.Login(ct);
                known = (i.TouchedAt, ReleaseDispatch.Last(said, _markers, login), said.Any(c => _markers.Says(c, Markers.ReleasePublished, login)), ReleaseRun.Walked(said, _markers, login));
                _dispatched[i.Number] = known;
                Record(i.Number, said, login);
            }
            if (known.Last is not { } pressed) continue;
            string? tag = null;
            if (ReleaseIssues.ProductOf(i.Labels, products) is { } product && prefixes.FirstOrDefault(p => p.Key.Equals(product, StringComparison.OrdinalIgnoreCase)).Value is { } prefix)
            {
                // A build is a pre-release, in no list of the releases: asked for by its tag, while its press is waited for.
                IReadOnlyList<Release> among = pressed.Version is { } version && Jobs.ReleaseVersion.PreRelease(Jobs.ReleaseVersion.TagOf(prefix, version))
                    ? await repos.Default.ReleaseAt(Jobs.ReleaseVersion.TagOf(prefix, version), ct) is { } build ? [build] : []
                    : releases;
                foreach (var candidate in pressed.Candidates(prefix, among))
                {
                    if (pressed.Version is null && !await Holds(candidate, pressed.Sha, ct)) continue;
                    tag = candidate;
                    break;
                }
            }
            dispatched[i.Number] = pressed with { Tag = tag };
        }
        return dispatched;
    }

    // The scope each release issue's analysis last recorded, by when the issue was last touched: its thread
    // is read again only once something touches it.
    readonly Dictionary<int, (DateTimeOffset? Touched, IReadOnlySet<int>? Scope)> _analyzed = [];

    // The scope each armed release issue in Ready was last analyzed with (Markers.ReleaseScope): what its
    // milestone holds beyond it joined after (ReleaseIssues.Joined). One an analysis recorded none for is
    // not here, and nothing is asked of it.
    internal async Task<IReadOnlyDictionary<int, IReadOnlySet<int>>> ReadAnalyzed(IReadOnlyList<Issue> issues, CancellationToken ct = default)
    {
        var analyzed = new Dictionary<int, IReadOnlySet<int>>();
        if (options.Board.ReleaseLabel is not { Length: > 0 } label) return analyzed;
        foreach (var i in issues.Where(i => i.Stage == Stages.Ready && i.Has(label) && i.Milestone is not null && ReleaseIssues.Armed(i)))
        {
            if (!_analyzed.TryGetValue(i.Number, out var known) || i.TouchedAt is null || known.Touched != i.TouchedAt)
            {
                var said = await board.Comments(i.Number, ct);
                var login = await repos.Default.Login(ct);
                known = (i.TouchedAt, ReleaseIssues.Counted(said, _markers, login));
                _analyzed[i.Number] = known;
            }
            if (known.Scope is { } scope) analyzed[i.Number] = scope;
        }
        return analyzed;
    }

    // The run of each release issue, by when the issue was last touched.
    readonly Dictionary<int, (DateTimeOffset? Touched, ReleaseRun Run)> _runs = [];

    // Where each open release issue of a product whose releases have rings stands (ReleaseRun), whatever its stage: a
    // job that broke leaves one in Ready with its builds said.
    internal async Task<IReadOnlyDictionary<int, ReleaseRun>> ReadRuns(IReadOnlyList<Issue> issues, CancellationToken ct = default)
    {
        var runs = new Dictionary<int, ReleaseRun>();
        foreach (var (i, product) in ReleaseRun.Ringed(issues, options))
        {
            if (!_runs.TryGetValue(i.Number, out var known) || i.TouchedAt is null || known.Touched != i.TouchedAt)
            {
                var login = await repos.Default.Login(ct);
                var said = await board.Comments(i.Number, ct);
                known = _runs[i.Number] = (i.TouchedAt, ReleaseRun.Read(said, _markers, login));
                Record(i.Number, said, login);
            }
            // A milestone renamed touches no issue: what the issue asks for is read by the title it wears now.
            runs[i.Number] = known.Run.For(i.Number, i.Milestone, product, options);
        }
        return runs;
    }

    // The releases with the first build of each run that was cut from the default branch: a red whose fix merged there
    // before it is in it, and its own cut is not made again. The builds after it are of the line's branch.
    IReadOnlyList<Release> WithBuilds(IReadOnlyList<Release> releases, IReadOnlyList<Issue> issues, IReadOnlyDictionary<int, ReleaseRun> runs)
    {
        var patches = issues.Where(i => NamesFix(i.Milestone)).Select(i => i.Number).ToHashSet();
        var builds = runs.Where(r => r.Value.Last is not null && !patches.Contains(r.Key)).Select(r => new Release(r.Value.Builds[0].Tag, r.Value.Builds[0].At)).ToList();
        return builds.Count == 0 ? releases : [.. releases.Concat(builds).OrderByDescending(r => r.PublishedAt)];
    }

    // The milestone a release issue's cut recorded (Markers.ReleaseMilestone), by its newest word that names one: it
    // is that issue's, whatever the issue wears since.
    readonly Dictionary<int, int> _recorded = [];

    void Record(int release, IReadOnlyList<StoryComment> said, string login)
    {
        if (said.Where(c => _markers.Wrote(c, login)).Select(c => Markers.ReleaseMilestoneOf(c.Body)).LastOrDefault(m => m is not null) is { } milestone) _recorded[release] = milestone;
    }

    // The milestone each of these open release issues recorded at its cut, as the reads of this pass and the
    // ones before it found their threads.
    internal IReadOnlyDictionary<int, int> Recorded(IReadOnlyList<Issue> issues)
    {
        return issues.Where(i => _recorded.ContainsKey(i.Number) && ReleaseIssues.Is(i, options.Board.ReleaseLabel)).ToDictionary(i => i.Number, i => _recorded[i.Number]);
    }

    // The release issues In-Progress that have a build published for its walk, of a product with no Ring configured here,
    // as ReadDispatched found their thread, and in Ready, where a job that broke leaves one, as it is read here (ReleaseRun.Walked).
    // One whose thread does not read is left alone for the pass as they are, and `unread` takes its note.
    internal async Task<IReadOnlySet<int>> ReadWalkedElsewhere(IReadOnlyList<Issue> issues, CancellationToken ct = default, List<string>? unread = null)
    {
        var elsewhere = new HashSet<int>();
        if (options.Board.ReleaseLabel is not { Length: > 0 } label) return elsewhere;
        var products = ReleaseIssues.Products(options);
        foreach (var i in issues.Where(i => i.Has(label) && i.Stage is Stages.Ready or Stages.InProgress && ReleaseIssues.ProductOf(i.Labels, products) is { } product && options.RingOf(product) is null))
        {
            if (i.Stage == Stages.InProgress)
            {
                if (_dispatched.GetValueOrDefault(i.Number).Walked) elsewhere.Add(i.Number);
                continue;
            }
            if (!_readyWalked.TryGetValue(i.Number, out var known) || i.TouchedAt is null || known.Touched != i.TouchedAt)
            {
                try
                {
                    known = _readyWalked[i.Number] = (i.TouchedAt, ReleaseRun.Walked(await board.Comments(i.Number, ct), _markers, await repos.Default.Login(ct)));
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    unread?.Add($"#{i.Number}: whether it has a build published for its walk could not be read ({e.Message.Split('\n')[0]}): no release job takes it on this pass");
                    elsewhere.Add(i.Number);
                    continue;
                }
            }
            if (known.Walked) elsewhere.Add(i.Number);
        }
        return elsewhere;
    }

    readonly Dictionary<int, (DateTimeOffset? Touched, bool Walked)> _readyWalked = [];

    // The release issues In-Progress that say they published, as ReadDispatched found their thread: what
    // follows that word did not all land (ReleaseJob.Settle).
    internal IReadOnlySet<int> Unsettled(IReadOnlyList<Issue> issues)
    {
        return issues.Where(i => i.Stage == Stages.InProgress && _dispatched.GetValueOrDefault(i.Number).Published).Select(i => i.Number).ToHashSet();
    }

    // One the code host fails to answer for is asked again next pass.
    async Task<bool> Holds(string tag, string sha, CancellationToken ct)
    {
        if (_holds.TryGetValue((tag, sha), out var held)) return held;
        try
        {
            held = await repos.Default.Holds(tag, sha, ct);
        }
        catch (ProviderException)
        {
            return false;
        }
        _holds[(tag, sha)] = held;
        return held;
    }

    // A release the walk of its tag stamped stays stamped, with the tag and the milestone the walk named:
    // it is not asked again.
    readonly Dictionary<int, (string? Tag, int? Milestone)> _stamped = [];

    // The published releases the last pass found unstamped, the ones this pass asked before it read the
    // issues, and the ones it found stamped only after.
    readonly HashSet<int> _unstamped = [];
    readonly HashSet<int> _askedFirst = [];
    readonly HashSet<int> _stampedLate = [];

    // The walk gives its milestone to what shipped and then says its word: a stamp closes its release only
    // against issues read after it. So the releases the last pass left unstamped are asked before this
    // pass reads the board.
    internal async Task ReadStamps(CancellationToken ct = default)
    {
        _askedFirst.Clear();
        _stampedLate.Clear();
        foreach (var n in _unstamped.ToList())
        {
            await Stamp(n, ct);
            _askedFirst.Add(n);
        }
    }

    async Task<bool> Stamp(int n, CancellationToken ct)
    {
        var login = await repos.Default.Login(ct);
        if ((await board.Comments(n, ct)).LastOrDefault(c => _markers.Says(c, Markers.ReleaseStamped, login)) is not { } said) return false;
        _stamped[n] = (Markers.ReleaseTagOf(said.Body), Markers.ReleaseMilestoneOf(said.Body));
        return true;
    }

    // The published release issues that say the walk of their tag stamped it (Markers.ReleaseStamped): a
    // version's milestone stays open until the issue closes and a preview wears none, so the word is what
    // says the tag was walked. One first found published by this pass is asked here, after the issues.
    internal async Task<IReadOnlySet<int>> ReadStamped(IReadOnlyList<Issue> issues, IReadOnlySet<int> published, CancellationToken ct = default)
    {
        var stamped = new HashSet<int>();
        _unstamped.Clear();
        foreach (var i in issues.Where(i => published.Contains(i.Number)))
        {
            if (!_stamped.ContainsKey(i.Number))
            {
                if (_askedFirst.Contains(i.Number) || !await Stamp(i.Number, ct))
                {
                    _unstamped.Add(i.Number);
                    continue;
                }
                _stampedLate.Add(i.Number);
            }
            stamped.Add(i.Number);
        }
        _askedFirst.Clear();
        return stamped;
    }

    // The stamped releases whose word was read before the issues: the ones a pass may close.
    internal IReadOnlySet<int> StampedBefore(IReadOnlySet<int> stamped)
    {
        return stamped.Where(n => !_stampedLate.Contains(n)).ToHashSet();
    }

    // The tag the walk named on each of these stamped releases.
    internal IReadOnlyDictionary<int, string> StampedAs(IReadOnlySet<int> stamped)
    {
        return stamped.Where(n => _stamped.GetValueOrDefault(n).Tag is not null).ToDictionary(n => n, n => _stamped[n].Tag!);
    }

    // The milestone the walk gave to what shipped in each of these stamped releases, where it named one.
    internal IReadOnlyDictionary<int, int> StampedIn(IReadOnlySet<int> stamped)
    {
        return stamped.Where(n => _stamped.GetValueOrDefault(n).Milestone is not null).ToDictionary(n => n, n => _stamped[n].Milestone!.Value);
    }

    (DateTimeOffset At, IReadOnlyList<string> Names)? _lineBranches;

    // The lines' branches of the default repository, read only where an issue may be a release and listed again
    // as the milestones are: a product that has one publishes by its release issues alone, which the plan says.
    // A listing the code host fails leaves the last one standing, and is asked again on the next pass.
    internal async Task<IReadOnlyList<string>> ReadLineBranches(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(options.Board.ReleaseLabel) || Prefixes().Count == 0) return [];
        if (_lineBranches is { } listed && DateTimeOffset.UtcNow - listed.At < TimeSpan.FromMinutes(options.Board.MilestonesMinutes)) return listed.Names;
        IReadOnlyList<string> names;
        try
        {
            names = [.. (await repos.Default.Branches("release/", ct)).Where(Jobs.ReleaseJob.IsLineBranch).Order(StringComparer.Ordinal)];
        }
        catch (ProviderException) when (_lineBranches is { } last)
        {
            return last.Names;
        }
        _lineBranches = (DateTimeOffset.UtcNow, names);
        return names;
    }

    (DateTimeOffset At, IReadOnlyList<Milestone> Open)? _milestones;

    // The board's open milestones, read only where an issue may be a release, and listed again once the
    // last list is Board:MilestonesMinutes old: a milestone a story wears comes with the story.
    internal async Task<IReadOnlyList<Milestone>> ReadMilestones(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(options.Board.ReleaseLabel)) return [];
        if (_milestones is { } listed && DateTimeOffset.UtcNow - listed.At < TimeSpan.FromMinutes(options.Board.MilestonesMinutes)) return listed.Open;
        var open = await board.Milestones(ct);
        _milestones = (DateTimeOffset.UtcNow, open);
        return open;
    }

    // The newest published version of each product an open milestone reads as a version of and the newest
    // page of releases names nowhere: a product idle past that page is asked for by its prefix, so the
    // milestone of a cut it already made is never read as one still to make. The answer is kept, none included,
    // until a release of the product shows among the newest: a product with no release costs one read. A read the
    // code host fails fails no pass: the product reads as having none, and is asked for again once that is old.
    internal async Task<IReadOnlyDictionary<string, string>> ReadNewest(IReadOnlyList<Release> releases, IReadOnlyList<Milestone> milestones, CancellationToken ct = default)
    {
        var newest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (product, prefix) in Prefixes())
        {
            var start = $"{prefix}v";
            if (releases.Any(r => r.Tag.StartsWith(start, StringComparison.Ordinal)))
            {
                _newest.TryRemove(product, out _);
                continue;
            }
            if (!milestones.Any(m => Jobs.ReleaseVersion.Titled(prefix, m.Title) is not null)) continue;
            if (!_newest.TryGetValue(product, out var known) || known.Failed && DateTimeOffset.UtcNow - known.At > AboveFresh)
            {
                try
                {
                    known = (await repos.Default.LatestRelease(start, ct) is { } last ? Jobs.ReleaseVersion.Read(last.Tag[start.Length..]) : null, false, DateTimeOffset.UtcNow);
                }
                catch (ProviderException)
                {
                    known = (null, true, DateTimeOffset.UtcNow);
                }
                _newest[product] = known;
            }
            if (known.Version is not null) newest[product] = known.Version;
        }
        return newest;
    }

    // What the code host answered as the newest version of each product asked for by its prefix; `Failed`: it
    // did not answer.
    readonly ConcurrentDictionary<string, (string? Version, bool Failed, DateTimeOffset At)> _newest = new(StringComparer.OrdinalIgnoreCase);

    // What the code host said of a line (`{product}/{X.Y}`): its newest version, empty for one with its branch and
    // no version, null for one the repository has neither of — which is asked again once the answer is old.
    readonly ConcurrentDictionary<string, (string? Newest, DateTimeOffset At)> _lines = new(StringComparer.OrdinalIgnoreCase);

    // The lines an open milestone names a version of, under its product's newest, that the newest page of
    // releases names nowhere: asked of the code host by the line's tags (one call, kept once found), then by its
    // branch. A fix of such a line is still to be made while later lines publish (ReleaseIssues.Passed); a
    // version of a line the repository never had is one no cut will make.
    internal async Task<IReadOnlyDictionary<string, string>> ReadLines(IReadOnlyList<Release> releases, IReadOnlyList<Milestone> milestones, IReadOnlyDictionary<string, string> newest, CancellationToken ct = default)
    {
        var lines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (milestones.Count == 0) return lines;
        var now = DateTimeOffset.UtcNow;
        foreach (var (product, prefix) in Prefixes())
        {
            var start = $"{prefix}v";
            var page = releases.Where(r => r.Tag.StartsWith(start, StringComparison.Ordinal)).Select(r => Jobs.ReleaseVersion.Read(r.Tag[start.Length..])).OfType<string>().ToList();
            var last = page.Count > 0 ? page.Aggregate((a, b) => Jobs.ReleaseVersion.Compare(a, b) >= 0 ? a : b) : newest.GetValueOrDefault(product);
            if (last is null) continue;
            foreach (var version in milestones.Where(m => m.Open).Select(m => Jobs.ReleaseVersion.Titled(prefix, m.Title)).OfType<string>().Distinct())
            {
                var line = Jobs.ReleaseVersion.LineOf(version);
                var key = $"{product}/{line}";
                if (Jobs.ReleaseVersion.Compare(last, version) < 0 || lines.ContainsKey(key) || page.Any(v => Jobs.ReleaseVersion.LineOf(v) == line)) continue;
                if (!_lines.TryGetValue(key, out var known) || known.Newest is null && now - known.At > AboveFresh)
                {
                    known = (await ReadLine(start, Jobs.ReleaseJob.LineBranch(product.ToLowerInvariant(), version), line, ct), now);
                    _lines[key] = known;
                }
                if (known.Newest is not null) lines[key] = known.Newest;
            }
        }
        return lines;
    }

    async Task<string?> ReadLine(string start, string branch, string line, CancellationToken ct)
    {
        if (await repos.Default.NewestTag($"{start}{line}.", ct) is { } tag && Jobs.ReleaseVersion.Read(tag[start.Length..]) is { } version) return version;
        try
        {
            await repos.Default.Head(branch, ct);
            return "";
        }
        catch (ProviderException e) when (e.Status == 404)
        {
            return null;
        }
    }

    // Whether the milestone's title names a fix of a line (`X.Y.Z`, Z above 0) of a product a Release worker cuts.
    bool NamesFix(Milestone? milestone)
    {
        return milestone is { Open: true } && Prefixes().Values.Any(prefix => Jobs.ReleaseVersion.Titled(prefix, milestone.Title) is { } version && !Jobs.ReleaseVersion.OpensLine(version));
    }

    IReadOnlyDictionary<string, string> Prefixes()
    {
        return ReleaseIssues.PrefixesOf(options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)));
    }

    // The tags whose version's short title was asked for and found not walked: asked once.
    readonly HashSet<string> _shortAsked = [];

    // A tag is walked, too, once its release issue says the walk stamped it — the one whose walk named the
    // tag, whatever it wears since — and an open one of its version answers by that word alone. With none open, the milestone of its version closed under its short
    // title (`X.Y` for `X.Y.0`) is asked for, once a tag: a pair closed after its walk reads so.
    async Task<bool> Stamped(string product, string tag, IReadOnlyList<Issue> issues, IReadOnlySet<int> stamped, CancellationToken ct)
    {
        if (options.Board.ReleaseLabel is not { Length: > 0 } label) return false;
        if (Prefixes().FirstOrDefault(p => p.Key.Equals(product, StringComparison.OrdinalIgnoreCase)) is not { Key: { } name, Value: { } prefix }) return false;
        if (Jobs.ReleaseVersion.Titled(prefix, tag) is not { } version) return false;
        var products = ReleaseIssues.Products(options);
        var asking = issues.Where(i => i.Has(label) && string.Equals(ReleaseIssues.ProductOf(i.Labels, products), name, StringComparison.OrdinalIgnoreCase)
            && Jobs.ReleaseVersion.Titled(prefix, i.Milestone?.Title) == version).ToList();
        if (stamped.Any(n => _stamped.GetValueOrDefault(n).Tag == tag) || asking.Any(i => stamped.Contains(i.Number))) return true;
        if (asking.Count > 0) return false;
        return Jobs.ReleaseVersion.ShortTitle(prefix, version) is { } title && _shortAsked.Add(tag) && await Walked(title, ct);
    }

    // A closed milestone says its version was walked where the walk's own word does, on a release issue
    // that wore it, or where no release issue ever wore it: a person may close one before the walk.
    async Task<bool> Walked(string title, CancellationToken ct)
    {
        if (options.Board.ReleaseLabel is not { Length: > 0 } label) return await board.VersionClosed(title, ct);
        if (await board.Version(title, ct) is not { Open: false } closed) return false;
        var wore = await board.Wearing(closed.Number, label, ct);
        var login = wore.Count == 0 ? "" : await repos.Default.Login(ct);
        foreach (var release in wore)
        {
            if ((await board.Comments(release.Number, ct)).Any(c => _markers.Says(c, Markers.ReleaseStamped, login))) return true;
        }
        return wore.Count == 0;
    }

    // How many closed issues in a row a tree is followed through.
    const int AboveMost = 6;

    // A release is shipped once its version is closed on the board; the ones known shipped are
    // not asked again, so a pass costs a call only while a new release waits for its walk. A product's
    // releases are read newest first down to the first one shipped, and the oldest above it is the one
    // to ship: a line's patch published before a later version is walked before it, not skipped, and a walk
    // that died is taken up again before the release that came after it. What stands under a shipped one is
    // never gone back for. With no release of the product found shipped there is no telling where its walks
    // stopped: only the newest is walked, and the older ones are held as shipped from then on.
    static readonly ConcurrentDictionary<string, bool> Shipped = new();

    // How many times this harness started each release's walk (ShipJob). One started WalksMost times and still not
    // shipped is given up for the life of the process: the releases after it are walked, and the plan says it.
    static readonly ConcurrentDictionary<string, int> Walks = new();

    internal const int WalksMost = 3;

    public static void Walking(string tag)
    {
        Walks.AddOrUpdate(tag, 1, (_, tries) => tries + 1);
    }

    // Per release to walk, the older ones of its product given up: nothing reads under a shipped release, so the
    // walk that goes past them ends theirs with its own (ShipJob), and none is left unwalked unseen.
    static readonly ConcurrentDictionary<string, IReadOnlyList<string>> Overtaken = new();

    internal static void Overtakes(string tag, IReadOnlyList<string> older)
    {
        Overtaken[tag] = older;
    }

    // The releases given up that this one's walk went past, handed over once.
    public static IReadOnlyList<string> OvertakenBy(string tag)
    {
        return Overtaken.TryRemove(tag, out var older) ? older : [];
    }

    // Whether a release of the product published after the merge shipped it. A fix of a line (third number above
    // 0) is cut from its line's branch and ships only what its tag holds: one published since says nothing of a
    // merge it does not hold, and the releases before it are asked. Tags are asked only where the repository has
    // a line's work (RepositorySet.Lined).
    async Task<bool> ShippedSince(Merge merge, Release newest, IReadOnlyList<Release> releases, string prefix, IRepository repo, CancellationToken ct)
    {
        if (newest.PublishedAt <= merge.At) return false;
        if (!repos.Lined) return true;
        foreach (var release in releases.Where(r => r.Tag.StartsWith(prefix, StringComparison.Ordinal) && r.PublishedAt > merge.At).Prepend(newest).DistinctBy(r => r.Tag))
        {
            if (Jobs.ReleaseVersion.Read(release.Tag[prefix.Length..]) is not { } version || Jobs.ReleaseVersion.OpensLine(version)) return true;
            if (await repo.Holds(release.Tag, merge.Sha, ct)) return true;
        }
        return false;
    }

    // The newest page of releases answers first; a product idle past it is asked for by its prefix. In the default
    // repository, whose page that is, the answer is kept, none included, until a release of the prefix shows on the
    // page. A read the code host fails fails no pass: it is answered as failed, with none, and is asked again once
    // that is old.
    async Task<(Release? Last, bool Failed)> Newest(IReadOnlyList<Release> releases, string prefix, IRepository repo, CancellationToken ct)
    {
        if (releases.FirstOrDefault(r => r.Tag.StartsWith(prefix, StringComparison.Ordinal)) is { } shown)
        {
            _idle.TryRemove(prefix, out _);
            return (shown, false);
        }
        var kept = repo == repos.Default;
        if (!kept || !_idle.TryGetValue(prefix, out var known) || known.Failed && DateTimeOffset.UtcNow - known.At > AboveFresh)
        {
            try
            {
                known = (await repo.LatestRelease(prefix, ct), false, DateTimeOffset.UtcNow);
            }
            catch (ProviderException)
            {
                known = (null, true, DateTimeOffset.UtcNow);
            }
            if (kept) _idle[prefix] = known;
        }
        return (known.Last, known.Failed);
    }

    readonly ConcurrentDictionary<string, (Release? Last, bool Failed, DateTimeOffset At)> _idle = new();

    // `walking`: the tags whose walk is under way, never given up meanwhile. `givenUp` takes each one that is.
    // `issues` and `stamped`: the open issues and the release issues a walk stamped, by which a tag reads as walked
    // where a release issue published it (Stamped).
    internal async Task<Dictionary<string, string>> ReadUnshipped(IReadOnlyList<Release> releases, CancellationToken ct, IReadOnlySet<string>? walking = null, List<string>? givenUp = null,
        IReadOnlyList<Issue>? issues = null, IReadOnlySet<int>? stamped = null)
    {
        var result = new Dictionary<string, string>();
        // A check ships nothing and a release of another repository publishes there: neither has a tag here to ask for.
        foreach (var worker in options.Releases.Where(r => r.Product is not null && r.Repository is null && (r.Workflow is not null || r.Ships)).DistinctBy(r => r.Product!.ToLowerInvariant()))
        {
            var product = worker.Product!.ToLowerInvariant();
            var prefix = $"{worker.TagPrefixOf(product)}v";
            var own = releases.Where(r => r.Tag.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            if ((await Newest(releases, prefix, repos.Default, ct)).Last is { } idle && own.Count == 0) own.Add(idle);
            var unshipped = new List<string>();
            var floor = false;
            foreach (var release in own)
            {
                if (Shipped.ContainsKey(release.Tag) || await Walked(release.Tag, ct) || await Stamped(product, release.Tag, issues ?? [], stamped ?? new HashSet<int>(), ct))
                {
                    Shipped[release.Tag] = true;
                    floor = true;
                    break;
                }
                unshipped.Add(release.Tag);
            }
            if (!floor)
            {
                foreach (var old in unshipped.Skip(1)) Shipped[old] = true;
                unshipped = [.. unshipped.Take(1)];
            }
            unshipped.Reverse();
            var next = unshipped.FindIndex(tag => walking?.Contains(tag) == true || Walks.GetValueOrDefault(tag) < WalksMost);
            givenUp?.AddRange(next < 0 ? unshipped : unshipped.Take(next));
            if (next >= 0) result[product] = unshipped[next];
            if (next > 0) Overtakes(unshipped[next], [.. unshipped.Take(next)]);
        }
        return result;
    }

    // The lines' branches and what the default branch is owed for them (ReadOwesMain). A read the code host fails
    // fails no pass, and is not read as nothing owed: `unread` takes its note, the last answer stands, and what
    // depends on it is held (BoardSnapshot.OwesUnread).
    internal async Task<(IReadOnlyList<string> Lines, IReadOnlyDictionary<int, string> Owes, bool Unread)> ReadOwes(IReadOnlyList<Issue> issues, List<string> unread, CancellationToken ct = default)
    {
        try
        {
            var lines = await ReadLineBranches(ct);
            return (lines, _owes = await ReadOwesMain(issues, lines, ct), false);
        }
        catch (ProviderException e)
        {
            unread.Add($"what the default branch is owed of the lines' fixes could not be read ({e.Message.Split('\n')[0]}): no release that opens a line is cut, and no story is read as merged or as not, until it is");
            return (_lineBranches?.Names ?? [], _owes, true);
        }
    }

    IReadOnlyDictionary<int, string> _owes = new Dictionary<int, string>();

    // The stories whose merge into a line's branch the default branch is still owed (Carries.Debts), each with
    // that branch, whatever became of the story: the debt is the merge's, and a story closed, split or landed
    // still owes it. One that wears `no-carry` owes nothing. Lines are cut only where release issues are: with
    // no release label, or no line's branch on the code host, nothing is read.
    internal async Task<IReadOnlyDictionary<int, string>> ReadOwesMain(IReadOnlyList<Issue> issues, IReadOnlyList<string> lineBranches, CancellationToken ct = default)
    {
        var owes = new Dictionary<int, string>();
        if (string.IsNullOrWhiteSpace(options.Board.ReleaseLabel) || lineBranches.Count == 0) return owes;
        repos.Lines();
        var open = issues.ToDictionary(i => i.Number);
        foreach (var (story, line, _) in await Jobs.Carries.Debts(repos, board, _markers, options.Names(), ct))
        {
            // The label is read on every pass, a closed story's too: taken off, the debt is owed again.
            if (open.TryGetValue(story, out var issue) ? issue.Has(Labels.NoCarry) : (await board.Labels(story, ct)).Contains(Labels.NoCarry)) continue;
            // Of the lines a story owes, the earliest of a product holds every release a later one would.
            if (!owes.TryGetValue(story, out var held) || Earlier(line, held)) owes[story] = line;
        }
        return owes;
    }

    // Those of the stories that owe the default branch a fix whose work is whole on their line (Carries.Whole). One the
    // code host fails to answer for is not read as whole: its release waits a pass.
    internal async Task<IReadOnlyDictionary<int, string>> ReadWhole(IReadOnlyList<Issue> issues, IReadOnlyDictionary<int, string> owes, CancellationToken ct = default)
    {
        var whole = new Dictionary<int, string>();
        foreach (var issue in issues.Where(i => owes.ContainsKey(i.Number)))
        {
            try
            {
                if (await Jobs.Carries.Whole(repos, options.Names(), issue, ct)) whole[issue.Number] = owes[issue.Number];
            }
            catch (ProviderException)
            {
            }
        }
        return whole;
    }

    static bool Earlier(string line, string than)
    {
        var (a, b) = (line.LastIndexOf('/') + 1, than.LastIndexOf('/') + 1);
        return line[..a] == than[..b] && Jobs.ReleaseVersion.Read(line[a..]) is { } x && Jobs.ReleaseVersion.Read(than[b..]) is { } y && Jobs.ReleaseVersion.LineBefore(x, y);
    }

    // The stories in Ready that wear `no-carry` over a merge into a line's branch nothing settled yet: the label
    // came after the merge, and their builder's job lands them with no seat (DevJob).
    internal async Task<IReadOnlySet<int>> ReadWaived(IReadOnlyList<Issue> issues, CancellationToken ct = default)
    {
        var waived = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(options.Board.ReleaseLabel) || !repos.Lined) return waived;
        var names = options.Names();
        foreach (var i in issues.Where(i => i.SubIssues == 0 && i.Stage == Stages.Ready && i.Has(Labels.NoCarry) && !ReleaseIssues.Is(i, options.Board.ReleaseLabel)))
        {
            if ((await Jobs.Carries.Owed(repos, board, _markers, names, i.Number, ct)).Count > 0) waived.Add(i.Number);
        }
        return waived;
    }

    // A walk this harness finished: its version is closed, and the next pass need not ask.
    public static void MarkShipped(string tag)
    {
        Shipped[tag] = true;
    }

    // A story In-Progress with no open PR and no job on it was left there by one that died: whether
    // a PR of it merged says if it was built. Only those are asked, one call each — there are few. One that
    // owes the default branch a fix its line holds is not built yet, whatever merged before.
    async Task<HashSet<int>> ReadMerged(List<Issue> issues, List<StoryPr> prs, Flight flight, IReadOnlyDictionary<int, string> owes, CancellationToken ct)
    {
        var merged = new HashSet<int>();
        foreach (var i in issues.Where(i => Stages.Building(i.Stage) && i.SubIssues == 0 && !owes.ContainsKey(i.Number) && prs.All(p => p.Story != i.Number) && !flight.DevStories.Contains(i.Number) && !ReleaseIssues.Is(i, options.Board.ReleaseLabel)))
        {
            foreach (var repo in repos.All)
            {
                if (await repo.MergeOf(i.Number, ct) is null) continue;
                merged.Add(i.Number);
                break;
            }
        }
        return merged;
    }

    // When each story held for a hand was last touched as it was found so: what ends a hold touches the story.
    readonly Dictionary<int, DateTimeOffset?> _handHeld = [];

    // The `stalled` stories an analysis would take but for a hold said on the thread. One found held is not
    // asked again until something touches it: it may wait for days, and each ask is a few calls.
    async Task<HashSet<int>> ReadHandHeld(List<Issue> issues, CancellationToken ct)
    {
        var held = new HashSet<int>();
        foreach (var i in issues.Where(i => i.Has(Labels.Stalled) && Stages.Stalls(i.Stage) && !Labels.NotAnalyzed.Any(i.Has)))
        {
            if (i.TouchedAt is { } at && _handHeld.GetValueOrDefault(i.Number) == at
                || await board.HeldForHand(i.Number, _markers, await repos.Default.Login(ct), ct)) held.Add(i.Number);
        }
        _handHeld.Clear();
        foreach (var i in issues.Where(i => held.Contains(i.Number))) _handHeld[i.Number] = i.TouchedAt;
        return held;
    }

    // A release that took a merge keeps it: a blocker found released is not asked again while it stays Merged.
    readonly HashSet<int> _released = [];

    // A blocker merged in a pinned repository lands for what waits on it once a release of that
    // repository holds the merge, not once the default branch's pin does: the dependent is often the
    // adaptation the pin cannot move without, and its PR moves the pin. Only the Merged blockers some
    // story still names, routed to a pinned repository, are asked — a call or two each, and there are few.
    internal async Task<HashSet<int>> ReadAwaitingRelease(IReadOnlyList<Issue> issues, CancellationToken ct = default)
    {
        var merged = issues.Where(i => i.Stage == Stages.Merged && repos.IsPinned(i.Labels)).Select(i => i.Number).ToHashSet();
        _released.IntersectWith(merged);
        var awaiting = new HashSet<int>();
        foreach (var blocker in issues.SelectMany(i => i.OpenBlockers).Distinct())
        {
            if (!merged.Contains(blocker) || _released.Contains(blocker)) continue;
            if (await repos.AwaitsRelease(blocker, ct)) awaiting.Add(blocker);
            else _released.Add(blocker);
        }
        return awaiting;
    }

    // A pin that holds a merge keeps it: a story found pinned is not asked again while it stays Merged.
    readonly HashSet<int> _pinned = [];

    // A release is cut from the default branch: a story of its scope merged in a pinned repository is in it once
    // that branch's pin holds the merge, not once a release of that repository does. Asked while a release issue
    // is open, of the Merged stories routed to a pinned repository — a call or two each, and there are few. A story
    // the code host does not answer for awaits its pin on this pass, and `unread` takes its note.
    internal async Task<HashSet<int>> ReadAwaitingPin(IReadOnlyList<Issue> issues, CancellationToken ct = default, List<string>? unread = null)
    {
        var awaiting = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(options.Board.ReleaseLabel) || !issues.Any(i => ReleaseIssues.Is(i, options.Board.ReleaseLabel))) return awaiting;
        var merged = issues.Where(i => i.Stage == Stages.Merged && repos.IsPinned(i.Labels)).Select(i => i.Number).ToHashSet();
        _pinned.IntersectWith(merged);
        foreach (var story in merged.Where(s => !_pinned.Contains(s)).Order())
        {
            try
            {
                if (await repos.AwaitsPin(story, ct)) awaiting.Add(story);
                else _pinned.Add(story);
            }
            catch (ProviderException e)
            {
                awaiting.Add(story);
                unread?.Add($"#{story}: whether the default branch's pin holds its merge could not be read ({e.Message.Split('\n')[0]}): the releases that wait for it are held");
            }
        }
        return awaiting;
    }

    // The story's open PR, read now in every repository from the whole list (the search index lags
    // the minute a PR opens), as `owner/name PR #n`; null when it has none.
    public async Task<string?> OpenPrOf(int story, CancellationToken ct = default)
    {
        foreach (var repo in repos.All)
        {
            foreach (var pr in await repo.OpenPrs(ct))
            {
                if (IsCrews(pr, repo) && _names.StoryOf(pr.Title, pr.Head) == story) return $"{repo.Name} PR #{pr.Number}";
            }
        }
        return null;
    }

    // The open PR of a red's own, proved before its two hours revert anything: among those read, any whose head no verdict
    // stands red at (the gate's; its CI's where the harness gates nothing), a conflict with its base
    // included. The revert the harness opened is none while its head is the one it pushed (Markers.Revert).
    StoryPr? AwaitedOf(int red, IEnumerable<StoryPr> prs, IReadOnlyList<StoryComment> comments, string login)
    {
        return prs.FirstOrDefault(p => p.Story == red
            && (options.Gate && repos.Gates(p.Repo) ? p.Gate : p.Ci) != CiState.Red
            && !comments.Any(c => _markers.Says(c, Markers.Revert(p.Sha), login)));
    }

    // The same PR read now, for the job that halves or reverts, named as a person reads it; null with none.
    internal async Task<string?> AwaitedNow(int red, CancellationToken ct = default)
    {
        var prs = new List<StoryPr>();
        // main's head only tells a head that waits on it from an ungated one: neither is red.
        foreach (var repo in repos.All) prs.AddRange(await ReadPrs(repo, "", ct, only: red));
        return prs.Count > 0 && AwaitedOf(red, prs, await board.Comments(red, ct), await repos.Default.Login(ct)) is { } pr ? Named(pr) : null;
    }

    // `PR #n`, after its repository's short name when it is not the default one.
    string Named(StoryPr pr)
    {
        return repos.IsDefault(pr.Repo) ? $"PR #{pr.Number}" : $"{pr.Repo.Split('/')[^1]} PR #{pr.Number}";
    }

    bool Release(string workflow)
    {
        return options.Releases.Any(r => r.Workflow == workflow);
    }

    // A pin's PR (PinOptions.Branch) names no story: it goes to bumps, read only
    // where the gate judges. Any other PR of the crew that names no story goes to
    // unlinked. Only, when given, is the one story whose PRs are read.
    internal async Task<List<StoryPr>> ReadPrs(IRepository repo, string main, CancellationToken ct, List<PinBump>? bumps = null, int? only = null,
        List<UnlinkedPr>? unlinked = null, List<(int Pr, string Repository)>? orphans = null)
    {
        var home = repo == repos.Default;
        var gated = options.Gate && repos.Gates(repo.Name);
        var result = new List<StoryPr>();
        CiFailure? mains = null;
        var mainRead = false;
        // A gated head's `waits` is of its own repository's main.
        string? gatedOn = null;
        var open = await repo.OpenPrs(ct);
        if (home && orphans is not null)
        {
            orphans.AddRange(open.Where(o => o.Base.Length > 0 && IsCrews(o, repo) && repos.BumpOf(o.Base) is not null && open.All(p => p.Head != o.Base))
                .Select(o => (o.Number, repos.BumpOf(o.Base)!.Value.Repository)));
        }
        foreach (var gone in FailureByPr.Keys.Where(k => k.Repo == repo.Name && open.All(p => p.Number != k.Pr)))
        {
            FailureByPr.TryRemove(gone, out _);
        }
        foreach (var pr in open)
        {
            if (!IsCrews(pr, repo)) continue;
            if (_names.StoryOf(pr.Title, pr.Head) is not { } story)
            {
                var pin = repos.BumpOf(pr.Head);
                if (pin is null)
                {
                    unlinked?.Add(new UnlinkedPr(repo.Name, pr.Number, pr.Title, pr.Head, pr.CreatedAt, Markers.UnlinkedPrSaid(await Bodies(repo, pr, ct))));
                }
                else if (bumps is not null && home && options.Gate && pin is { } bump)
                {
                    var waits = bump.Pin.Lands is { End.Length: > 0 } window && !Workers.Conditions.IsOpen(window, DateTimeOffset.UtcNow);
                    var released = waits ? Jobs.PinBumps.StoryOf((await repo.Pr(pr.Number, ct)).Body, _names.Key) : null;
                    var said = await Bodies(repo, pr, ct);
                    bumps.Add(new PinBump(pr.Number, pr.Sha, bump.Version, Jobs.PinBumps.Standing(options, Markers.GateAt(said, pr.Sha, main), said, pr.Sha), pr.Ci == CiState.Conflict, waits, released)
                    {
                        Repository = bump.Repository,
                        Based = open.Any(o => o.Base == pr.Head),
                        Held = Markers.PinHeldAt(said, pr.Sha),
                        HeldSince = Markers.PinHeldSince(said),
                        Clash = Markers.PinClashAt(said, pr.Sha),
                    });
                }
                continue;
            }
            if (only is { } one && story != one) continue;
            // A red the CI decides (no gate judges this repository) that main's own newest CI shares is no round.
            var shared = false;
            if (pr.Ci == CiState.Red && !gated)
            {
                if (!mainRead)
                {
                    mains = await repo.MainFailure(ct);
                    mainRead = true;
                }
                shared = mains is not null && (await FailureOf(repo, pr, ct))?.SharedWith(mains) == true;
            }
            else
            {
                FailureByPr.TryRemove((pr.Repo, pr.Number), out _);
            }
            // A gated repository's heads always need their threads (the gate's verdict lives there);
            // another's head only once its own CI is green.
            var bodies = home || gated || pr.Ci == CiState.Green ? await Bodies(repo, pr, ct) : [];
            var gate = gated ? Markers.GateAt(bodies, pr.Sha, gatedOn ??= home ? main : await repo.Head(repo.DefaultBranch, ct)) : null;
            var green = gate == CiState.Green || (gate is null && pr.Ci == CiState.Green);
            var read = home || gated ? _markers.ReviewAt(bodies, pr.Sha) : null;
            var word = green ? read ?? _markers.ReviewAt(bodies, pr.Sha) : null;
            var queued = gated && (pr.Base.Length == 0 || pr.Base == repo.DefaultBranch);
            var selecting = gate == CiState.Green && Markers.SelectedAt(bodies, pr.Sha) is { State: CiState.Pending } owed && owed.Until > DateTimeOffset.UtcNow;
            result.Add(new StoryPr(story, pr.Number, pr.Sha, pr.Ci, pr.Repo, word, gate, pr.GreenAt, shared, queued, read == "approved", selecting));
        }
        return result;
    }

    // What a red head's CI failed is read once while it stays red (a run again turns it pending
    // first), one entry per open PR.
    static readonly ConcurrentDictionary<(string Repo, int Pr), (string Sha, CiFailure? Failure)> FailureByPr = new();

    static async Task<CiFailure?> FailureOf(IRepository repo, OpenPr pr, CancellationToken ct)
    {
        if (FailureByPr.TryGetValue((pr.Repo, pr.Number), out var hit) && hit.Sha == pr.Sha) return hit.Failure;
        var failure = await repo.Failure(pr.Sha, ct);
        FailureByPr[(pr.Repo, pr.Number)] = (pr.Sha, failure);
        return failure;
    }

    internal static bool OwnsHead(string headRepo, string repoName)
    {
        return string.Equals(headRepo, repoName, StringComparison.OrdinalIgnoreCase);
    }

    // A PR is the crew's only when its head lives in this repository (a fork's branch name is the
    // fork's to choose) and, where the repository lists its authors, one of them opened it.
    internal static bool IsCrews(OpenPr pr, string repoName, IReadOnlyCollection<string> authors)
    {
        if (!OwnsHead(pr.HeadRepo, repoName)) return false;
        return authors.Count == 0 || authors.Contains(pr.Author, StringComparer.OrdinalIgnoreCase);
    }

    bool IsCrews(OpenPr pr, IRepository repo)
    {
        return IsCrews(pr, repo.Name, repos.OptionsOf(repo).Authors);
    }

    // A PR's thread only changes when the PR does: it is read again only when its updatedAt moves,
    // or every pass would cost two calls per open PR.
    static readonly ConcurrentDictionary<(string Repo, int Pr), (string UpdatedAt, List<string> Bodies)> BodiesByPr = new();

    async Task<List<string>> Bodies(IRepository repo, OpenPr pr, CancellationToken ct)
    {
        if (BodiesByPr.TryGetValue((pr.Repo, pr.Number), out var hit) && hit.UpdatedAt == pr.UpdatedAt) return hit.Bodies;
        var bodies = _markers.Bodies(await repo.Thread(pr.Number, ct), await repo.Login(ct)).ToList();
        BodiesByPr[(pr.Repo, pr.Number)] = (pr.UpdatedAt, bodies);
        return bodies;
    }

    // How long each lock label has been on its story, for the ones no job of this harness holds.
    async Task<Dictionary<(int, string), TimeSpan>> ReadLockAges(List<Issue> issues, Flight flight, DateTimeOffset now, CancellationToken ct)
    {
        var ages = new Dictionary<(int, string), TimeSpan>();
        foreach (var i in issues)
        {
            var labels = new List<string>();
            if (i.Has(Labels.Claimed) && !flight.DevStories.Contains(i.Number)) labels.Add(Labels.Claimed);
            if (i.Has(Labels.Review)) labels.Add(Labels.Review);
            if (i.Has(Labels.Analyzing) && !flight.AnalyzeStories.Contains(i.Number)) labels.Add(Labels.Analyzing);
            if (labels.Count == 0) continue;
            foreach (var (label, at) in await board.LabeledAt(i.Number, labels, ct)) ages[(i.Number, label)] = now - at;
        }
        return ages;
    }

    // A red-main story in Ready with a merge waits until a gate of main judges a head that holds it:
    // the newest gate verdict along main is on a head that holds the merge, or none does yet (the
    // running gate's pending mark is no verdict). Only the stories with a merge cost a call or two.
    internal async Task<IReadOnlySet<int>> ReadUnjudged(IReadOnlyList<Issue> issues, IReadOnlyList<StatusMark> marks, CancellationToken ct = default)
    {
        var unjudged = new HashSet<int>();
        var judged = StatusMark.Newest(marks, Markers.GateContext)?.Sha;
        foreach (var i in issues.Where(i => i.Stage == Stages.Ready && i.Title.StartsWith(options.Texts.MainRedTitle, StringComparison.Ordinal)))
        {
            if (await StoryLanding.Of(repos, board, _markers, i.Number, ct) is not { } merge) continue;
            if (judged is null || !await repos.Default.Holds(judged, merge.Sha, ct)) unjudged.Add(i.Number);
        }
        return unjudged;
    }

    // The open red-suite stories, as two answers. Candidates: a red no hand holds, nobody cutting its
    // product, whose worker this machine runs: the product's next release job takes it from wherever the
    // board and the repository say it stands (ReleaseJob.Mend), a merged fix's twice at most by a workflow
    // since the merge. One whose fix waits for a pin is none until the default branch holds that pin
    // (RedLanding), and one blocked on anything else is none until it lifts. A Merged one with no fix on the
    // default branch is one only when a PR of it merged into another branch, which the job says
    // (RedLanding.Astray). Shipped: the product published a release after the fix merged, whatever the walk
    // of that release has or has not moved yet. Shipped is read for every product a Release worker names,
    // enabled on this machine or not, as the andon is lit (ReleaseAndon.Read). A merged fix whose product's newest
    // release could not be read is neither: it stays as it stands, and `unread` takes its note.
    // Lit, when given, takes when each open red's newest red was reported (ReleaseJob.LitAt): the andon's
    // two hours run from it. Awaited takes the open PR of its own each red has (AwaitedOf, among prs).
    internal async Task<(List<ReleaseCandidate> Candidates, HashSet<int> Shipped)> ReadRedFixes(List<Issue> issues, Flight flight, IReadOnlyList<Release> releases, CancellationToken ct, DateTimeOffset? at = null, Dictionary<int, DateTimeOffset>? lit = null,
        IReadOnlyList<StoryPr>? prs = null, Dictionary<int, string>? awaited = null, List<string>? unread = null)
    {
        var result = new List<ReleaseCandidate>();
        var shipped = new HashSet<int>();
        var named = options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase) && w.Product is not null).ToList();
        // A merged fix first: its product ships soonest.
        foreach (var i in issues.Where(i => i.Stage is not (Stages.Released or Stages.Qa or Stages.Closed)).OrderBy(i => i.Stage == Stages.Merged ? 0 : 1))
        {
            var ofTitle = named.Where(r => i.Title == HarnessTexts.Fill(options.Texts.SuiteRedTitle, ("product", r.Product!))).ToList();
            var release = ofTitle.FirstOrDefault(r => r.Enabled) ?? ofTitle.FirstOrDefault();
            if (release?.ReleaseKey is not { } wf) continue;
            var takes = release.Enabled && !flight.ReleaseWorkflows.Contains(wf) && !i.Has(Labels.Hand) && result.All(c => c.Workflow != wf);
            if (i.Stage == Stages.Merged)
            {
                var home = release.Repository is { } house ? repos.Of(house) : null;
                if ((home is null ? await StoryLanding.Of(repos, board, _markers, i.Number, ct) : await home.MergeOf(i.Number, ct)) is not { } merge)
                {
                    if (!takes) continue;
                    var landing = await Landing(i, null, release);
                    if (landing.Fix is { } carried) result.Add(new ReleaseCandidate(i.Number, wf, carried.Sha));
                    else if (landing.Astray is not null) result.Add(new ReleaseCandidate(i.Number, wf, null));
                    continue;
                }
                var product = release.Product!;
                // A release of another repository publishes there, under its own tags.
                var prefix = $"{release.TagPrefixOf(product)}v";
                // A check has no tag to ask for.
                var publishes = release.Repository is { } other ? repos.Of(other) : repos.Default;
                var (newest, failed) = release.Workflow is null && !release.Ships ? default
                    : await Newest(release.Repository is null ? releases : [], prefix, publishes, ct);
                if (failed)
                {
                    unread?.Add($"#{i.Number}: whether {product} published since its fix merged could not be read: it stays as it stands until it is");
                    continue;
                }
                if (newest is not null && await ShippedSince(merge, newest, release.Repository is null ? releases : [], prefix, publishes, ct))
                {
                    shipped.Add(i.Number);
                    continue;
                }
                if (!takes) continue;
                // A worker that presses nothing has no runs to count.
                if (release.Workflow is not null && await repos.Default.RunsSince(wf, merge.At, ct) >= 2) continue;
                result.Add(new ReleaseCandidate(i.Number, wf, merge.Sha));
                continue;
            }
            var login = await repos.Default.Login(ct);
            var comments = await board.Comments(i.Number, ct);
            var since = Jobs.ReleaseJob.LitAt(comments, i.CreatedAt, c => _markers.Wrote(c, login));
            if (since is { } litAt) lit?.TryAdd(i.Number, litAt);
            if (AwaitedOf(i.Number, prs ?? [], comments, login) is { } own) awaited?.TryAdd(i.Number, Named(own));
            if (!takes || i.Has(Labels.Ruling) || i.Has(Labels.Unwalkable)) continue;
            var fix = await Landing(i, comments, release);
            if (fix.Waits || fix.Fix is null && i.Has(Labels.Blocked)) continue;
            result.Add(new ReleaseCandidate(i.Number, wf, fix.Fix?.Sha));
        }
        return (result, shipped);

        async Task<RedLanding> Landing(Issue i, IReadOnlyList<StoryComment>? comments, WorkerOptions release)
        {
            comments ??= await board.Comments(i.Number, ct);
            var login = await repos.Default.Login(ct);
            var since = Jobs.ReleaseJob.LitAt(comments, i.CreatedAt, c => _markers.Wrote(c, login)) ?? DateTimeOffset.MinValue;
            return await RedLanding.Of(repos, board, _markers, i.Number, comments, since, login, ct, release.Repository is { } named ? repos.Of(named) : null);
        }
    }
}
