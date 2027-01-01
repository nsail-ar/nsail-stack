// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Planning;

// A release asked by an issue: an open issue wearing the release label (BoardOptions.ReleaseLabel) and
// the label of exactly one product (Harness:Products). The milestone is the plan and the membership, the
// issue the act and its state: it is no story, its analysis takes it in Analyze and nothing else does but
// its product's release job, once it is armed — it stands in Ready under no hold — and its scope is
// resolved. The job moves it to In-Progress when its cut starts, where it is still that job's alone while
// the release runs: until it publishes or is held. Published (Markers.ReleasePublished, the one thing
// that says so), it waits open where stories are walked (Stages.Qa), never cut again, and the keeper
// that closes an epic closes it once its version is walked (Walked).
// The version is the one its milestone's title names for its product: `{the product's tag prefix}vX.Y.Z`,
// or `...vX.Y` for its `.0`. With no milestone it is a preview: it cuts the default branch as it is,
// numbered as a day's cut is. Among a product's issues the lower version publishes first, and of two
// previews the older issue.
// The scope is the open issues that wear its milestone — never itself, another release issue or a red —
// and every story that blocks it. A story is resolved when it is closed or has landed (Stages.Landed; in
// a pinned repository, once a release of it holds the merge), one with stories of its own when each of
// them is, a sub-issue the board does not read (another repository's) when it closes, and another
// release when it publishes. What hangs from a release issue is the reds its own cut files, which are no
// scope. A fix (`X.Y.Z`, Z above 0) ships what its line's branch holds: a story whose work is whole there
// and owes the default branch only its carry (WholeOnLine) is resolved for that fix's cut, and is Released
// once the carry lands, where the version was walked by then (Carried). Not where the product's releases are
// walked build by build: what is walked there has landed.
// The release of a story (ReleaseOf) is the one of the milestone it wears, else of the nearest ancestor
// that wears one, open or closed: a story keeps its epic and wears its milestone. Only a milestone whose
// title reads as a version of a product places a story: any other — a sprint's, a draft titled `1.0` —
// is nobody's release, and the walk passes over it.
// While the label is set, no builder takes a story an epic above it is blocked for: by a blocker of that
// epic not yet resolved — a release that blocks counts once its cut started. A blocker of a release
// issue holds its cut alone, which is of the default branch whole, whatever is built meanwhile — but
// another release issue, which holds the building of its milestone's stories too until that release has
// cut its branch. And a story standing in a version's milestone waits for every open milestone of the
// same product that opens an earlier line (`X.Y.0`) and whose release has not started its cut nor
// published, the one nobody created a release issue for included. The `blocked` label says nothing here: only the links
// do. What is held is a story's start: a round on its open PR goes on, and so does a red's fix, whatever
// it hangs from.
public sealed class ReleaseIssues(IReadOnlyList<Issue> issues, string? label, IReadOnlyDictionary<string, IReadOnlyCollection<string>> products, IReadOnlySet<int> awaitingRelease, Func<Issue, bool> red)
{
    readonly Dictionary<int, Issue> _byNumber = issues.ToDictionary(i => i.Number);
    ILookup<int, Issue>? _children;
    ILookup<int, Issue>? _wearing;

    // The parent of each closed issue an open story hangs from, where the board says one
    // (SnapshotReader.ReadAbove): a closed issue is in no read of the open ones, and the tree goes on through it.
    public IReadOnlyDictionary<int, int> Above { get; init; } = new Dictionary<int, int>();

    // The open stories under each open issue, with no open one between them.
    ILookup<int, Issue> Children => _children ??= issues.Select(i => (Issue: i, Over: Over(i))).Where(p => p.Over is not null).ToLookup(p => p.Over!.Number, p => p.Issue);

    // The open issue the story hangs from, through the closed ones between them; null with none.
    Issue? Over(Issue story)
    {
        var seen = new HashSet<int> { story.Number };
        for (var at = story.Parent; at != 0 && seen.Add(at); at = Above.GetValueOrDefault(at))
        {
            if (_byNumber.TryGetValue(at, out var open)) return open;
        }
        return null;
    }

    // The milestone each closed issue above an open story wears, where it wears one (SnapshotReader.ReadWorn).
    public IReadOnlyDictionary<int, Milestone> Worn { get; init; } = new Dictionary<int, Milestone>();

    // The release issues that published and are still open while their stories are walked
    // (SnapshotReader.ReadPublished): each counts as published wherever a closed one did.
    public IReadOnlySet<int> Published { get; init; } = new HashSet<int>();

    // The scope each armed release issue in Ready counts as read (SnapshotReader.ReadAnalyzed, Counted).
    public IReadOnlyDictionary<int, IReadOnlySet<int>> Analyzed { get; init; } = new Dictionary<int, IReadOnlySet<int>>();

    // The press each release issue In-Progress waits on (SnapshotReader.ReadDispatched), read at `Now`.
    public IReadOnlyDictionary<int, ReleaseDispatch> Dispatched { get; init; } = new Dictionary<int, ReleaseDispatch>();

    // The release issues that say they published and still stand In-Progress: what follows that word is
    // still to do (SnapshotReader.Unsettled).
    public IReadOnlySet<int> Unsettled { get; init; } = new HashSet<int>();

    // The release issues walked build by build whose product has no Ring configured here: another harness's.
    public IReadOnlySet<int> WalkedElsewhere { get; init; } = new HashSet<int>();

    public DateTimeOffset Now { get; init; } = DateTimeOffset.UtcNow;

    // The stories a job of the fleet runs now: the ones whose lock a harness renewed within the lapse
    // (Markers.ClaimLapse). A lock left longer is no job's, whether or not a sweep took it off yet.
    public IReadOnlySet<int> Live { get; init; } = new HashSet<int>();

    // How the releases of each product are walked before their version, by its name (ProductOptions.Ring): one that
    // is not here publishes its version at its cut.
    public IReadOnlyDictionary<string, RingOptions> Rings { get; init; } = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase);

    // Where each open release issue of those products stands between its first build and its version (ReleaseRun).
    public IReadOnlyDictionary<int, ReleaseRun> Runs { get; init; } = new Dictionary<int, ReleaseRun>();

    public static IReadOnlyDictionary<string, RingOptions> RingsOf(HarnessOptions options)
    {
        var rings = new Dictionary<string, RingOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var product in Products(options).Keys)
        {
            if (options.RingOf(product) is { } ring) rings[product] = ring;
        }
        return rings;
    }

    // The release's run, once it published a build that waits for its walk; null for any other.
    public ReleaseRun? Walking(Issue release)
    {
        return Runs.TryGetValue(release.Number, out var run) && run is { Last: not null, Published: false } ? run : null;
    }

    // Whether the release has cut its branch: what a later version holds is built on the default one from there on.
    bool HasCut(Issue release)
    {
        return release.Stage == Stages.InProgress || Published.Contains(release.Number) || Walking(release) is not null;
    }

    // The stories the release's walk is made of: each open one of its scope, and for one that has parts its open parts,
    // and itself where a build carries work of its own.
    IReadOnlyList<Issue> Leaves(Issue release)
    {
        var leaves = new SortedDictionary<int, Issue>();
        var seen = new HashSet<int>();
        void Add(Issue story)
        {
            if (!seen.Add(story.Number) || IsRelease(story) || red(story)) return;
            if (story.SubIssues == 0 || Walking(release)?.Shipped.Contains(story.Number) == true) leaves[story.Number] = story;
            foreach (var part in Children[story.Number].Where(c => !Elsewhere(c, release.Milestone!.Number))) Add(part);
        }
        foreach (var story in Scope(release)) Add(story);
        return [.. leaves.Values];
    }

    // The stories of a release that has published a build whose work landed after it: the next build brings them.
    public IReadOnlyList<int> Reworked(Issue release)
    {
        return [.. Leaves(release).Where(s => s.Stage == Stages.Merged).Select(s => s.Number)];
    }

    // The stories a release still has to see walked at its last build. One a clone cannot prove (Labels.WalkOnTest) holds
    // no release that has one: it is walked last, where the version is.
    public IReadOnlyList<Issue> Unwalked(Issue release)
    {
        var clone = ProductOf(release.Labels, products) is { } product && Rings.TryGetValue(product, out var ring) && ring.Mode == RingMode.Own;
        return [.. Leaves(release).Concat(Lent(release)).Where(s => !(clone && s.Has(Labels.WalkOnTest)))];
    }

    // The stories its builds carry that are walked with another release, whose builds carry them too: this one waits for that walk.
    IEnumerable<Issue> Lent(Issue release)
    {
        return Runs.TryGetValue(release.Number, out var run) ? issues.Where(s => run.Shipped.Contains(s.Number) && !IsRelease(s) && !red(s) && Placed(s).Release?.Number != release.Number) : [];
    }

    // Whether all a release's last build holds is walked: what is left is to publish it as its version.
    public bool AllWalked(Issue release)
    {
        return Walking(release) is not null && Walks(release) is null && Reworked(release).Count == 0;
    }

    // What a release that has published a build waits for; null once its job has it: to be built again, from its line's
    // branch, when everything it holds landed and some of it after the build, or to publish its version (AllWalked).
    public string? Walks(Issue release)
    {
        return AfterBuild(release)?.Note;
    }

    (ReleaseWait Why, string Note)? AfterBuild(Issue release)
    {
        if (Walking(release) is not { Last: { } build }) return null;
        if (release.Milestone is null) return (ReleaseWait.Asker, $"its build `{build.Tag}` is walked by whoever asked for it, until this issue closes");
        if (build.Shipped is null) return (ReleaseWait.Ship, $"its build `{build.Tag}` waits to be walked over the board");
        if (Waits(release) is { Count: > 0 } waits) return (ReleaseWait.NextBuild, $"its build `{build.Tag}` is out, and the next one waits for {string.Join(", ", waits)}");
        if (Reworked(release).Count > 0) return null;
        return Unwalked(release) is { Count: > 0 } left ? (ReleaseWait.Walk, $"its build `{build.Tag}` waits for the walk of {string.Join(", ", left.Select(s => $"#{s.Number}"))}") : null;
    }

    // The builds whose stories are still to be put where they are walked, each with its product. A preview's are
    // nobody's: it is walked by whoever asked for it.
    public IReadOnlyList<(string Product, string Tag)> Unshipped()
    {
        return [.. issues.Where(i => IsRelease(i) && i.Milestone is not null).OrderBy(i => i.Number)
            .Select(i => (Product: ProductOf(i.Labels, products), Walking(i)?.Last)).Where(r => r is { Product: not null, Last.Shipped: null }).Select(r => (r.Product!, r.Last!.Tag))];
    }

    // The releases a ring is kept for (ReleaseRings): each at its newest build, until it publishes its version.
    public IReadOnlyList<RingDue> Ringed()
    {
        var ringed = new List<RingDue>();
        foreach (var i in issues.Where(IsRelease).OrderBy(i => i.Number))
        {
            if (Walking(i) is not { Last: { } build } run || ProductOf(i.Labels, products) is not { } product || !Rings.TryGetValue(product, out var ring) || !Prefixes.TryGetValue(product, out var prefix)) continue;
            ringed.Add(new RingDue(i, product, ring, run, build.Tag[$"{prefix}v".Length..], VersionOf(i) is { } version && !ReleaseVersion.OpensLine(version))
            {
                Stories = i.Milestone is null ? new HashSet<int>() : Leaves(i).Select(s => s.Number).ToHashSet(),
                Walked = AllWalked(i),
                ToWalk = i.Milestone is null || Unwalked(i).Any(s => s.Stage is Stages.Released or Stages.Qa),
            });
        }
        return ringed;
    }

    // Whether the release job said on the issue that its cut published.
    public static async Task<bool> SaysPublished(IBoard board, int issue, Markers markers, string login, CancellationToken ct)
    {
        return (await board.Comments(issue, ct)).Any(c => markers.Says(c, Markers.ReleasePublished, login));
    }

    // The scope the issue's last analysis recorded (Markers.ReleaseScope); null where that analysis
    // recorded none, as one by a harness that keeps no such record: an earlier one's is not read past it.
    public static IReadOnlySet<int>? Analysis(IReadOnlyList<StoryComment> comments, Markers markers, string login)
    {
        return comments.LastOrDefault(c => markers.Wrote(c, login) && Markers.ReleaseAnalyzedOf(c.Body) is not null) is { } last ? Markers.ReleaseScopeOf(last.Body) : null;
    }

    // What holds no cut and sends no release back: that scope, with every story the issue was sent back
    // for (Markers.ReleaseJoined) — that word is said as the issue leaves Ready, so whoever armed it again
    // had it before them, and no release goes back twice for the same stories, whatever its analysis
    // records. Null where Analysis is.
    public static IReadOnlySet<int>? Counted(IReadOnlyList<StoryComment> comments, Markers markers, string login)
    {
        return Analysis(comments, markers, login) is { } scope ? scope.Concat(comments.Where(c => markers.Wrote(c, login)).SelectMany(c => Markers.ReleaseJoinedOf(c.Body))).ToHashSet() : null;
    }

    // The products a Release worker of the fleet cuts from the default repository, on this machine or
    // another (PlannerOptions.ReleaseProducts): an armed issue of any other is nobody's, and is said.
    public IReadOnlyCollection<string> Cut { get; init; } = [];

    // Each product's newest published version (`X.Y.Z`), where the read holds one.
    public IReadOnlyDictionary<string, string> Newest { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // The lines' branches of the default repository as the code host lists them (BoardSnapshot.LineBranches).
    public IReadOnlyList<string> LineBranches { get; init; } = [];

    // The stories merged into a pinned repository that the default branch's pin does not hold yet
    // (BoardSnapshot.AwaitingPin): a release's cut waits for them, and nothing else does.
    public IReadOnlySet<int> AwaitingPin { get; init; } = new HashSet<int>();

    // The stories whose fix merged into a line's branch and is still owed to the default one, each with that
    // branch (BoardSnapshot.OwesMain).
    public IReadOnlyDictionary<int, string> OwesMain { get; init; } = new Dictionary<int, string>();

    // Those of them whose work is whole on that branch (BoardSnapshot.WholeOnLine).
    public IReadOnlyDictionary<int, string> WholeOnLine { get; init; } = new Dictionary<int, string>();

    // The line's branch a fix's release is cut from with its stories' carries still owed; null for any other release.
    string? LineOf(Issue release)
    {
        return VersionOf(release) is { } version && !ReleaseVersion.OpensLine(version) && ProductOf(release.Labels, products) is { } product && !Rings.ContainsKey(product)
            ? ReleaseJob.LineBranch(product.ToLowerInvariant(), version) : null;
    }

    // The stories of a fix that published and was walked while they owed the default branch their carry, now landed
    // there, each with that release, its tag and the milestone the walk stamped: no walk goes back for them
    // (ReleasePairs.Release).
    public IReadOnlyList<(int Release, int Story, string Tag, int? Milestone)> Carried()
    {
        if (label is null) return [];
        return [.. issues.Where(s => s.Stage == Stages.Merged && s.SubIssues == 0 && !IsRelease(s) && !red(s)).OrderBy(s => s.Number)
            .Select(s => (Release: ReleaseOf(s), Story: s))
            .Where(s => s.Release is { } release && LineOf(release) is not null && Published.Contains(release.Number) && Stamped.Contains(release.Number) && Tags.ContainsKey(release.Number))
            .Select(s => (s.Release!.Number, s.Story.Number, Tags[s.Release.Number], s.Story.Milestone is null ? StampedIn.TryGetValue(s.Release.Number, out var stamp) ? stamp : s.Release.Milestone?.Number : null))];
    }

    // Whether this pass could not read what the default branch is owed (BoardSnapshot.OwesUnread).
    public bool OwesUnread { get; init; }

    // The story that owes the default branch a fix made on an earlier line of the product, and that line: a
    // release that opens a later line is cut from that branch, and would publish without the fix.
    (int Story, string Line)? Lacks(Issue release, string product)
    {
        return Lacking(release, product).Select(l => ((int, string)?)l).FirstOrDefault();
    }

    // Every such story, lowest first.
    IEnumerable<(int Story, string Line)> Lacking(Issue release, string product)
    {
        if (VersionOf(release) is not { } version || !ReleaseVersion.OpensLine(version)) yield break;
        var prefix = ReleaseJob.BranchPrefix(product.ToLowerInvariant());
        foreach (var (story, branch) in OwesMain.OrderBy(o => o.Key))
        {
            if (!branch.StartsWith(prefix, StringComparison.Ordinal) || ReleaseVersion.Read(branch[prefix.Length..]) is not { } line) continue;
            if (ReleaseVersion.LineBefore(line, version)) yield return (story, ReleaseVersion.LineOf(line));
        }
    }

    // What the tags of each product a Release worker cuts from the default repository start with, before
    // `v{version}` (WorkerOptions.TagPrefixOf): a milestone titled so is that product's version.
    public IReadOnlyDictionary<string, string> Prefixes { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // The board's open milestones (IBoard.Milestones), the ones no issue wears among them.
    public IReadOnlyList<Milestone> Milestones { get; init; } = [];

    // The release issues the walk of their published tag has stamped (SnapshotReader.ReadStamped).
    public IReadOnlySet<int> Stamped { get; init; } = new HashSet<int>();

    // The milestone the walk of each stamped release gave to what shipped (Markers.ReleaseMilestone).
    public IReadOnlyDictionary<int, int> StampedIn { get; init; } = new Dictionary<int, int>();

    // The milestone each open release issue recorded at its cut (SnapshotReader.Recorded): it has its issue,
    // whatever that issue wears since.
    public IReadOnlyDictionary<int, int> Recorded { get; init; } = new Dictionary<int, int>();

    // The tag each stamped release was cut as (Markers.ReleaseTag): the stories that shipped in a preview
    // wear the milestone titled so.
    public IReadOnlyDictionary<int, string> Tags { get; init; } = new Dictionary<int, string>();

    // The open issues that wear each milestone, by its number.
    ILookup<int, Issue> Wearing => _wearing ??= issues.Where(i => i.Milestone is not null).ToLookup(i => i.Milestone!.Number);

    // Each product's tag prefix by its name: the default (`{product}/`) for one no worker here names.
    public static IReadOnlyDictionary<string, string> PrefixesOf(IEnumerable<WorkerOptions> releases)
    {
        var prefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in releases.Where(w => w.Product is not null && w.Repository is null && (w.Workflow is not null || w.Ships)))
        {
            prefixes.TryAdd(w.Product!, w.TagPrefixOf(w.Product!.ToLowerInvariant()));
        }
        return prefixes;
    }

    // The product and the version a milestone's title names; null when it reads as a version of no product
    // a Release worker cuts.
    public (string Product, string Version)? VersionOf(Milestone? milestone)
    {
        if (milestone is null) return null;
        foreach (var (product, prefix) in Prefixes.OrderByDescending(p => p.Value.Length))
        {
            if (ReleaseVersion.Titled(prefix, milestone.Title) is { } version) return (product, version);
        }
        return null;
    }

    // Each line the read knows of, by product and line (`{product}/{X.Y}`), with its newest version: empty for
    // one that has its branch and no version yet.
    public IReadOnlyDictionary<string, string> NewestOfLine { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // The version a release issue asks for: the one its milestone names for its own product. Null for a
    // preview, which wears none, and for a milestone that reads as no version of that product.
    public string? VersionOf(Issue release)
    {
        return ProductOf(release.Labels, products) is { } product && Prefixes.TryGetValue(product, out var prefix) ? ReleaseVersion.Titled(prefix, release.Milestone?.Title) : null;
    }

    // Why a release issue and the milestone it wears are no pair a release job can cut — the title reads as
    // no version, as another product's, or another open release issue wears it too; null for a preview and
    // for a pair in step. A person's to fix: the harness changes neither.
    public string? Mispaired(Issue release)
    {
        if (release.Milestone is not { } worn || ProductOf(release.Labels, products) is not { } product) return null;
        // A closed milestone is the stamp of a cut already made: a person who closed one before its cut is asked.
        // One closed while the issue's cut runs stops nothing: that cut is the one it stamps.
        if (!worn.Open && release.Stage != Stages.InProgress) return $"its milestone {Quoted(worn.Title)} is closed, as the milestone of a version already cut is: nothing is cut for it until it is open again, or the issue wears another";
        if (VersionOf(release) is null)
        {
            return VersionOf(worn) is { } other
                ? $"its milestone {Quoted(worn.Title)} is {other.Product}'s, and the issue wears {product}'s label"
                : $"its milestone {Quoted(worn.Title)} reads as no version of {product} ({Grammar(Prefixes.GetValueOrDefault(product) ?? $"{product.ToLowerInvariant()}/")})";
        }
        // The one parked in Backlog is the likely spare: the refusal names it as the one to close.
        return Wearing[worn.Number].Where(i => i.Number != release.Number && IsRelease(i)).MinBy(i => i.Number) is { } twin
            ? $"#{twin.Number} is a release of the milestone {Quoted(worn.Title)} too, and a milestone has one release issue{Spare(release, twin)}"
            : null;
    }

    static string Spare(Issue release, Issue twin)
    {
        var parked = twin.Stage == Stages.Backlog ? twin : release.Stage == Stages.Backlog ? release : null;
        return parked is null || release.Stage == twin.Stage ? "" : $": #{parked.Number} stands in {Stages.Backlog}, and is the one to close if it is a spare";
    }

    // Whether the release is in its cut: a press it still waits on or whose version is out, or its word
    // that it published with steps left. A press said overdue is over: the cut is to make again.
    bool Cutting(Issue release)
    {
        return Unsettled.Contains(release.Number) || Dispatched.GetValueOrDefault(release.Number) is { } pressed && (pressed.Tag is not null || !pressed.Said);
    }

    // How a milestone of the product is titled, as a refusal says it.
    public static string Grammar(string prefix)
    {
        return $"`{prefix}v1.3`, `{prefix}v1.3.0`";
    }

    // Whether the product has published the version, or one past it: a cut already made, or one it will never
    // make. A fix (`X.Y.Z`, Z above 0) is measured within its line where the line is there — its branch, or a
    // version of it —: later lines publish while an earlier one is still fixed. A fix of a line that never was
    // is measured as any version, against the product's newest.
    bool Passed(string product, string version)
    {
        if (!ReleaseVersion.OpensLine(version) && NewestOfLine.TryGetValue($"{product}/{ReleaseVersion.LineOf(version)}", out var ofLine))
        {
            return ofLine.Length > 0 && ReleaseVersion.Compare(ofLine, version) >= 0;
        }
        return Newest.TryGetValue(product, out var published) && ReleaseVersion.Compare(published, version) >= 0;
    }

    // A version under the product's newest, of a line the product never had: no cut made it and none will.
    bool Lineless(string product, string version)
    {
        return Passed(product, version) && !NewestOfLine.ContainsKey($"{product}/{ReleaseVersion.LineOf(version)}");
    }

    // Whether Harness:Products names the product with a label: the one a release issue of it wears.
    bool Labelled(string product)
    {
        return products.TryGetValue(product, out var labels) && labels.Count > 0;
    }

    // The open milestones that read as a version of a product a Release worker cuts and that no open
    // release issue wears, nor recorded at its cut: each is still being filled, until a person creates its
    // release issue — the harness files none.
    // `Published`: the product has published that version or one past it, and no issue asks for it.
    // One of a product Harness:Products names with no label is none of them: the plan says it (Plan).
    public IReadOnlyList<(Milestone Milestone, string Product, bool Published)> Unfiled()
    {
        var unfiled = new List<(Milestone, string, bool)>();
        if (label is null) return unfiled;
        foreach (var milestone in Milestones.Where(m => m.Open).OrderBy(m => m.Number))
        {
            if (VersionOf(milestone) is not { } named || !Labelled(named.Product) || Wearing[milestone.Number].Any(IsRelease)) continue;
            if (Recorded.Any(r => r.Value == milestone.Number && _byNumber.TryGetValue(r.Key, out var cut) && IsRelease(cut))) continue;
            unfiled.Add((milestone, named.Product, Passed(named.Product, named.Version)));
        }
        return unfiled;
    }

    // The armed release issues whose pair no release job can cut, and why (Mispaired): the pass says each
    // once on its issue, with `hand` (ReleasePairs.Refuse). From its cut on a release is none of them.
    public IReadOnlyList<(int Release, string Why)> Refusals()
    {
        if (label is null) return [];
        return [.. issues.Where(i => IsRelease(i) && Armed(i) && !Published.Contains(i.Number) && !Cutting(i)).OrderBy(i => i.Number)
            .Select(i => (i.Number, Why: Mispaired(i))).Where(r => r.Why is not null).Select(r => (r.Number, r.Why!))];
    }

    // The open release issues that stand in no column, of a version's milestone or a preview of one
    // product: creating one sends it, so the pass puts it where its analysis takes it (ReleasePairs).
    public IReadOnlyList<int> Columnless()
    {
        return label is null ? [] : [.. issues.Where(i => IsRelease(i) && Stages.None(i.Stage) && (i.Milestone is null ? ProductOf(i.Labels, products) is not null : VersionOf(i.Milestone) is not null))
            .Select(i => i.Number).Order()];
    }

    // The stories of a fix (`X.Y.Z`, Z above 0) whose release issue was sent — it stands in Analyze or Ready, and no person
    // stopped it — that still stand in Backlog, where no worker takes them, each with that release: the pass puts them in
    // Analyze (ReleasePairs.Start). A version that opens a line is still being filled, and its Backlog may be on purpose.
    // Not one something holds: a label of a person's or of the machine's, an open blocker, parts of its own, a walked
    // build that carries it, or a merge into the line whose carry it owes.
    public IReadOnlyList<(int Release, int Story)> Unstarted()
    {
        if (label is null) return [];
        var sent = issues.Where(i => IsRelease(i) && i.Stage is Stages.Analyze or Stages.Ready && !Labels.Held.Any(l => l != Labels.Blocked && i.Has(l)) && !Published.Contains(i.Number)
            && i.Milestone is { Open: true } && VersionOf(i) is { } version && !ReleaseVersion.OpensLine(version) && !Passed(ProductOf(i.Labels, products)!, version) && Mispaired(i) is null).Select(i => i.Number).ToHashSet();
        if (sent.Count == 0) return [];
        return [.. issues.Where(s => s.Stage == Stages.Backlog && !IsRelease(s) && !red(s) && s.SubIssues == 0 && s.OpenBlockers.Count == 0
                && !Labels.Held.Concat(Labels.Locks).Any(s.Has) && !OwesMain.ContainsKey(s.Number) && CarriedBy(s) is null).OrderBy(s => s.Number)
            .Select(s => (Release: ReleaseOf(s)?.Number, Story: s.Number)).Where(s => s.Release is { } release && sent.Contains(release)).Select(s => (s.Release!.Value, s.Story))];
    }

    // The open release issues that wear a version's milestone and no product's label, each with the first
    // label of the product its milestone names: the pass adds it (ReleasePairs). One that wears another
    // product's label, or those of several, is a person's to fix (Mispaired).
    public IReadOnlyList<(int Release, string Label)> Unlabelled()
    {
        if (label is null) return [];
        return [.. issues.Where(i => IsRelease(i) && !products.Values.Any(named => named.Any(i.Has))).OrderBy(i => i.Number)
            .Select(i => (i.Number, Label: VersionOf(i.Milestone) is { } named && products.TryGetValue(named.Product, out var labels) ? labels.FirstOrDefault() : null))
            .Where(u => u.Label is not null).Select(u => (u.Number, u.Label!))];
    }

    // The open milestone of each of these release issues — the one its walk stamped, else the one its cut
    // recorded, else the one it wears: the pass that closes the issue closes its milestone with it (ReleasePairs).
    public IReadOnlyList<Milestone> MilestonesOf(IEnumerable<int> releases)
    {
        var open = Milestones.Concat(issues.Select(i => i.Milestone).OfType<Milestone>()).Where(m => m.Open).DistinctBy(m => m.Number).ToDictionary(m => m.Number);
        return [.. releases.Select(n => _byNumber.GetValueOrDefault(n)).OfType<Issue>().Where(IsRelease)
            .Select(i => StampedIn.TryGetValue(i.Number, out var stamped) ? open.GetValueOrDefault(stamped) : Recorded.TryGetValue(i.Number, out var recorded) ? open.GetValueOrDefault(recorded) : i.Milestone).OfType<Milestone>().Where(m => m.Open).DistinctBy(m => m.Number)];
    }

    // A published release issue as the keeper that closes an epic reads it: done once the walk of its tag
    // stamped it — until then what shipped is not in its milestone yet — and no open issue is in its
    // milestone nor hangs from it. Its milestone is the one the walk stamped (StampedIn), whatever the
    // issue wears since, else the one it wears. A preview has none: its stories are the open ones that wear
    // the one titled as its tag, which the walk gave to what shipped wearing none.
    public Issue Walked(Issue release)
    {
        int? stamp = StampedIn.TryGetValue(release.Number, out var stamped) ? stamped : release.Milestone?.Number;
        var done = Stamped.Contains(release.Number) && release.OpenSubIssues == 0 && (stamp is { } worn
            ? Wearing[worn].All(i => i.Number == release.Number) && !Scope(release).Any()
            : Tags.TryGetValue(release.Number, out var tag) && !issues.Any(i => !IsRelease(i) && i.Milestone?.Title == tag));
        return release with { SubIssues = Math.Max(1, release.SubIssues), OwnPercent = done ? 100 : Math.Min(release.OwnPercent, 99) };
    }

    public static bool Is(Issue issue, string? label)
    {
        return label is not null && issue.Has(label);
    }

    public static bool Armed(Issue issue)
    {
        return issue.Stage is Stages.Ready or Stages.InProgress && !Labels.Held.Any(issue.Has);
    }

    // The product whose label the issue wears; null when it wears none, or those of several.
    public static string? ProductOf(IReadOnlySet<string> labels, IReadOnlyDictionary<string, IReadOnlyCollection<string>> products)
    {
        var named = products.Where(p => p.Value.Any(labels.Contains)).Select(p => p.Key).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    // Each product's labels by its name, whatever its case: two entries of one name are one product.
    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> Products(HarnessOptions options)
    {
        var products = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in options.Products)
        {
            var name = string.IsNullOrWhiteSpace(p.Value.Name) ? p.Key : p.Value.Name;
            products[name] = products.TryGetValue(name, out var labels) ? [.. labels.Union(p.Value.Labels)] : p.Value.Labels;
        }
        return products;
    }

    // The worker that cuts the product: a Release of its name that is no check.
    public static bool Cuts(Worker worker, string product)
    {
        return worker.Kind == WorkKind.Release && string.Equals(worker.Options.Product, product, StringComparison.OrdinalIgnoreCase) && (worker.Options.Workflow is not null || worker.Options.Ships);
    }

    // A check a release asked for (Markers.AskedContext) and has not answered: its newest verdict
    // stands on an older commit than the one it was asked at. The marks come newest commit first.
    public static bool Asked(IReadOnlyList<StatusMark> marks, string product)
    {
        if (StatusMark.NewestOrPending(marks, Markers.AskedContext(product)) is not { } asked) return false;
        foreach (var mark in marks)
        {
            if (mark.Sha == asked.Sha) break;
            if (!mark.Pending && mark.Context == Markers.SuiteContext(product)) return false;
        }
        return !marks.Any(m => m.Sha == asked.Sha && !m.Pending && m.Context == Markers.SuiteContext(product));
    }

    bool IsRelease(Issue issue)
    {
        return Is(issue, label);
    }

    // The release of a story: the release issue of the milestone it wears or, when it wears none, of the
    // nearest ancestor that wears one. Every question of what belongs to a release is asked here.
    public Issue? ReleaseOf(Issue story)
    {
        return Placed(story).Release;
    }

    // The milestone that places the story (Placed): what each milestone still holds is read here.
    public Milestone? PlacedIn(Issue story)
    {
        return Placed(story).Milestone;
    }

    // Whether the story is a release's: of a milestone an open release issue wears, or of an open one that
    // reads as a version still to publish, whether anybody created its release issue yet or not.
    public bool OfARelease(Issue story)
    {
        var (worn, release) = Placed(story);
        return release is not null || worn is { Open: true } && VersionOf(worn) is { } named && !Passed(named.Product, named.Version);
    }

    // The version whose branch what this milestone places waits for (Earlier), or null.
    public string? Ahead(Milestone worn)
    {
        return Earlier(worn)?.Version;
    }

    // The milestone that places the story — its own, else the nearest ancestor's, open or closed — and the
    // open release issue of that milestone, where there is one. A release issue passes its milestone to
    // nothing that hangs from it but its reds and their fix, which are that release's own work.
    (Milestone? Milestone, Issue? Release) Placed(Issue story)
    {
        if (label is null || IsRelease(story)) return (null, null);
        var (milestone, release) = Planned(story);
        // One a walked build carries is that release's, on its ring and its line, whatever version it is planned for — but for
        // the one its milestone names, once a build of that one carries it too.
        return CarriedBy(story) is { } carrier && (milestone is null && release is null || Walking(carrier) is not null && !red(story) && !(release is not null && Walking(release)?.Shipped.Contains(story.Number) == true))
            ? (carrier.Milestone, carrier) : (milestone, release);
    }

    // The same by the milestones alone.
    (Milestone? Milestone, Issue? Release) Planned(Issue story)
    {
        if (Versioned(story.Milestone) is { } own) return (own, ReleaseIn(own));
        var mends = red(story);
        var seen = new HashSet<int> { story.Number };
        for (var at = story.Parent; at != 0 && seen.Add(at);)
        {
            if (!_byNumber.TryGetValue(at, out var open))
            {
                if (Versioned(Worn.GetValueOrDefault(at)) is { } closed) return (closed, ReleaseIn(closed));
                at = Above.GetValueOrDefault(at);
                continue;
            }
            if (IsRelease(open)) return mends ? (open.Milestone, open) : (null, null);
            if (Versioned(open.Milestone) is { } worn) return (worn, ReleaseIn(worn));
            mends |= red(open);
            at = open.Parent;
        }
        return (null, null);
    }

    // The open release whose build carried the story, by the word of the build's ship.
    Issue? CarriedBy(Issue story)
    {
        return issues.Where(i => IsRelease(i) && Runs.TryGetValue(i.Number, out var run) && run.Shipped.Contains(story.Number)).MinBy(i => i.Number);
    }

    // The milestone, where its title reads as a version of a product: the only kind that places a story.
    Milestone? Versioned(Milestone? milestone)
    {
        return VersionOf(milestone) is null ? null : milestone;
    }

    // The milestone of the nearest closed issue the story hangs from that wears a version's, with no open
    // issue between them: a closed issue's milestone reaches the first open ones under it.
    Milestone? Through(Issue story)
    {
        var seen = new HashSet<int> { story.Number };
        for (var at = story.Parent; at != 0 && seen.Add(at) && !_byNumber.ContainsKey(at); at = Above.GetValueOrDefault(at))
        {
            if (Versioned(Worn.GetValueOrDefault(at)) is { } closed) return closed;
        }
        return null;
    }

    // The version the story belongs to and whose line's branch it is built on: the one of the open milestone that
    // places it (Placed), still to be published, where that is past its line's first (third number above 0) or its
    // release has published a build, which left that branch there; with the open release issue of
    // that milestone when there is one. Its stories are built on that line's branch. Null for any other story:
    // a closed milestone, and an open one of a version already out, is the stamp of a cut made — an automatic
    // cut's number is a patch too —, and a story that wears it is built on the default branch.
    public PatchRelease? PatchOf(Issue story)
    {
        var (worn, release) = Placed(story);
        if (worn is not { Open: true } || VersionOf(worn) is not { } named || Passed(named.Product, named.Version)) return null;
        if (ReleaseVersion.OpensLine(named.Version) && (release is null || Walking(release) is null)) return null;
        return new PatchRelease(release?.Number, named.Product, named.Version);
    }

    // The stories worked again while they wear the milestone of a release that published, each with that
    // release's issue: what is built for one now is in no cut of that version (ReleasePairs.Tell). Not one whose carry
    // is owed or a job is landing: its work is in that version.
    public IReadOnlyList<(int Release, int Story)> Returned()
    {
        if (label is null) return [];
        return [.. issues.Where(i => !IsRelease(i) && i.Milestone is not null && i.Stage is Stages.Analyze or Stages.Ready or Stages.InProgress or Stages.Review && !OwesMain.ContainsKey(i.Number) && !Live.Contains(i.Number))
            .Select(i => (Release: ReleaseIn(i.Milestone!), Story: i.Number)).Where(r => r.Release is not null && Published.Contains(r.Release.Number))
            .Select(r => (r.Release!.Number, r.Story)).OrderBy(r => r.Story)];
    }

    // What a pass owes each release issue to say once, with the marker that says it was said (ReleasePairs.Tell).
    public IReadOnlyList<(int Release, string Marker, string Text)> Words(HarnessTexts texts)
    {
        var returned = Returned().Select(r => (r.Release, Markers.ReleaseReturned(r.Story), HarnessTexts.Fill(texts.ReleaseReturned, ("story", r.Story))));
        // A closed story is in no worker's plan: the release that waits for its carry says what settles it.
        var lacking = issues.Where(i => IsRelease(i) && !Published.Contains(i.Number)).OrderBy(i => i.Number)
            .SelectMany(i => (ProductOf(i.Labels, products) is { } product ? Lacking(i, product) : []).Where(l => !_byNumber.ContainsKey(l.Story)).Select(l => (Release: i.Number, l.Story)))
            .Select(l => (l.Release, Markers.ReleaseLacks(l.Story), HarnessTexts.Fill(texts.ReleaseLacks, ("story", l.Story), ("branch", OwesMain[l.Story]))));
        var changed = Runs.Where(r => r.Value.Other is not null && _byNumber.ContainsKey(r.Key)).OrderBy(r => r.Key)
            .Select(r => (r.Key, Markers.ReleaseOther(r.Value.Other!.Tag), HarnessTexts.Fill(texts.ReleaseOther, ("tag", r.Value.Other.Tag))));
        // A story its build carries and no worker takes from where it stands: nothing but a person ends the wait.
        var held = issues.Where(i => IsRelease(i) && i.Milestone is not null && Walking(i) is { Last.Shipped: not null }).OrderBy(i => i.Number)
            .SelectMany(i => Unwalked(i).Where(s => Runs[i.Number].Shipped.Contains(s.Number) && (Stages.None(s.Stage) || s.Stage == Stages.Backlog || s.SubIssues > 0 && !Stages.Landed.Contains(s.Stage)))
                .Select(s => (i.Number, Markers.BuildWaits(s.Number), HarnessTexts.Fill(texts.BuildWaits, ("story", s.Number), ("build", Runs[i.Number].Last!.Tag), ("stage", Stages.None(s.Stage) ? "no column" : s.Stage)))));
        return [.. returned, .. lacking, .. changed, .. held];
    }

    // The same as a job asks it, off the board as it stands: the closed issues above the story are followed
    // as a pass follows them (SnapshotReader.ReadAbove), each with the milestone it wears, and the code host
    // is asked for the newest version of the fix's line (`repo`).
    public static async Task<PatchRelease?> PatchOf(IBoard board, IRepository repo, HarnessOptions options, int story, CancellationToken ct)
    {
        if (await Around(board, repo, options, story, ct) is not var (tree, issue) || tree.PatchOf(issue) is not { } patch) return null;
        if (!tree.Prefixes.TryGetValue(patch.Product, out var prefix)) return patch;
        var start = $"{prefix}v";
        var newest = await repo.NewestTag($"{start}{ReleaseVersion.LineOf(patch.Version)}.", ct);
        return newest is not null && ReleaseVersion.Read(newest[start.Length..]) is { } ofLine && ReleaseVersion.Compare(ofLine, patch.Version) >= 0 ? null : patch;
    }

    // The open issues as a job reads them, with what places this story among them; null where the board has no
    // release issues, or the story is not open.
    // `any`: read with no release issues too, where only links and epics hold a story. `published`: which of these
    // release issues say they published.
    internal static async Task<(ReleaseIssues Tree, Issue Story)?> Around(IBoard board, IRepository repo, HarnessOptions options, int story, CancellationToken ct,
        bool any = false, Func<IEnumerable<Issue>, Task<IReadOnlySet<int>>>? published = null)
    {
        var label = options.Board.ReleaseLabel is { Length: > 0 } set ? set : null;
        if (label is null && !any) return null;
        var issues = await board.Stories(ct);
        if (issues.FirstOrDefault(i => i.Number == story) is not { } issue) return null;
        var open = issues.Select(i => i.Number).ToHashSet();
        var above = new Dictionary<int, int>();
        var worn = new Dictionary<int, Milestone>();
        if (issue.Parent != 0 && issue.ParentMilestone is { } first) worn[issue.Parent] = first;
        for (var (at, depth) = (issue.Parent, 0); depth < AboveMost && at != 0 && !open.Contains(at) && !above.ContainsKey(at); depth++)
        {
            var parent = await board.Parent(at, ct);
            above[at] = parent?.Number ?? 0;
            if (parent?.Milestone is { } closed) worn[parent.Number] = closed;
            at = above[at];
        }
        return (new ReleaseIssues(issues, label, Products(options), new HashSet<int>(), i => ReleaseJob.IsSuiteRed(options, i.Title))
        {
            Above = above,
            Worn = worn,
            Published = published is null || label is null ? new HashSet<int>() : await published(issues.Where(i => i.Has(label))),
            Rings = RingsOf(options),
            Runs = await ReleaseRun.All(board, options, new Markers(options.ReviewMarker, options.MarkerAuthors), repo.Login, issues, ct),
            Prefixes = PrefixesOf(options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase))),
        }, issue);
    }

    // How many closed issues in a row a job follows above a story.
    const int AboveMost = 6;

    // The open release issue that wears the milestone: the oldest, where a person left two.
    Issue? ReleaseIn(Milestone milestone)
    {
        return Wearing[milestone.Number].Where(IsRelease).MinBy(i => i.Number);
    }

    // `of`: the milestone of the release that asks. What hangs from the story and is placed in another
    // open version's milestone is that version's: an epic that spans two is resolved for each by its own.
    // `cut`: asked for a release's cut, which is of the default branch: it waits for that branch's pin too.
    // `line`: the branch a fix is cut from, which holds the work of a story that owes only its carry.
    bool Resolved(Issue story, HashSet<int> seen, int? of = null, bool cut = false, string? line = null)
    {
        if (!seen.Add(story.Number)) return true;
        if (IsRelease(story)) return Published.Contains(story.Number);
        if (story.SubIssues > 0)
        {
            return story.OpenSubIssues <= Children[story.Number].Count(c => c.Parent == story.Number)
                && Children[story.Number].Where(c => of is null || !Elsewhere(c, of.Value)).All(c => Resolved(c, seen, of, cut, line));
        }
        if (line is not null && WholeOnLine.GetValueOrDefault(story.Number) == line) return true;
        return Stages.Landed.Contains(story.Stage) && !awaitingRelease.Contains(story.Number) && !(cut && AwaitingPin.Contains(story.Number));
    }

    // Whether the story is placed in an open version's milestone other than this one.
    public bool Elsewhere(Issue story, int of)
    {
        return Placed(story).Milestone is { Open: true } placed && placed.Number != of;
    }

    // The open issues that wear the release's milestone, the ones a closed issue that wears it leaves
    // under it, and the ones its builds carried and no version places — but itself, another release issue and the reds.
    IEnumerable<Issue> Scope(Issue release)
    {
        if (release.Milestone is not { } worn) return [];
        return issues.Where(i => i.Number != release.Number && !IsRelease(i) && !red(i)
            && ((Versioned(i.Milestone) ?? Through(i))?.Number == worn.Number || CarriedBy(i)?.Number == release.Number && Placed(i).Release?.Number == release.Number)).OrderBy(i => i.Number);
    }

    // The release's scope by number, as its analysis records it (Markers.ReleaseScope).
    public IReadOnlyList<int> InScope(Issue release)
    {
        return [.. Scope(release).Select(i => i.Number)];
    }

    // The stories that joined the release's scope after its analysis read it (`read`, null where it recorded
    // none: nothing joined). Not one that already shipped — the walk's stamp placed it —, nor one a story
    // the analysis read leaves under it, a split's part: neither is new to the release. None joins one whose build is
    // out: what lands after it is walked with its next build.
    public IReadOnlyList<int> Joined(Issue release, IReadOnlySet<int>? read)
    {
        if (read is null || Walking(release) is not null) return [];
        return [.. Scope(release).Where(s => !read.Contains(s.Number) && s.Stage is not (Stages.Released or Stages.Qa) && !(Versioned(s.Milestone) is null && Hangs(s, read))).Select(s => s.Number)];
    }

    // Whether the story hangs, however deep and through closed issues too, from one of these.
    bool Hangs(Issue story, IReadOnlySet<int> from)
    {
        var seen = new HashSet<int> { story.Number };
        for (var at = story.Parent; at != 0 && seen.Add(at); at = _byNumber.TryGetValue(at, out var open) ? open.Parent : Above.GetValueOrDefault(at))
        {
            if (from.Contains(at)) return true;
        }
        return false;
    }

    // The armed release issues in Ready whose scope took stories their analysis did not read, each with
    // those: it goes back to Analyze once the set stands still (ReleasePairs.Return), and is not cut meanwhile.
    public IReadOnlyList<(int Release, IReadOnlyList<int> Joined)> Regrown()
    {
        if (label is null) return [];
        return [.. issues.Where(i => IsRelease(i) && i.Stage == Stages.Ready && Armed(i)).OrderBy(i => i.Number)
            .Select(i => (i.Number, Joined: Joined(i, Analyzed.GetValueOrDefault(i.Number)))).Where(r => r.Joined.Count > 0)];
    }

    // What the release's cut still waits for: the stories of its scope not yet resolved.
    public IReadOnlyList<string> Waits(Issue release)
    {
        var line = LineOf(release);
        var waits = Scope(release).Where(c => !Resolved(c, [], release.Milestone?.Number, cut: true, line)).Select(c => $"#{c.Number}").ToList();
        waits.AddRange(release.OpenBlockers.Where(b => b != release.Number).Distinct().Order()
            .Where(b => !_byNumber.TryGetValue(b, out var blocker) || !Resolved(blocker, [], release.Milestone?.Number, cut: true, line)).Select(b => $"#{b}"));
        return waits.Distinct().ToList();
    }

    // Why no builder takes the story yet — an epic above it is blocked, or its release waits for another
    // one's branch — or null.
    public string? Blocked(Issue story)
    {
        if (label is null || red(story)) return null;
        var seen = new HashSet<int> { story.Number };
        for (var above = Over(story); above is not null && !IsRelease(above) && seen.Add(above.Number); above = Over(above))
        {
            // What hangs from a red is its fix, which the release it hangs from waits for.
            if (red(above)) return null;
            foreach (var b in above.OpenBlockers.Where(b => b != above.Number).Distinct().Order())
            {
                // A blocker that hangs from the blocked one is part of it: it holds the cut, never its own building.
                if (b == story.Number || _byNumber.TryGetValue(b, out var inside) && Under(inside, above)) continue;
                if (_byNumber.TryGetValue(b, out var blocker) && (IsRelease(blocker) && HasCut(blocker) || Resolved(blocker, []))) continue;
                return $"#{story.Number} waits: its epic #{above.Number} is blocked by #{b}";
            }
        }
        var (worn, release) = Placed(story);
        // What a release with a build out holds is built on its own line's branch, whatever the others did.
        if (release is not null && Walking(release) is not null) return null;
        if (release is not null && Behind(release) is { } ahead) return $"#{story.Number} waits: its release #{release.Number} is blocked by the release #{ahead.Number}, which has not cut its branch";
        if (worn is not null && (release is null || !Published.Contains(release.Number)) && Earlier(worn) is { } earlier)
        {
            var its = release is null ? $"milestone {Quoted(worn.Title)}" : $"release #{release.Number}";
            var other = earlier.Issue is null ? $"the milestone {Quoted(earlier.Milestone.Title)}" : $"#{earlier.Issue.Number}";
            var unsent = earlier.Issue is null ? ": nobody has created its release issue" : "";
            return $"#{story.Number} waits: its {its} is blocked by {other} ({earlier.Version} has not cut its branch{unsent})";
        }
        if (worn is not null && Below(worn) is { } under)
        {
            return $"#{story.Number} waits: its {(release is null ? $"milestone {Quoted(worn.Title)}" : $"release #{release.Number}")} is a later patch of a line whose {under.Version} ({(under.Issue is null ? Quoted(under.Milestone.Title) : $"#{under.Issue.Number}")}) is not published yet";
        }
        return null;
    }

    // The lowest version still to be published under this one on its line, where the product's releases are walked before
    // their version: the line's branch is there from its first build, and what lands on it goes out in that version.
    (Milestone Milestone, Issue? Issue, string Version)? Below(Milestone worn)
    {
        return BelowOnes(worn).Select(v => ((Milestone, Issue?, string)?)v).FirstOrDefault();
    }

    IEnumerable<(Milestone Milestone, Issue? Issue, string Version)> BelowOnes(Milestone worn)
    {
        if (!worn.Open || VersionOf(worn) is not { } mine || !Rings.ContainsKey(mine.Product) || Passed(mine.Product, mine.Version)) return [];
        return Milestones.Concat(issues.Select(i => i.Milestone).OfType<Milestone>()).Where(m => m.Open && m.Number != worn.Number).DistinctBy(m => m.Number)
            .Select(m => (Milestone: m, Named: VersionOf(m))).Where(m => m.Named is { } theirs && string.Equals(theirs.Product, mine.Product, StringComparison.OrdinalIgnoreCase)
                && ReleaseVersion.LineOf(theirs.Version) == ReleaseVersion.LineOf(mine.Version) && ReleaseVersion.Compare(theirs.Version, mine.Version) < 0 && !Passed(theirs.Product, theirs.Version))
            .OrderBy(m => m.Named!.Value.Version, Comparer<string>.Create(ReleaseVersion.Compare))
            .Select(m => (m.Milestone, ReleaseIn(m.Milestone), m.Named!.Value.Version));
    }

    // Why a story waits for another, as numbers from the one to the other: the shortest way, each waiting for the
    // next (Holders). Null where the first does not wait for the other.
    public IReadOnlyList<int>? WaitsFor(int story, int other)
    {
        var from = new Dictionary<int, int>();
        var next = new Queue<int>([story]);
        while (next.TryDequeue(out var at))
        {
            foreach (var holder in Holders(at))
            {
                if (holder != other && (holder == story || from.ContainsKey(holder))) continue;
                from[holder] = at;
                if (holder != other)
                {
                    next.Enqueue(holder);
                    continue;
                }
                var way = new List<int> { other };
                for (var back = at; ; back = from[back])
                {
                    way.Insert(0, back);
                    if (back == story) return way;
                }
            }
        }
        return null;
    }

    // A way of WaitsFor in words.
    public static string Said(IReadOnlyList<int> way)
    {
        return string.Join(" → ", way.Select(n => $"#{n}"));
    }

    // The rings of the board: open issues that wait for each other in a circle, so that none of them can start.
    // One way round for each set of issues that wait for one another, opened by its lowest number.
    public IReadOnlyList<IReadOnlyList<int>> Circles()
    {
        var rings = new List<IReadOnlyList<int>>();
        var known = new HashSet<int>();
        foreach (var number in issues.Select(i => i.Number).Order())
        {
            if (known.Contains(number) || Holders(number).Count == 0 || WaitsFor(number, number) is not { } ring) continue;
            rings.Add(ring);
            known.UnionWith(issues.Select(i => i.Number).Where(i => i == number || WaitsFor(number, i) is not null && WaitsFor(i, number) is not null));
        }
        return rings;
    }

    readonly Dictionary<int, IReadOnlyList<int>> _holders = [];

    // The open issues this one waits for before it can start — or, a release, before it can cut — as the plan holds it: its
    // blockers still to land, those of an epic above it, and what must cut or publish before its version is built
    // (Blocked). What waits for an epic waits for its open parts, and what waits for a release for all its cut does.
    IReadOnlyList<int> Holders(int number)
    {
        if (_holders.TryGetValue(number, out var read)) return read;
        return _holders[number] = _byNumber.TryGetValue(number, out var issue) && !Resolved(issue, []) ? [.. HoldersOf(issue).Where(h => h.Number != number || issue.OpenBlockers.Contains(number)).Select(h => h.Number).Distinct().Order()] : [];
    }

    IEnumerable<Issue> HoldersOf(Issue issue)
    {
        IEnumerable<Issue> Open(IEnumerable<int> blockers)
        {
            return blockers.Select(b => _byNumber.GetValueOrDefault(b)).OfType<Issue>().Where(b => !Resolved(b, []));
        }
        if (IsRelease(issue))
        {
            return HasCut(issue) ? [] : Open(issue.OpenBlockers).Concat(issue.Milestone is { } worn ? Parts(worn) : []);
        }
        if (issue.SubIssues > 0) return Children[issue.Number].Where(c => !Resolved(c, []));
        var own = Open(issue.OpenBlockers);
        // Only a story's start is held by what stands above it, and a red's or a bug's by nothing but its own.
        return label is null || red(issue) || issue.Has(Labels.Bug) || Stages.Building(issue.Stage) ? own : own.Concat(OverIt(issue)).Concat(Before(issue));
    }

    // The blockers of the epics above the story, but the ones that hang from the epic they block.
    IEnumerable<Issue> OverIt(Issue story)
    {
        var seen = new HashSet<int> { story.Number };
        for (var above = Over(story); above is not null && !IsRelease(above) && !red(above) && seen.Add(above.Number); above = Over(above))
        {
            foreach (var b in above.OpenBlockers.Select(b => _byNumber.GetValueOrDefault(b)).OfType<Issue>())
            {
                if (b.Number != above.Number && b.Number != story.Number && !Under(b, above) && !(IsRelease(b) && HasCut(b)) && !Resolved(b, [])) yield return b;
            }
        }
    }

    // What must cut or publish before the story's version is built: the release that blocks its release, every
    // version that opens an earlier line and has not cut, and the lower ones of a patch's own line — each by its release
    // issue, or by its stories where nobody created one.
    IEnumerable<Issue> Before(Issue story)
    {
        var (worn, release) = Placed(story);
        if (release is not null && (Walking(release) is not null || Published.Contains(release.Number))) return [];
        IEnumerable<Issue> held = release is not null && Behind(release) is { } ahead ? [ahead] : [];
        if (worn is null) return held;
        return held.Concat(EarlierOnes(worn).Concat(BelowOnes(worn)).SelectMany(v => v.Issue is { } issue ? [issue] : Parts(v.Milestone)));
    }

    // What a version still waits for by its scope: each open story of its milestone, and for one that has parts its open parts.
    IReadOnlyList<Issue> Parts(Milestone milestone)
    {
        if (_parts.TryGetValue(milestone.Number, out var read)) return read;
        var parts = new SortedDictionary<int, Issue>();
        var seen = new HashSet<int>();
        void Add(Issue story)
        {
            if (!seen.Add(story.Number) || IsRelease(story) || red(story)) return;
            if (story.SubIssues == 0 && !Resolved(story, [])) parts[story.Number] = story;
            foreach (var part in Children[story.Number].Where(c => !Elsewhere(c, milestone.Number))) Add(part);
        }
        foreach (var story in issues.Where(i => (Versioned(i.Milestone) ?? Through(i))?.Number == milestone.Number)) Add(story);
        return _parts[milestone.Number] = [.. parts.Values];
    }

    readonly Dictionary<int, IReadOnlyList<Issue>> _parts = [];

    // The release issue that blocks this one and has neither started its cut nor published: what the
    // blocked one's milestone holds is built on that one's branch.
    Issue? Behind(Issue release)
    {
        return release.OpenBlockers.Where(b => b != release.Number).Distinct().Order().Select(b => _byNumber.GetValueOrDefault(b)).OfType<Issue>()
            .FirstOrDefault(b => IsRelease(b) && !HasCut(b));
    }

    // Whether the story hangs from the other, however deep.
    bool Under(Issue story, Issue other)
    {
        var seen = new HashSet<int> { story.Number };
        for (var above = Over(story); above is not null && seen.Add(above.Number); above = Over(above))
        {
            if (above.Number == other.Number) return true;
        }
        return false;
    }

    // The open milestone of the same product that opens the earliest line before this one's and whose
    // release issue has neither started its cut nor published — or that nobody created one for. A version the product
    // has published or passed is a cut already made: it holds nothing, and nothing holds what wears it.
    (Milestone Milestone, Issue? Issue, string Version)? Earlier(Milestone worn)
    {
        return EarlierOnes(worn).OrderBy(v => v.Version, Comparer<string>.Create(ReleaseVersion.Compare)).Select(v => ((Milestone, Issue?, string)?)v).FirstOrDefault();
    }

    // Every one of those.
    IEnumerable<(Milestone Milestone, Issue? Issue, string Version)> EarlierOnes(Milestone worn)
    {
        if (!worn.Open || VersionOf(worn) is not { } mine || Passed(mine.Product, mine.Version)) yield break;
        foreach (var other in Milestones.Concat(issues.Select(i => i.Milestone).OfType<Milestone>()).Where(m => m.Open && m.Number != worn.Number).DistinctBy(m => m.Number))
        {
            if (VersionOf(other) is not { } theirs || !string.Equals(theirs.Product, mine.Product, StringComparison.OrdinalIgnoreCase)) continue;
            var named = theirs.Version;
            if (!ReleaseVersion.OpensLine(named) || !ReleaseVersion.LineBefore(named, mine.Version) || Passed(mine.Product, named)) continue;
            var release = ReleaseIn(other);
            if (release is not null && HasCut(release)) continue;
            yield return (other, release, named);
        }
    }

    // One release cuts at a time, across products, as a courtesy and no guarantee: two that cut at once are
    // only slower. A release in its cut (InItsCut) holds the turn while a job runs it or the board moved
    // it within the lapse (Holds), and gives it up past that, whatever it waits for. Of those that hold
    // it, else of those that would start now (`startable`), the first: a fix of a line before a version
    // that opens one and before a preview, then the milestone due first (the furthest past, then the
    // nearest; one with no date last), then the lowest number. Null with none.
    public Issue? Turn(IEnumerable<Issue> startable)
    {
        return First(issues.Where(i => InItsCut(i) && Holds(i))) ?? First(startable);
    }

    // Whether the release is in its cut: from its start (In-Progress) to its published word. One a person
    // holds is out of it until the hold is lifted, and one that is no one product's is nobody's to cut.
    bool InItsCut(Issue release)
    {
        return IsRelease(release) && release.Stage == Stages.InProgress && !Unsettled.Contains(release.Number) && !Published.Contains(release.Number)
            && !Labels.Held.Any(release.Has) && ProductOf(release.Labels, products) is not null;
    }

    // Whether a release in its cut holds the turn: a live job's lock is on it (`Live`), or the board moved
    // it within the lapse (Markers.ClaimLapse) and no build of it is out — its walk is no cut, however lately
    // it touched the issue. A red of its cut reserves nothing, by its lock or by its moves: one that builders
    // take and leave without end would hold the turn for good.
    bool Holds(Issue release)
    {
        return Live.Contains(release.Number) || !BuildOut(release) && Recent(release.TouchedAt);
    }

    // Whether a build of it is out, and what is left is its walk — here, or where its product's Ring is configured.
    bool BuildOut(Issue release)
    {
        return Walking(release) is not null || WalkedElsewhere.Contains(release.Number);
    }

    bool Recent(DateTimeOffset? touched)
    {
        return touched is { } at && Now - at < Markers.ClaimLapse;
    }

    Issue? First(IEnumerable<Issue> releases)
    {
        return releases.OrderBy(i => VersionOf(i) is { } version && !ReleaseVersion.OpensLine(version) ? 0 : 1)
            .ThenBy(i => i.Milestone?.Due ?? DateTimeOffset.MaxValue).ThenBy(i => i.Number).FirstOrDefault();
    }

    // The worker of these that cuts the product, where it names what it cuts by.
    static Worker? Cutter(IReadOnlyList<Worker> workers, string product)
    {
        return workers.FirstOrDefault(w => Cuts(w, product)) is { Options.ReleaseKey: not null } worker ? worker : null;
    }

    // Whether the release's cut is out, or said so, and only its last steps are owed: its job finishes it
    // whatever else it would wait for, and whoever has the turn. A press whose wait ran out is the job's to
    // say.
    bool Finishes(Issue release, Worker worker)
    {
        return Unsettled.Contains(release.Number)
            || Dispatched.TryGetValue(release.Number, out var pressed) && (pressed.Tag is not null || !pressed.Said && Now - pressed.At >= worker.Options.PublishWait);
    }

    // Whether the cut is out, or said so with steps still to do: it is finished whatever holds the issue since.
    bool Owed(Issue release)
    {
        return Unsettled.Contains(release.Number) || Dispatched.GetValueOrDefault(release.Number) is { Tag: not null };
    }

    // Whether a hand moved the release out of its cut's stages with a build of it out.
    bool Moved(Issue release)
    {
        return !Owed(release) && Walking(release) is not null && release.Stage is not (Stages.Ready or Stages.InProgress);
    }

    // Why the plan does not cut this armed release now, and what it says of it; null when nothing stops it
    // but the turn. Every reason is read the same whichever machine cuts the product, but the check its own
    // worker needs. Not asked of one whose cut is out or said (Finishes).
    public (ReleaseWait Why, string Note)? Stops(Issue issue, IReadOnlyList<Worker> workers, IReadOnlyDictionary<string, string> holds)
    {
        var name = $"release #{issue.Number} ({Titled(issue.Title)})";
        if (WalkedElsewhere.Contains(issue.Number))
        {
            return (ReleaseWait.Ringless, $"{name} has a build published for its walk, or could not be read for one, and no Ring of {ProductOf(issue.Labels, products)} is configured here — no release job of this harness takes it");
        }
        if (Moved(issue))
        {
            return (ReleaseWait.Moved, $"{name}: its build `{Walking(issue)!.Last!.Tag}` is out, and it stands in {(Stages.None(issue.Stage) ? "no column" : issue.Stage)} — no release job takes it until it is back in {Stages.Ready} or {Stages.InProgress}");
        }
        if (ProductOf(issue.Labels, products) is not { } product) return (ReleaseWait.NoProduct, $"{name} wears the label of no product, or of several — no release job takes it");
        var worker = Cutter(workers, product);
        // A worker another machine runs cuts it there: only a product no worker of the fleet cuts is said.
        if (worker is null && !Cut.Contains(product, StringComparer.OrdinalIgnoreCase))
        {
            return (ReleaseWait.NoWorker, $"{name} is {product}'s, which no Release worker cuts from the default repository (a worker's Product is the product's name in Harness:Products) — no release job takes it");
        }
        if (worker?.Options.Repository is { } elsewhere)
        {
            return (ReleaseWait.Elsewhere, $"{name} is {product}'s, released from {elsewhere}: a release issue cuts only a product of the default repository — no release job takes it");
        }
        // A workflow it pressed cuts it: its job publishes it once the version is out, whatever holds
        // the issue since, and says it once when none came out in the worker's PublishMinutes —
        // whatever else the release would wait for. Between the two no job takes it; after that word,
        // with `hand` off, it is cut again as any armed release.
        if (Dispatched.TryGetValue(issue.Number, out var pressed) && (pressed.Tag is not null || !pressed.Said))
        {
            var said = worker is null ? "" : $", said after {worker.Options.PublishWait.TotalMinutes:0}";
            return (ReleaseWait.Pressed, $"{name} waits for {worker?.Options.Workflow ?? "its workflow"} to bring its version out: pressed {(Now - pressed.At).TotalMinutes:0} min ago{said}");
        }
        if (issue.Stage == Stages.Ready && Joined(issue, Analyzed.GetValueOrDefault(issue.Number)) is { Count: > 0 } joined)
        {
            return (ReleaseWait.Joined, $"{name} waits: {string.Join(", ", joined.Select(j => $"#{j}"))} joined its scope after its analysis — it goes back to {Stages.Analyze} once its scope stands still, and nothing is cut meanwhile");
        }
        // The red its cut found is the red's job's, which takes the release to its cut with it: beside
        // an open one, whoever holds it, the suite is not run again at every new head.
        if (Children[issue.Number].FirstOrDefault(red) is { } lit) return (ReleaseWait.Red, $"{name} waits for its red #{lit.Number}");
        // Past its first build it is cut from its line's branch, and its version from the last one: nothing of the default one holds it.
        if (Walking(issue) is not null) return AfterBuild(issue) is { } walk ? (walk.Why, $"{name}: {walk.Note}") : null;
        if (Waits(issue) is { Count: > 0 } waits) return (ReleaseWait.Scope, $"{name} waits for {string.Join(", ", waits)}");
        if (OwesUnread && VersionOf(issue) is { } opens && ReleaseVersion.OpensLine(opens))
        {
            return (ReleaseWait.Unread, $"release #{issue.Number} waits: what the default branch is owed of the earlier lines' fixes could not be read");
        }
        if (Lacks(issue, product) is { } lacks) return (ReleaseWait.Lacks, $"release #{issue.Number} waits for #{lacks.Story}: main lacks the fix of {lacks.Line}");
        var others = issues.Where(i => i.Number != issue.Number && IsRelease(i) && !Published.Contains(i.Number) && string.Equals(ProductOf(i.Labels, products), product, StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.Number);
        if (VersionOf(issue) is { } version && Before(others, version, product) is { } earlier)
        {
            return (ReleaseWait.Earlier, $"release #{issue.Number} waits for #{earlier.Issue.Number} ({earlier.Version}) to publish");
        }
        // A fix is cut from its line's branch, where the check runs inside its job: its word on main holds no fix.
        if (worker?.Options.ReleaseKey is { } key && !(VersionOf(issue) is { } asked && !ReleaseVersion.OpensLine(asked)) && holds.TryGetValue(key, out var why))
        {
            return (ReleaseWait.Check, $"{name} waits for its {worker.Options.Needs} check: {why}");
        }
        return null;
    }

    // What a release that waits for the fleet's turn says, in the plan and in its job.
    public static string AwaitsTurn(Issue turn)
    {
        return $"waits its turn behind release #{turn.Number} ({Titled(turn.Title)}): one release cuts at a time";
    }

    // Per release key, the armed issue its worker cuts now, and what the plan says of the armed ones
    // that wait. `holds`: the keys whose cut waits for the check it needs, and why. `may`: whether a worker
    // may start the release's job on this machine now — a job that ended with nothing to do rests here a
    // while, and its release is not one to start meanwhile. Of those with nothing to wait for that this
    // machine could start, only the one whose turn it is starts (Turn): what two machines choose apart is
    // settled by the job, under the fleet's lock (ReleaseJob.OutOfTurn).
    public (IReadOnlyDictionary<string, Issue> Due, IReadOnlyList<string> Notes) Plan(IReadOnlyList<Worker> workers, IReadOnlyDictionary<string, string> holds, Func<Worker, Issue, bool>? may = null)
    {
        may ??= (_, _) => true;
        var due = new Dictionary<string, Issue>();
        var notes = new List<string>();
        if (label is null) return (due, notes);
        foreach (var product in Prefixes.Keys.Order(StringComparer.OrdinalIgnoreCase))
        {
            var start = ReleaseJob.BranchPrefix(product.ToLowerInvariant());
            if (LineBranches.Where(b => b.StartsWith(start, StringComparison.Ordinal)).ToList() is { Count: > 0 } lines)
            {
                notes.Add(Rings.ContainsKey(product)
                    ? $"{product} has a line's branch ({string.Join(", ", lines.Select(l => $"`{l}`"))}), and its releases are walked before their version: only a release issue publishes {product}, a preview its build alone — the day's cut and a red's cut publish nothing"
                    : $"{product} has a line's branch ({string.Join(", ", lines.Select(l => $"`{l}`"))}): only a release issue that names its version publishes {product} — the day's cut, a red's cut and a preview publish nothing");
            }
        }
        // A debt to main no builder's plan holds: its story is closed, has parts, or stands landed.
        foreach (var (story, branch) in OwesMain.OrderBy(o => o.Key))
        {
            var why = !_byNumber.TryGetValue(story, out var owing) ? "it is closed" : owing.SubIssues > 0 ? "it has sub-issues" : Stages.Landed.Contains(owing.Stage) ? $"it stands in {owing.Stage}" : null;
            if (why is not null) notes.Add($"#{story} owes main the fix it merged into `{branch}`, and no builder carries it: {why} — back in Ready with no sub-issue its carry is made, or it wears `no-carry`");
        }
        foreach (var milestone in Milestones.Where(m => m.Open).OrderBy(m => m.Number))
        {
            if (VersionOf(milestone) is { } named && !Labelled(named.Product) && !Wearing[milestone.Number].Any(IsRelease) && !Passed(named.Product, named.Version))
            {
                notes.Add($"milestone {Quoted(milestone.Title)} reads as {named.Product} {named.Version}, and Harness:Products names no label of {named.Product} — a release issue of it would be no product's");
            }
            if (VersionOf(milestone) is { } past && Lineless(past.Product, past.Version) && !Wearing[milestone.Number].Any(IsRelease))
            {
                notes.Add($"milestone {Quoted(milestone.Title)} reads as {past.Product} {past.Version}, under {past.Product}'s newest version {Newest.GetValueOrDefault(past.Product)}, and {past.Product} never had the line {ReleaseVersion.LineOf(past.Version)} (no `{ReleaseJob.LineBranch(past.Product.ToLowerInvariant(), past.Version)}`, no version of it): it is not cut");
            }
        }
        var releases = issues.Where(i => IsRelease(i) && !Published.Contains(i.Number)).OrderBy(i => i.Number).Select(i => (Issue: i, Product: ProductOf(i.Labels, products))).ToList();
        foreach (var (issue, _) in releases)
        {
            // From its cut on a release goes by what the cut recorded, whatever its pair reads as since.
            if (!Cutting(issue) && Mispaired(issue) is { } why) notes.Add($"release #{issue.Number} ({Titled(issue.Title)}): {why} — no release job takes it until a person fixes it");
            // What hangs from a release is its reds: any other child is in its scope only by the milestone.
            if (Children[issue.Number].Where(c => !red(c) && c.Milestone?.Number != (issue.Milestone?.Number ?? 0)).Select(c => $"#{c.Number}").ToList() is { Count: > 0 } strays)
            {
                var one = strays.Count == 1 ? "s" : "";
                notes.Add(issue.Milestone is null
                    ? $"release #{issue.Number} ({Titled(issue.Title)}): {string.Join(", ", strays)} hang{one} from it — no scope: a release that wears no milestone is a preview, which cuts the default branch as it is"
                    : $"release #{issue.Number} ({Titled(issue.Title)}): {string.Join(", ", strays)} hang{one} from it and wear{one} another milestone or none — no scope of the release, which is the issues that wear its milestone");
            }
        }
        var startable = new List<(string Key, Issue Issue, string Name)>();
        var passed = new List<(Issue Issue, string Name)>();
        foreach (var (issue, product) in releases)
        {
            var name = $"release #{issue.Number} ({Titled(issue.Title)})";
            // One with a build out that no job of this harness takes as it stands is said, armed or not.
            var apart = WalkedElsewhere.Contains(issue.Number) || Moved(issue);
            if (!apart && !Owed(issue) && (!Armed(issue) || !Cutting(issue) && Mispaired(issue) is not null)) continue;
            var here = product is null ? null : Cutter(workers, product) is { Options.Repository: null } worker ? worker : null;
            if (here is not null && !apart && Finishes(issue, here))
            {
                due.TryAdd(here.Options.ReleaseKey!, issue);
                continue;
            }
            if (Stops(issue, workers, holds) is { } stop)
            {
                // What stops a release another machine cuts is said there.
                if (here is not null || stop.Why is ReleaseWait.NoProduct or ReleaseWait.NoWorker or ReleaseWait.Elsewhere or ReleaseWait.Ringless or ReleaseWait.Moved) notes.Add(stop.Note);
                passed.Add((issue, name));
                continue;
            }
            if (here is not null && may(here, issue)) startable.Add((here.Options.ReleaseKey!, issue, name));
            else passed.Add((issue, name));
        }
        var turn = Turn(startable.Select(r => r.Issue));
        foreach (var (key, issue, name) in startable)
        {
            if (turn is null || turn.Number == issue.Number) due.TryAdd(key, issue);
            else notes.Add($"{name} {AwaitsTurn(turn)}");
        }
        foreach (var (issue, name) in passed.Where(p => InItsCut(p.Issue) && !Holds(p.Issue)))
        {
            notes.Add($"{name} gives the turn up: no job runs it, and {(BuildOut(issue) ? "its build is out" : $"the board did not move it in {Markers.ClaimLapse.TotalMinutes:0} min")}");
        }
        return (due, notes);
    }

    // The release of the lowest version under this one that holds it, among these of the product. One at or
    // under the product's newest published version will never publish, and holds nothing. A fix (`X.Y.Z`, Z
    // above 0) is of its line alone: it holds a later fix of that line and no other version, and the newest
    // published version it is measured against is its line's (Passed).
    (Issue Issue, string Version)? Before(IEnumerable<Issue> releases, string version, string product)
    {
        (Issue Issue, string Version)? first = null;
        foreach (var other in releases)
        {
            if (VersionOf(other) is not { } named || ReleaseVersion.Compare(named, version) >= 0) continue;
            var fix = !ReleaseVersion.OpensLine(named);
            if (fix && ReleaseVersion.LineOf(named) != ReleaseVersion.LineOf(version)) continue;
            if (Passed(product, named)) continue;
            if (first is { } lowest && ReleaseVersion.Compare(named, lowest.Version) >= 0) continue;
            first = (other, named);
        }
        return first;
    }

    // A milestone's title as a note quotes it: one line, with no backtick to close the quote.
    static string Quoted(string title)
    {
        return $"`{Titled(title.Replace("`", "", StringComparison.Ordinal))}`";
    }

    // A title is the board's text, whoever wrote it: one line of it, and no more than a note carries.
    static string Titled(string title)
    {
        var line = title.ReplaceLineEndings(" ").Trim();
        return line.Length > 60 ? $"{line[..60]}…" : line;
    }
}

// Why the plan does not cut an armed release now (ReleaseIssues.Stops): it is no one product's; no worker
// of the fleet cuts its product; its product is released from another repository; the workflow it pressed
// is awaited; stories joined its scope after its analysis; a red of its cut is open; its scope or a
// blocker is still to land; what the default branch is owed could not be read; the default branch lacks
// an earlier line's fix; a lower version of its product is still to publish; the check its worker needs
// has no green. With a build out: it is a preview's, walked by whoever asked for it; its ship has not walked
// over the board; its next build waits for a story still to land; its stories are still to be walked; a hand moved it out of its
// cut's stages; no Ring of its product is configured here.
public enum ReleaseWait { NoProduct, NoWorker, Elsewhere, Pressed, Joined, Red, Scope, Unread, Lacks, Earlier, Check, Asker, Ship, NextBuild, Walk, Moved, Ringless }

// A fix release as its stories read it: its issue where there is an open one, its product by name and its
// version (`X.Y.Z`).
public sealed record PatchRelease(int? Release, string Product, string Version)
{
    // The line's branch its stories are built on and merged into, and its cut is made from.
    public string Branch => ReleaseJob.LineBranch(Product.ToLowerInvariant(), Version);
}
