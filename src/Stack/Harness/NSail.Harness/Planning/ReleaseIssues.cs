// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Planning;

// A release asked by an issue: an open issue wearing the release label (BoardOptions.ReleaseLabel) and
// the label of exactly one product (Harness:Products). It is no story but the epic of its stories: its
// analysis takes it in Analyze and nothing else does but its product's release job, once it is armed —
// it stands in Ready under no hold — and its scope is resolved. The job moves it to In-Progress when its
// cut starts, where it is still that job's alone while the release runs: until it publishes or is held.
// Published (Markers.ReleasePublished, the one thing that says so), it waits open where stories are
// walked (Stages.Qa), never cut again, and the keeper that closes an epic whose children are all closed
// closes it: its state is whether the version is walked.
// The scope is every story that hangs from it, however deep, and every story that blocks it. A story is
// resolved when it is closed or has landed (Stages.Landed; in a pinned repository, once a release of it
// holds the merge), one with stories of its own when each of them is, a sub-issue the board does not
// read (another repository's) when it closes, and another release when it publishes. A closed story
// between two open ones hides nothing: the tree goes on through it (Above). The reds its own cut files
// hang from it too and are no scope.
// The version is what the board's version field says on it (`X.Y.Z`, `X.Y` for its `.0`); with none it
// is a preview, numbered as a day's cut is. Among a product's issues the lower version publishes first,
// and of two previews the older issue.
// While the label is set, no builder takes a story whose ancestor is blocked: by a blocker of its own
// not yet resolved — a release that blocks counts once its cut started — or, the ancestor being a
// release, by a release of the same product that opens an earlier line (`X.Y.0`) and has not started
// its cut nor published. The `blocked` label says nothing here: only the links do. What is held is a
// story's start: a round on its open PR goes on, and so does a red's fix, whatever it hangs from.
public sealed class ReleaseIssues(IReadOnlyList<Issue> issues, string? label, IReadOnlyDictionary<string, IReadOnlyCollection<string>> products, IReadOnlySet<int> awaitingRelease, Func<Issue, bool> red)
{
    readonly Dictionary<int, Issue> _byNumber = issues.ToDictionary(i => i.Number);
    ILookup<int, Issue>? _children;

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

    // The release issues that published and are still open while their stories are walked
    // (SnapshotReader.ReadPublished): each counts as published wherever a closed one did.
    public IReadOnlySet<int> Published { get; init; } = new HashSet<int>();

    // Whether the release job said on the issue that its cut published.
    public static async Task<bool> SaysPublished(IBoard board, int issue, Markers markers, string login, CancellationToken ct)
    {
        return (await board.Comments(issue, ct)).Any(c => markers.Says(c, Markers.ReleasePublished, login));
    }

    // The products a Release worker of the fleet cuts from the default repository, on this machine or
    // another (PlannerOptions.ReleaseProducts): an armed issue of any other is nobody's, and is said.
    public IReadOnlyCollection<string> Cut { get; init; } = [];

    // Each product's newest published version (`X.Y.Z`), where the read holds one.
    public IReadOnlyDictionary<string, string> Newest { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // The stories whose fix merged into a line's branch and is still owed to the default one, each with that
    // branch (BoardSnapshot.OwesMain).
    public IReadOnlyDictionary<int, string> OwesMain { get; init; } = new Dictionary<int, string>();

    // The story that owes the default branch a fix made on an earlier line of the product, and that line: a
    // release that opens a later line is cut from that branch, and would publish without the fix.
    (int Story, string Line)? Lacks(Issue release, string product)
    {
        if (ReleaseVersion.Read(release.Version) is not { } version || !ReleaseVersion.OpensLine(version)) return null;
        var prefix = ReleaseJob.BranchPrefix(product.ToLowerInvariant());
        foreach (var (story, branch) in OwesMain.OrderBy(o => o.Key))
        {
            if (!branch.StartsWith(prefix, StringComparison.Ordinal) || ReleaseVersion.Read(branch[prefix.Length..]) is not { } line) continue;
            if (ReleaseVersion.LineBefore(line, version)) return (story, ReleaseVersion.LineOf(line));
        }
        return null;
    }

    // Each line's newest published version, by product and line (`{product}/{X.Y}`), where the read holds one.
    public IReadOnlyDictionary<string, string> NewestOfLine { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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

    // The nearest release the story hangs from, through whatever stands between them.
    public Issue? ReleaseOf(Issue story)
    {
        if (label is null) return null;
        var seen = new HashSet<int> { story.Number };
        for (var above = Over(story); above is not null && seen.Add(above.Number); above = Over(above))
        {
            if (IsRelease(above)) return above;
        }
        return null;
    }

    // The fix release the story belongs to (ReleaseOf): one of a single product whose version is past its
    // line's first (third number above 0). Its stories are built on that line's branch. Null for any other story.
    public PatchRelease? PatchOf(Issue story)
    {
        if (ReleaseOf(story) is not { } release || ReleaseVersion.Read(release.Version) is not { } version || ReleaseVersion.OpensLine(version)) return null;
        return ProductOf(release.Labels, products) is { } product ? new PatchRelease(release.Number, product, version) : null;
    }

    // The same as a job asks it, off the board as it stands: the closed issues between the story and its
    // release are followed as a pass follows them (SnapshotReader.ReadAbove).
    public static async Task<PatchRelease?> PatchOf(IBoard board, HarnessOptions options, int story, CancellationToken ct)
    {
        if (options.Board.ReleaseLabel is not { Length: > 0 } label) return null;
        var issues = await board.Stories(ct);
        if (issues.FirstOrDefault(i => i.Number == story) is not { } issue) return null;
        var open = issues.Select(i => i.Number).ToHashSet();
        var above = new Dictionary<int, int>();
        for (var (at, depth) = (issue.Parent, 0); depth < AboveMost && at != 0 && !open.Contains(at) && !above.ContainsKey(at); depth++)
        {
            above[at] = (await board.Parent(at, ct))?.Number ?? 0;
            at = above[at];
        }
        return new ReleaseIssues(issues, label, Products(options), new HashSet<int>(), _ => false) { Above = above }.PatchOf(issue);
    }

    // How many closed issues in a row a job follows above a story.
    const int AboveMost = 6;

    bool Resolved(Issue story, HashSet<int> seen)
    {
        if (!seen.Add(story.Number)) return true;
        if (IsRelease(story)) return Published.Contains(story.Number);
        if (story.SubIssues > 0) return story.OpenSubIssues <= Children[story.Number].Count(c => c.Parent == story.Number) && Children[story.Number].All(c => Resolved(c, seen));
        return Stages.Landed.Contains(story.Stage) && !awaitingRelease.Contains(story.Number);
    }

    // What the release's cut still waits for: the stories of its scope not yet resolved.
    public IReadOnlyList<string> Waits(Issue release)
    {
        var hung = Children[release.Number].ToList();
        var waits = hung.Where(c => !red(c) && !Resolved(c, [])).Select(c => $"#{c.Number}").ToList();
        if (release.OpenSubIssues > hung.Count(c => c.Parent == release.Number)) waits.Add("a sub-issue the board does not read");
        waits.AddRange(release.OpenBlockers.Where(b => b != release.Number).Distinct().Order()
            .Where(b => !_byNumber.TryGetValue(b, out var blocker) || !Resolved(blocker, [])).Select(b => $"#{b}"));
        return waits.Distinct().ToList();
    }

    // Why no builder takes the story yet — an ancestor of it is blocked — or null.
    public string? Blocked(Issue story)
    {
        if (label is null || red(story)) return null;
        var seen = new HashSet<int> { story.Number };
        for (var above = Over(story); above is not null && seen.Add(above.Number); above = Over(above))
        {
            // What hangs from a red is its fix, which the release it hangs from waits for.
            if (red(above)) return null;
            var kind = IsRelease(above) ? "release" : "epic";
            foreach (var b in above.OpenBlockers.Where(b => b != above.Number).Distinct().Order())
            {
                // A blocker that hangs from the blocked one is part of it: it holds the cut, never its own building.
                if (b == story.Number || _byNumber.TryGetValue(b, out var inside) && Under(inside, above)) continue;
                if (_byNumber.TryGetValue(b, out var blocker) && (IsRelease(blocker) && blocker.Stage == Stages.InProgress || Resolved(blocker, []))) continue;
                return $"#{story.Number} waits: its {kind} #{above.Number} is blocked by #{b}";
            }
            if (IsRelease(above) && !Published.Contains(above.Number) && Earlier(above) is { } earlier)
            {
                return $"#{story.Number} waits: its release #{above.Number} is blocked by #{earlier.Issue.Number} ({earlier.Version} has not cut its branch)";
            }
        }
        return null;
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

    // The release of the same product that opens the earliest line before this one's and has neither
    // started its cut nor published.
    (Issue Issue, string Version)? Earlier(Issue release)
    {
        if (ProductOf(release.Labels, products) is not { } product || ReleaseVersion.Read(release.Version) is not { } version) return null;
        (Issue Issue, string Version)? first = null;
        foreach (var other in issues.Where(i => i.Number != release.Number && IsRelease(i) && i.Stage != Stages.InProgress && !Published.Contains(i.Number) && ProductOf(i.Labels, products) == product))
        {
            if (ReleaseVersion.Read(other.Version) is not { } named || !ReleaseVersion.OpensLine(named) || !ReleaseVersion.LineBefore(named, version)) continue;
            if (Newest.TryGetValue(product, out var published) && ReleaseVersion.Compare(published, named) >= 0) continue;
            if (first is { } lowest && ReleaseVersion.Compare(named, lowest.Version) >= 0) continue;
            first = (other, named);
        }
        return first;
    }

    // Per release key, the armed issue its worker cuts now, and what the plan says of the armed ones
    // that wait. `holds`: the keys whose cut waits for the check it needs, and why.
    public (IReadOnlyDictionary<string, Issue> Due, IReadOnlyList<string> Notes) Plan(IReadOnlyList<Worker> workers, IReadOnlyDictionary<string, string> holds)
    {
        var due = new Dictionary<string, Issue>();
        var notes = new List<string>();
        if (label is null) return (due, notes);
        var releases = issues.Where(i => IsRelease(i) && !Published.Contains(i.Number)).OrderBy(i => i.Number).Select(i => (Issue: i, Product: ProductOf(i.Labels, products))).ToList();
        // A version field of another type reads as no version, which would cut each of them as a preview.
        if (releases.Where(r => r.Issue.VersionMistyped).Select(r => $"#{r.Issue.Number}").ToList() is { Count: > 0 } mistyped)
        {
            notes.Add($"the board's version field (Board:VersionField) is no text field: the version of {string.Join(", ", mistyped)} cannot be read — no release job takes them");
        }
        foreach (var (issue, product) in releases.Where(r => Armed(r.Issue) && !r.Issue.VersionMistyped))
        {
            var name = $"release #{issue.Number} ({Titled(issue.Title)})";
            if (product is null)
            {
                notes.Add($"{name} wears the label of no product, or of several — no release job takes it");
                continue;
            }
            if (workers.FirstOrDefault(w => Cuts(w, product)) is not { Options.ReleaseKey: { } key } worker)
            {
                // A worker another machine runs cuts it there: only a product no worker of the fleet cuts is said.
                if (!Cut.Contains(product, StringComparer.OrdinalIgnoreCase))
                {
                    notes.Add($"{name} is {product}'s, which no Release worker cuts from the default repository (a worker's Product is the product's name in Harness:Products) — no release job takes it");
                }
                continue;
            }
            if (worker.Options.Repository is { } elsewhere)
            {
                notes.Add($"{name} is {product}'s, released from {elsewhere}: a release issue cuts only a product of the default repository — no release job takes it");
                continue;
            }
            // The red its cut found is the red's job's, which takes the release to its cut with it: beside
            // an open one, whoever holds it, the suite is not run again at every new head.
            if (Children[issue.Number].FirstOrDefault(red) is { } lit)
            {
                notes.Add($"{name} waits for its red #{lit.Number}");
                continue;
            }
            if (Waits(issue) is { Count: > 0 } waits)
            {
                notes.Add($"{name} waits for {string.Join(", ", waits)}");
                continue;
            }
            if (Lacks(issue, product) is { } owed)
            {
                notes.Add($"release #{issue.Number} waits for #{owed.Story}: main lacks the fix of {owed.Line}");
                continue;
            }
            var others = releases.Where(r => r.Issue.Number != issue.Number && string.Equals(r.Product, product, StringComparison.OrdinalIgnoreCase)).Select(r => r.Issue);
            if (ReleaseVersion.Read(issue.Version) is { } version && Before(others, version, product) is { } earlier)
            {
                notes.Add($"release #{issue.Number} waits for #{earlier.Issue.Number} ({earlier.Version}) to publish");
                continue;
            }
            // A fix is cut from its line's branch, where the check runs inside its job: its word on main holds no fix.
            if (!(ReleaseVersion.Read(issue.Version) is { } asked && !ReleaseVersion.OpensLine(asked)) && holds.TryGetValue(key, out var why))
            {
                notes.Add($"{name} waits for its {worker.Options.Needs} check: {why}");
                continue;
            }
            due.TryAdd(key, issue);
        }
        return (due, notes);
    }

    // The release of the lowest version under this one that holds it, among these of the product. One at or
    // under the product's newest published version will never publish, and holds nothing. A fix (`X.Y.Z`, Z
    // above 0) is of its line alone: it holds a later fix of that line and no other version, and the newest
    // published version it is measured against is its line's.
    (Issue Issue, string Version)? Before(IEnumerable<Issue> releases, string version, string product)
    {
        (Issue Issue, string Version)? first = null;
        foreach (var other in releases)
        {
            if (ReleaseVersion.Read(other.Version) is not { } named || ReleaseVersion.Compare(named, version) >= 0) continue;
            var fix = !ReleaseVersion.OpensLine(named);
            if (fix && ReleaseVersion.LineOf(named) != ReleaseVersion.LineOf(version)) continue;
            var newest = fix ? NewestOfLine.GetValueOrDefault($"{product}/{ReleaseVersion.LineOf(named)}") : Newest.GetValueOrDefault(product);
            if (newest is not null && ReleaseVersion.Compare(named, newest) <= 0) continue;
            if (first is { } lowest && ReleaseVersion.Compare(named, lowest.Version) >= 0) continue;
            first = (other, named);
        }
        return first;
    }

    // A title is the board's text, whoever wrote it: one line of it, and no more than a note carries.
    static string Titled(string title)
    {
        var line = title.ReplaceLineEndings(" ").Trim();
        return line.Length > 60 ? $"{line[..60]}…" : line;
    }
}

// A fix release as its stories read it: its issue, its product by name and its version (`X.Y.Z`).
public sealed record PatchRelease(int Release, string Product, string Version)
{
    // The line's branch its stories are built on and merged into, and its cut is made from.
    public string Branch => ReleaseJob.LineBranch(Product.ToLowerInvariant(), Version);
}
