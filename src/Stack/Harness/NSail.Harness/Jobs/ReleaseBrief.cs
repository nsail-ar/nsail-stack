// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Jobs;

// A release issue (ReleaseIssues) as its cut and its analysis read it: its product and the worker that
// cuts it, the open stories of the board, the issues that wear its milestone (open or closed), what hangs
// from it (its own reds) and every blocker linked to it.
internal sealed record ReleaseBrief(Issue Issue, string Product, WorkerOptions Worker, IReadOnlyList<Issue> Stories, IReadOnlyList<FamilyStory> Children, IReadOnlyList<int> Blockers, string Label, HarnessOptions Options)
{
    // The most stories a list names; past it the list says how many more there are.
    public const int Most = 30;

    // How deep under a story of the scope its tree is followed.
    const int Deepest = 8;

    // The milestone whose issues are the release's, by its number: the one it wears or, from its cut on,
    // the one the cut recorded (Markers.ReleaseMilestone).
    public int? Worn { get; init; }

    // The issues that wear the release's milestone, open or closed, but itself, another release issue —
    // an open one, or one closed with nothing published — and the reds: none for a preview, which wears no milestone.
    public IReadOnlyList<FamilyStory> Members { get; init; } = [];

    // Each of those and everything that hangs from it, however deep, open or closed, with what it hangs
    // from: the release, for the ones that wear its milestone, and one of them that hangs from another is
    // there under both (Descend). With them, under the issue it hangs from, what the closed release issues
    // and the closed reds that wear the milestone left under them (Left): their milestone places it as any
    // closed issue's does — the reading the pass makes of the board (ReleaseIssues.Scope) —, so the
    // analysis, the cut and what the cut must hold read one scope.
    public IReadOnlyList<(FamilyStory Story, int Parent)> Below { get; init; } = [];

    // The closed release issues and the closed reds that wear the milestone: no scope themselves.
    public IReadOnlyList<FamilyStory> Left { get; init; } = [];

    public string Prefix => Worker.TagPrefixOf(Product.ToLowerInvariant());

    // The version its milestone's title names; null for a preview, and for a title that reads as none.
    public string? Version => ReleaseVersion.Titled(Prefix, Issue.Milestone?.Title);

    public string? Tag => Version is { } version ? ReleaseVersion.TagOf(Prefix, version) : null;

    // What the issue asks for, as its analysis records it (Markers.ReleaseAnalyzed): its version, `preview`
    // with no milestone, `none` under a milestone that reads as no version.
    public string Asks => Issue.Milestone is null ? "preview" : Version ?? "none";

    // The release issues that published and are still open while their stories are walked.
    public IReadOnlySet<int> Published { get; init; } = new HashSet<int>();

    // How the product's releases are walked before their version (ProductOptions.Ring); null where they publish at their cut.
    public RingOptions? Ring => Options.RingOf(Product);

    // Where the release issues of such products stand, this one among them (ReleaseRun).
    public IReadOnlyDictionary<int, ReleaseRun> Runs { get; init; } = new Dictionary<int, ReleaseRun>();

    public ReleaseRun Run => Runs.GetValueOrDefault(Issue.Number, ReleaseRun.None);

    // The stories of a fix's scope whose work is whole on its line's branch, with only their carry owed
    // (Carries.Whole), each with that branch, asked of the code host at this read.
    public IReadOnlyDictionary<int, string> WholeOnLine { get; init; } = new Dictionary<int, string>();

    public ReleaseIssues Tree => new(Stories, Label, ReleaseIssues.Products(Options), new HashSet<int>(), i => IsRed(i.Title))
    {
        Above = Below.Where(b => b.Parent != Issue.Number && Stories.All(s => s.Number != b.Story.Number)).DistinctBy(b => b.Story.Number).ToDictionary(b => b.Story.Number, b => b.Parent),
        Worn = Below.Select(b => b.Story).Concat(Left).Where(b => b.Milestone is not null && Stories.All(s => s.Number != b.Number)).DistinctBy(b => b.Number).ToDictionary(b => b.Number, b => b.Milestone!),
        Published = Published,
        Rings = ReleaseIssues.RingsOf(Options),
        Runs = Runs,
        WholeOnLine = WholeOnLine,
        Prefixes = ReleaseIssues.PrefixesOf(Options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase))),
    };

    public bool IsRed(string title)
    {
        return ReleaseJob.IsSuiteRed(Options, title);
    }

    // Null when the story is no open release issue, wears the label of no one product, or no Release
    // worker cuts that product. `recorded`: the milestone its cut recorded, which stands for the one it wears.
    public static async Task<ReleaseBrief?> Read(JobContext ctx, int n, CancellationToken ct, int? recorded = null)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 } label) return null;
        var stories = await ctx.Board.Stories(ct);
        if (stories.FirstOrDefault(i => i.Number == n) is not { } issue || !issue.Has(label)) return null;
        if (ReleaseIssues.ProductOf(issue.Labels, ReleaseIssues.Products(ctx.Options)) is not { } product) return null;
        var cuts = ctx.Options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)
            && string.Equals(w.Product, product, StringComparison.OrdinalIgnoreCase) && (w.Workflow is not null || w.Ships)).ToList();
        if ((cuts.FirstOrDefault(w => w.Enabled) ?? cuts.FirstOrDefault()) is not { } worker) return null;
        var children = await ctx.Board.SubIssues(n, ct);
        var worn = recorded ?? issue.Milestone?.Number;
        var asking = worn is null ? [] : (await ctx.Board.Wearing(worn.Value, label, ct)).Select(r => r.Number).ToHashSet();
        var wearers = worn is null ? [] : await ctx.Board.Wearing(worn.Value, null, ct);
        IReadOnlyList<FamilyStory> members = [.. wearers.Where(m => m.Number != n && !ReleaseJob.IsSuiteRed(ctx.Options, m.Title) && !asking.Contains(m.Number))];
        IReadOnlyList<FamilyStory> left = [.. wearers.Where(m => m.Number != n && !m.Open && (ReleaseJob.IsSuiteRed(ctx.Options, m.Title) || asking.Contains(m.Number)))];
        var under = left.Count == 0 ? [] : await Descend(ctx.Board, n, left, stories, ct);
        var blockers = await ctx.Board.BlockedBy(n, ct);
        IReadOnlyList<(FamilyStory Story, int Parent)> below = [.. await Descend(ctx.Board, n, members, stories, ct), .. under.Where(b => b.Parent != n)];
        return new ReleaseBrief(issue, product, worker, stories, children, blockers, label, ctx.Options)
        {
            WholeOnLine = await Whole(ctx, product, worker, issue, [.. below.Select(b => b.Story.Number), .. issue.OpenBlockers], stories, ct),
            Worn = worn,
            Members = members,
            Below = below,
            Left = left,
            Published = await PublishedOf(ctx, stories.Where(i => i.Number != n && i.Has(label)), ct),
            Runs = await ReleaseRun.All(ctx.Board, ctx.Options, ctx.Markers, ctx.Repo.Login, stories, ct),
        };
    }

    static async Task<IReadOnlyDictionary<int, string>> Whole(JobContext ctx, string product, WorkerOptions worker, Issue release, IReadOnlyCollection<int> scope, IReadOnlyList<Issue> stories, CancellationToken ct)
    {
        var whole = new Dictionary<int, string>();
        if (ReleaseVersion.Titled(worker.TagPrefixOf(product.ToLowerInvariant()), release.Milestone?.Title) is not { } version || ReleaseVersion.OpensLine(version)) return whole;
        var line = ReleaseJob.LineBranch(product.ToLowerInvariant(), version);
        foreach (var story in stories.Where(s => scope.Contains(s.Number) && !s.Has(Labels.NoCarry) && !Stages.Landed.Contains(s.Stage)))
        {
            if (!await Carries.Whole(ctx.Repos, ctx.Names, story, ct)) continue;
            if ((await Carries.Owed(ctx.Repos, ctx.Board, ctx.Markers, ctx.Names, story.Number, ct)).Any(pr => pr.Base == line)) whole[story.Number] = line;
        }
        return whole;
    }

    // Those of these release issues that stand where stories are walked and say they published.
    public static async Task<IReadOnlySet<int>> PublishedOf(JobContext ctx, IEnumerable<Issue> releases, CancellationToken ct)
    {
        var published = new HashSet<int>();
        foreach (var other in releases.Where(i => i.Stage == Stages.Qa))
        {
            if (await ReleaseIssues.SaysPublished(ctx.Board, other.Number, ctx.Markers, await ctx.Repo.Login(ct), ct)) published.Add(other.Number);
        }
        return published;
    }

    // The read of the open stories holds no closed one, and a closed story's merge is scope as an open
    // one's is: the board is asked for what hangs from each story that has sub-issues — an open one says
    // so in the read, a closed one where the board gave its count, and is asked where it gave none.
    // `members`: the issues that wear the release's milestone, laid as if they hung from it.
    static async Task<IReadOnlyList<(FamilyStory Story, int Parent)>> Descend(IBoard board, int n, IReadOnlyList<FamilyStory> members, IReadOnlyList<Issue> stories, CancellationToken ct)
    {
        var open = stories.ToDictionary(s => s.Number);
        var asked = new HashSet<int> { n };
        var below = members.Where(c => c.Number != n).DistinctBy(c => c.Number).Select(c => (Story: c, Parent: n, Depth: 1)).ToList();
        for (var at = 0; at < below.Count; at++)
        {
            var (story, _, depth) = below[at];
            var has = open.TryGetValue(story.Number, out var read) ? read.SubIssues > 0 : story.SubIssues != 0;
            if (!has || depth >= Deepest || !asked.Add(story.Number)) continue;
            below.AddRange((await board.SubIssues(story.Number, ct)).Where(c => c.Number != n).Select(c => (c, story.Number, depth + 1)));
        }
        return [.. below.Select(b => (b.Story, b.Parent))];
    }

    // The open stories under this one, however deep, through the closed ones between them.
    public IReadOnlyList<Issue> Under(int story)
    {
        var within = new HashSet<int> { story };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var (below, parent) in Below)
            {
                if (within.Contains(parent) && within.Add(below.Number)) grew = true;
            }
        }
        return [.. Stories.Where(s => s.Number != story && within.Contains(s.Number))];
    }

    // Every story the release names: what wears its milestone, open or closed, with what hangs from each,
    // however deep, what a closed release issue or red of the milestone left under it, and what blocks it.
    public IReadOnlySet<int> Scope()
    {
        var scope = Below.Select(b => b.Story.Number).Concat(Blockers).ToHashSet();
        scope.Remove(Issue.Number);
        return scope;
    }

    // The stories the commits that reach the product name since `last` up to `sha`, out of the release's
    // scope: what the default branch carries beyond it. None with no release before it.
    public async Task<IReadOnlyList<int>> Beyond(string dir, string? last, string sha, string key, CancellationToken ct)
    {
        if (last is null) return [];
        var file = Path.Combine(dir, Worker.Paths ?? "");
        string[] paths = File.Exists(file) ? [.. (await File.ReadAllLinesAsync(file, ct)).Select(l => l.Trim()).Where(l => l.Length > 0)] : [];
        var scope = Scope();
        return (await Named(dir, last, sha, key, paths, ct)).Where(n => n != Issue.Number && !scope.Contains(n)).ToList();
    }

    // The stories the commits of `last..sha` name, those that touch the paths when any is given.
    public static async Task<IReadOnlyList<int>> Named(string dir, string last, string sha, string key, string[] paths, CancellationToken ct)
    {
        var log = await Shell.Run("git", ["log", "--format=%B", $"{last}..{sha}", "--", .. paths], dir, new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(1), ct: ct, stdoutOnly: true);
        return log.ExitCode == 0 ? ShipJob.Named(log.Output, key) : [];
    }

    // Whether it asks for a fix of a line (`X.Y.Z`, Z above 0): built on the line's branch and cut from it.
    public bool Fix => Version is { } version && !ReleaseVersion.OpensLine(version);

    // The open epics of the product the cut would ship half done: the default branch is cut whole, so the
    // stories of an epic that merged and no release holds yet (`Merged`) go in this cut, while others of it
    // are still to merge and are not this release's (`Outside`: they wear another milestone, or none that
    // places them here). An epic may span two versions on purpose: whether it holds the release is its
    // analysis's to say. One whose merged stories all shipped before has nothing in this cut. A fix ships
    // none: what merged into the default branch is not in its cut.
    public IReadOnlyList<(Issue Epic, IReadOnlyList<Issue> Merged, IReadOnlyList<Issue> Outside)> HalfEpics()
    {
        if (Fix) return [];
        var labels = ReleaseIssues.Products(Options).GetValueOrDefault(Product) ?? [];
        var tree = Tree;
        var half = new List<(Issue, IReadOnlyList<Issue>, IReadOnlyList<Issue>)>();
        foreach (var epic in Stories.Where(s => s.SubIssues > 0 && !s.Has(Label) && !IsRed(s.Title)).OrderBy(s => s.Number))
        {
            var children = Stories.Where(s => s.Parent == epic.Number && s.SubIssues == 0).OrderBy(s => s.Number).ToList();
            if (!labels.Any(epic.Has) && !children.Any(c => labels.Any(c.Has))) continue;
            var merged = children.Where(c => c.Stage == Stages.Merged).ToList();
            var outside = children.Where(c => !Stages.Landed.Contains(c.Stage) && tree.ReleaseOf(c)?.Number != Issue.Number).ToList();
            if (merged.Count > 0 && outside.Count > 0) half.Add((epic, merged, outside));
        }
        return half;
    }

    // Each of these that is a story, with its title: an open one's from the read, a closed one's asked
    // for. A number that names no story (a pull request, a typo) is left out.
    public async Task<IReadOnlyList<(int Number, string Title)>> Titled(IBoard board, IEnumerable<int> numbers, CancellationToken ct)
    {
        var titled = new List<(int, string)>();
        foreach (var n in numbers)
        {
            if (Stories.FirstOrDefault(s => s.Number == n) is { } open)
            {
                titled.Add((n, open.Title));
                continue;
            }
            try
            {
                titled.Add((n, (await board.Story(n, ct)).Title));
            }
            catch (ProviderException)
            {
            }
        }
        return titled;
    }

    // The titles under their references, fenced: a title is the board's text, whoever wrote it.
    public static string Titles(StoryNames names, IEnumerable<(int Number, string Title)> stories)
    {
        return Untrusted.Fence(string.Join('\n', stories.Select(s => $"{names.Ref(s.Number)} — {s.Title.ReplaceLineEndings(" ")}")));
    }

    public static string Refs(IEnumerable<int> stories)
    {
        return string.Join(", ", stories.Select(n => $"#{n}"));
    }
}
