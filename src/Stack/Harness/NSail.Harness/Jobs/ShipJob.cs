// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// A product's published release, walked on the board: every story its commits name ships in its
// version, and every Merged story whose work the release holds moves to Released. A story's work is
// held when each of its merged PRs is: one in the default repository is in the tag's history (or
// carried onto the release branch by a cherry-pick naming it), one in a pinned repository is in the
// version the tag pins (RepositoryOptions.Pin), one in a repository with no pin rides any release.
// A story with no merged PR whose analysis named the commits that already hold its work is held when
// the tag holds each of them, the same way. One with neither is said in the log and on its thread,
// once: what links a PR, and that a hand can move it.
// This product's red-suite story is held when the tag holds its newest fix (RedProductOf).
// A story wearing only another product's area waits for that product's release, and so does another
// product's red-suite story, which holds that product's andon until its own cut ships. The version is
// closed last, and closed is what says the release was walked (SnapshotReader.ReadUnshipped).
// Where an open release issue's milestone names the tag's version (ReleaseIssues), what ships wears that
// milestone, by its number: a story in another open version's milestone keeps it and is named, the
// milestone stays open until the issue closes, and the word on the issue (Markers.ReleaseStamped) is what
// says the release was walked. Any other cut's version is the milestone titled as its tag, never given
// to a story that already wears one while an issue may be a release.
public sealed class ShipJob(WorkItem item, JobContext ctx) : IJob
{
    public WorkItem Item { get; } = item;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var tag = Item.Tag!;
        var p = Item.Product!;
        var dir = await ctx.Workspace.Prepare(slot);
        await using var w = new StreamWriter(logPath, append: true) { AutoFlush = true };
        await ctx.Workspace.Fetch(dir, prune: false, $"+refs/tags/{p}/*:refs/tags/{p}/*");
        var tags = (await Shell.GitOut(ct, dir, "tag", "-l", $"{p}/v*", "--sort=-v:refname")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var last = tags.SkipWhile(t => t != tag).Skip(1).FirstOrDefault();
        var range = last is null ? tag : $"{last}..{tag}";
        var log = await Shell.Git(ct, dir, "log", "--format=%B", range);
        await w.WriteLineAsync($"== ship {tag} (since {last ?? "the first commit"}) on {ctx.Options.Machine}");
        var open = await ctx.Board.Stories(ct);
        var release = Asked(tag, p, open);
        var kept = new List<int>();

        foreach (var n in Named(log, ctx.Names.Key))
        {
            try
            {
                await Stamp(n, tag, release, open, kept, w, ct);
            }
            // A name in a message that is no story (a PR's number, a typo) ships nothing.
            catch (ProviderException e)
            {
                await w.WriteLineAsync($"{ctx.Names.Ref(n)} named, not set: {e.Message}");
            }
        }

        var products = Products().Select(q => q.ToLowerInvariant()).ToHashSet();
        var moved = new List<int>();
        foreach (var story in (await ctx.Board.Stories(ct)).Where(s => s.Stage == Stages.Merged && !Waits(s.Labels, p, products)))
        {
            var red = RedProductOf(story.Title);
            if (red is not null && !string.Equals(red, p, StringComparison.OrdinalIgnoreCase)) continue;
            bool held;
            if (red is not null)
            {
                if (await ctx.LandingOf(story.Number, ct) is not { } fix) continue;
                held = await Holds(fix.Sha, tag, log, dir);
                await w.WriteLineAsync($"{ctx.Names.Ref(story.Number)}: {(held ? "held" : "not held")} by {tag} (its newest fix, {fix.Sha[..8]})");
            }
            else
            {
                var prs = await ctx.Repos.PrsOf(story.Number, "merged", ct);
                IReadOnlyList<Board.StoryComment> comments = prs.Count > 0 ? [] : await ctx.Board.Comments(story.Number, ct);
                var login = await ctx.Repo.Login(ct);
                IReadOnlyList<string> named = prs.Count > 0 ? [] : ctx.Markers.FixOf(comments, login)?.Shas ?? [];
                if (prs.Count == 0 && named.Count == 0)
                {
                    await w.WriteLineAsync($"{ctx.Names.Ref(story.Number)}: no linked merged PR and no named commits, so {tag} cannot hold it");
                    if (!comments.Any(c => ctx.Markers.Says(c, Markers.Unlinked, login)))
                    {
                        var branches = string.Join(" or ", ctx.Options.Repositories.Select(r => r.BranchPrefix).Distinct().Select(b => $"`{b}/{ctx.Names.Key}-N`"));
                        await ctx.Board.Comment(story.Number, $"{HarnessTexts.Fill(ctx.Texts.Unlinked, ("key", ctx.Names.Key), ("branches", branches))} {ctx.Texts.Signature}\n{Markers.Unlinked}");
                    }
                    continue;
                }
                held = true;
                foreach (var pr in prs) held &= await Holds(pr, tag, log, dir, ct);
                foreach (var sha in named) held &= await Holds(sha, tag, log, dir);
                await w.WriteLineAsync($"{ctx.Names.Ref(story.Number)}: {(held ? "held" : "not held")} by {tag} ({string.Join(", ", prs.Select(pr => $"{pr.Repo}#{pr.Number}").Concat(named.Select(sha => sha[..8])))})");
            }
            if (!held) continue;
            await Stamp(story.Number, tag, release, open, kept, w, ct);
            await ctx.Board.SetStage(story.Number, Stages.Released, ct);
            moved.Add(story.Number);
        }

        if (release is null) await ctx.Board.CloseVersion(tag, ct);
        else await Stamped(release.Number, tag, kept, ct);
        SnapshotReader.MarkShipped(tag);
        var keeps = kept.Count == 0 ? "" : $"; {ReleaseBrief.Refs(kept.Order())} shipped in it and keep{(kept.Count == 1 ? "s" : "")} another open version's milestone";
        return new JobOutcome((moved.Count == 0 ? $"{tag} walked: no Merged story it holds" : $"{tag} walked: {string.Join(", ", moved.Select(n => $"#{n}"))} Released") + keeps);
    }

    // The open release issue whose milestone names the tag's version for the product: the walk is of its
    // cut. Null for a preview's cut and a day's, and where no issue is a release.
    Issue? Asked(string tag, string p, IReadOnlyList<Issue> open)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 } label) return null;
        if (Prefixes().FirstOrDefault(q => q.Key.Equals(p, StringComparison.OrdinalIgnoreCase)) is not { Key: { } product, Value: { } prefix }) return null;
        if (ReleaseVersion.Titled(prefix, tag) is not { } version) return null;
        var products = ReleaseIssues.Products(ctx.Options);
        return open.Where(i => i.Has(label) && i.Milestone is not null && string.Equals(ReleaseIssues.ProductOf(i.Labels, products), product, StringComparison.OrdinalIgnoreCase)
            && ReleaseVersion.Titled(prefix, i.Milestone.Title) == version).MinBy(i => i.Number);
    }

    IReadOnlyDictionary<string, string> Prefixes()
    {
        return ReleaseIssues.PrefixesOf(ctx.Options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)));
    }

    // The story ships in the version. An issue's release gives it its own milestone — but for a story in
    // another open milestone that reads as a version, which keeps it and goes to `kept`. Any other cut
    // gives the milestone titled as its tag, and where an issue may be a release, only to a story that
    // wears none: a plan is never written over by a stamp.
    async Task Stamp(int n, string tag, Issue? release, IReadOnlyList<Issue> open, List<int> kept, TextWriter w, CancellationToken ct)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 })
        {
            await ctx.Board.SetVersion(n, tag, ct);
            return;
        }
        var worn = open.FirstOrDefault(s => s.Number == n) is { } read ? read.Milestone : await ctx.Board.MilestoneOf(n, ct);
        if (release?.Milestone is not { } mine)
        {
            if (worn is null) await ctx.Board.SetVersion(n, tag, ct);
            else if (worn.Title != tag) await w.WriteLineAsync($"{ctx.Names.Ref(n)}: keeps the milestone it wears, {tag} is not written over it");
            return;
        }
        if (worn?.Number == mine.Number) return;
        if (worn is { Open: true } && Prefixes().Values.Any(prefix => ReleaseVersion.Titled(prefix, worn.Title) is not null))
        {
            if (!kept.Contains(n)) kept.Add(n);
            await w.WriteLineAsync($"{ctx.Names.Ref(n)}: shipped in {tag} and keeps another open version's milestone");
            return;
        }
        await ctx.Board.SetMilestone(n, mine.Number, ct);
    }

    // The walk of an issue's release is said on the issue, once: its milestone stays open until it closes.
    async Task Stamped(int release, string tag, List<int> kept, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        if ((await ctx.Board.Comments(release, ct)).Any(c => ctx.Markers.Says(c, Markers.ReleaseStamped, login))) return;
        var left = kept.Count == 0 ? "" : HarnessTexts.Fill(ctx.Texts.ReleaseKept, ("stories", ReleaseBrief.Refs(kept.Order())));
        await ctx.Board.Comment(release, $"{HarnessTexts.Fill(ctx.Texts.ReleaseStamped, ("tag", tag), ("kept", left))} {ctx.Texts.Signature}\n{Markers.ReleaseStamped}");
    }

    async Task<bool> Holds(PrRef pr, string tag, string log, string dir, CancellationToken ct)
    {
        if (pr.MergeSha is not { } sha) return false;
        if (ctx.Repos.IsDefault(pr.Repo)) return await Holds(sha, tag, log, dir);
        var repo = ctx.Repos.Of(pr.Repo);
        if (ctx.Repos.OptionsOf(repo).Pin is not { } pin) return true;
        var file = await Shell.Run("git", ["show", $"{tag}:{pin.File}"], dir);
        if (file.ExitCode != 0 || Regex.Match(file.Output, pin.Pattern) is not { Success: true } m) return false;
        return await repo.Holds(pin.Ref.Replace("{version}", m.Groups[1].Value, StringComparison.Ordinal), sha, ct);
    }

    // A commit of the default repository: in the tag's history, or carried by a cherry-pick naming it.
    static async Task<bool> Holds(string sha, string tag, string log, string dir)
    {
        var ancestor = await Shell.Run("git", ["merge-base", "--is-ancestor", sha, tag], dir);
        return ancestor.ExitCode == 0 || log.Contains($"cherry picked from commit {sha}", StringComparison.Ordinal);
    }

    // The product whose red-suite story this title is, among every product with a release; null for any
    // other story. Another product's waits for its own cut; this one's work is its newest fix
    // (StoryLanding): the one story carries every red of its product while open, and an earlier fix
    // shipped with an earlier cut.
    string? RedProductOf(string title)
    {
        return Products().FirstOrDefault(q => title == HarnessTexts.Fill(ctx.Texts.SuiteRedTitle, ("product", q)));
    }

    // Every product a Release worker names, enabled on this machine or not: a product another machine
    // cuts is still that product's, and its stories wait for its own release.
    IEnumerable<string> Products()
    {
        return ctx.Options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)).Select(r => r.Product).OfType<string>();
    }

    // Whether a story waits for another product's release: it wears an area of a product with a
    // release, and not this one's. A story wearing none of them ships with whichever comes first.
    internal static bool Waits(IReadOnlySet<string> labels, string product, IReadOnlySet<string> products)
    {
        var worn = products.Where(q => labels.Contains($"{Labels.AreaPrefix}{q}")).ToList();
        return worn.Count > 0 && !worn.Contains(product);
    }

    // The stories a release's commit messages name (`{key}#{n}`), once each.
    internal static IReadOnlyList<int> Named(string log, string key)
    {
        return Regex.Matches(log, $@"\b{Regex.Escape(key)}#(\d+)").Select(m => int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).Where(n => n > 0).Distinct().Order().ToList();
    }
}
