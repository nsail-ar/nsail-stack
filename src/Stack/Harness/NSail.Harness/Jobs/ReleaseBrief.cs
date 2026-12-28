// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Jobs;

// A release issue (ReleaseIssues) as its cut and its analysis read it: its product and the worker that
// cuts it, the open stories of the board, what hangs from it (open or closed, its own reds among them)
// and every blocker linked to it.
internal sealed record ReleaseBrief(Issue Issue, string Product, WorkerOptions Worker, IReadOnlyList<Issue> Stories, IReadOnlyList<FamilyStory> Children, IReadOnlyList<int> Blockers, string Label, HarnessOptions Options)
{
    // The most stories a list names; past it the list says how many more there are.
    public const int Most = 30;

    // How deep under the release its tree is followed.
    const int Deepest = 8;

    // Everything that hangs from the release, however deep, open or closed, each with what it hangs from
    // and a parent before its own (Descend).
    public IReadOnlyList<(FamilyStory Story, int Parent)> Below { get; init; } = [];

    public string Prefix => Worker.TagPrefixOf(Product.ToLowerInvariant());

    // The version its field names; null for a preview, and for a field that reads as none.
    public string? Version => ReleaseVersion.Read(Issue.Version);

    public string? Tag => Version is { } version ? ReleaseVersion.TagOf(Prefix, version) : null;

    // The release issues that published and are still open while their stories are walked.
    public IReadOnlySet<int> Published { get; init; } = new HashSet<int>();

    public ReleaseIssues Tree => new(Stories, Label, ReleaseIssues.Products(Options), new HashSet<int>(), i => IsRed(i.Title))
    {
        Above = Below.Where(b => Stories.All(s => s.Number != b.Story.Number)).ToDictionary(b => b.Story.Number, b => b.Parent),
        Published = Published,
    };

    // The stories that hang from it but the reds its own cut filed.
    public IReadOnlyList<FamilyStory> Hung => [.. Children.Where(c => !IsRed(c.Title))];

    public bool IsRed(string title)
    {
        return ReleaseJob.IsSuiteRed(Options, title);
    }

    // Null when the story is no open release issue, wears the label of no one product, or no Release
    // worker cuts that product.
    public static async Task<ReleaseBrief?> Read(JobContext ctx, int n, CancellationToken ct)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 } label) return null;
        var stories = await ctx.Board.Stories(ct);
        if (stories.FirstOrDefault(i => i.Number == n) is not { } issue || !issue.Has(label)) return null;
        if (ReleaseIssues.ProductOf(issue.Labels, ReleaseIssues.Products(ctx.Options)) is not { } product) return null;
        var cuts = ctx.Options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)
            && string.Equals(w.Product, product, StringComparison.OrdinalIgnoreCase) && (w.Workflow is not null || w.Ships)).ToList();
        if ((cuts.FirstOrDefault(w => w.Enabled) ?? cuts.FirstOrDefault()) is not { } worker) return null;
        var children = await ctx.Board.SubIssues(n, ct);
        return new ReleaseBrief(issue, product, worker, stories, children, await ctx.Board.BlockedBy(n, ct), label, ctx.Options)
        {
            Below = await Descend(ctx.Board, n, children, stories, ct),
            Published = await PublishedOf(ctx, stories.Where(i => i.Number != n && i.Has(label)), ct),
        };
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
    static async Task<IReadOnlyList<(FamilyStory Story, int Parent)>> Descend(IBoard board, int n, IReadOnlyList<FamilyStory> children, IReadOnlyList<Issue> stories, CancellationToken ct)
    {
        var open = stories.ToDictionary(s => s.Number);
        var seen = new HashSet<int> { n };
        var below = children.Where(c => seen.Add(c.Number)).Select(c => (Story: c, Parent: n, Depth: 1)).ToList();
        for (var at = 0; at < below.Count; at++)
        {
            var (story, _, depth) = below[at];
            var has = open.TryGetValue(story.Number, out var read) ? read.SubIssues > 0 : story.SubIssues != 0;
            if (!has || depth >= Deepest) continue;
            below.AddRange((await board.SubIssues(story.Number, ct)).Where(c => seen.Add(c.Number)).Select(c => (c, story.Number, depth + 1)));
        }
        return [.. below.Select(b => (b.Story, b.Parent))];
    }

    // The open stories under this one, however deep, through the closed ones between them.
    public IReadOnlyList<Issue> Under(int story)
    {
        var under = new List<Issue>();
        var within = new HashSet<int> { story };
        foreach (var (below, parent) in Below)
        {
            if (!within.Contains(parent)) continue;
            within.Add(below.Number);
            if (Stories.FirstOrDefault(s => s.Number == below.Number) is { } open) under.Add(open);
        }
        return under;
    }

    // Every story the release names: what hangs from it, however deep, open or closed, and what blocks it.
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

    // The open epics of the product, out of the release's scope, some of whose children have landed and some have not.
    public IReadOnlyList<Issue> HalfEpics()
    {
        var labels = ReleaseIssues.Products(Options).GetValueOrDefault(Product) ?? [];
        var scope = Scope();
        var half = new List<Issue>();
        foreach (var epic in Stories.Where(s => s.SubIssues > 0 && !s.Has(Label) && !scope.Contains(s.Number)))
        {
            var children = Stories.Where(s => s.Parent == epic.Number).ToList();
            if (!labels.Any(epic.Has) && !children.Any(c => labels.Any(c.Has))) continue;
            var landed = epic.OwnPercent > 0 || children.Any(c => Stages.Landed.Contains(c.Stage));
            if (landed && children.Any(c => !Stages.Landed.Contains(c.Stage))) half.Add(epic);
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
