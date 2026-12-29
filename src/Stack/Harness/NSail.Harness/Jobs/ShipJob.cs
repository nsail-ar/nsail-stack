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
// Where an issue may be a release (ReleaseIssues) a milestone is a plan too, and the stamp writes over
// none that is open: a story the range only names is stamped when it has landed, is this product's or
// no product's and wears no milestone; a Merged story the tag holds, when it wears none or a closed one;
// one that keeps an open milestone that is not this cut's is named. Where an open release issue
// published the tag, or its milestone names the tag's version, the stamp is the milestone its cut
// recorded, else the one it wears, by its number: it stays open until the issue closes, and the word on
// the issue (Markers.ReleaseStamped) is what says the release was walked. A preview the tag is the cut of (Markers.ReleaseCut) is told the walk and the tag, whose
// milestone's stories it waits for.
// The build a release publishes before its version (ReleaseRun) is walked the same way, and closes nothing: what went
// in it is this release's to walk, whatever milestone that is no version's it wears, but a story planned for another
// open version stays Merged, for that one. The word on the issue (Markers.BuildShipped) says the build was walked and
// which stories it brought. The version that follows finds them moved, and leaves those of another version the same.
public sealed class ShipJob(WorkItem item, JobContext ctx) : IJob
{
    public WorkItem Item { get; } = item;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var tag = Item.Tag!;
        var p = Item.Product!;
        SnapshotReader.Walking(tag);
        var dir = await ctx.Workspace.Prepare(slot);
        await ReleaseJob.Sight(ctx.Repos, dir);
        await using var w = new StreamWriter(logPath, append: true) { AutoFlush = true };
        await ctx.Workspace.Fetch(dir, prune: false, $"+refs/tags/{p}/*:refs/tags/{p}/*");
        string[] tags = [.. (await Shell.GitOut(ct, dir, "tag", "-l", $"{p}/v*", "--sort=-v:refname")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => !ReleaseVersion.PreRelease(t))];
        var build = ReleaseVersion.PreRelease(tag);
        var open = await ctx.Board.Stories(ct);
        var building = build ? await Building(tag, open, ct) : null;
        if (build && building is null) return new JobOutcome($"{tag}: no open release waits for its walk over the board", Idle: true);
        // A build brings what came after the one before it, or after the product's last version under its own.
        var last = !build ? tags.SkipWhile(t => t != tag).Skip(1).FirstOrDefault()
            : building!.Value.Before ?? tags.FirstOrDefault(t => ReleaseVersion.Read(t[$"{p}/v".Length..]) is { } v && ReleaseVersion.BuildOf($"{p}/", tag) is { } of && ReleaseVersion.Compare(v, of) < 0);
        var range = last is null ? tag : $"{last}..{tag}";
        var log = await Shell.Git(ct, dir, "log", "--format=%B", range);
        await w.WriteLineAsync($"== ship {tag} (since {last ?? "the first commit"}) on {ctx.Options.Machine}");
        var release = building is var (built, stamps, _) ? (built, stamps) : await Asked(tag, p, open, ct);
        var brought = new SortedSet<int>();
        var kept = new List<int>();
        var products = Products().Select(q => q.ToLowerInvariant()).ToHashSet();

        foreach (var n in Named(log, ctx.Names.Key))
        {
            try
            {
                if (await Stamp(n, tag, release?.Milestone, open, true, p, products, kept, w, ct)
                    || build && open.FirstOrDefault(s => s.Number == n) is { } story && Stages.Landed.Contains(story.Stage) && !Waits(story.Labels, p, products)
                        && (story.Milestone?.Number == release!.Value.Milestone || OfNoVersion(story))) brought.Add(n);
            }
            // A name in a message that is no story (a PR's number, a typo) ships nothing.
            catch (ProviderException e)
            {
                await w.WriteLineAsync($"{ctx.Names.Ref(n)} named, not set: {e.Message}");
            }
        }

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
                foreach (var pr in prs.Where(pr => !Paired(pr))) held &= await Holds(pr, tag, log, dir, ct);
                held &= await HoldsEitherHalf(prs.Where(Paired).ToList(), tag, log, dir, ct);
                foreach (var sha in named) held &= await Holds(sha, tag, log, dir);
                await w.WriteLineAsync($"{ctx.Names.Ref(story.Number)}: {(held ? "held" : "not held")} by {tag} ({string.Join(", ", prs.Select(pr => $"{pr.Repo}#{pr.Number}").Concat(named.Select(sha => sha[..8])))})");
            }
            if (!held) continue;
            if (release is { } mine && (build || ctx.Options.RingOf(p) is not null) && story.Milestone is { Open: true } planned && planned.Number != mine.Milestone && !OfNoVersion(story))
            {
                kept.Add(story.Number);
                await w.WriteLineAsync($"{ctx.Names.Ref(story.Number)}: in {tag}, and stays Merged for {planned.Title}, the version it is planned for");
                continue;
            }
            await Stamp(story.Number, tag, release?.Milestone, open, false, p, products, kept, w, ct);
            await ctx.Board.SetStage(story.Number, Stages.Released, ct);
            moved.Add(story.Number);
        }

        if (build)
        {
            brought.UnionWith(moved);
            await Shipped(release!.Value.Issue.Number, tag, brought, kept.Where(k => !brought.Contains(k)).ToList(), ct);
            return new JobOutcome($"{tag} walked over the board: {(brought.Count == 0 ? "no story it brings" : ReleaseBrief.Refs(brought))} to be walked");
        }

        var overtaken = SnapshotReader.OvertakenBy(tag);
        foreach (var older in overtaken)
        {
            await Walked(older, await Asked(older, p, open, ct), [], p, open, dir, ct);
            await w.WriteLineAsync($"{older}: its own walk never finished here, and ends with {tag}'s");
        }
        await Walked(tag, release, kept, p, open, dir, ct);
        var keeps = kept.Count == 0 ? "" : $"; {ReleaseBrief.Refs(kept.Order())} shipped in it and keep{(kept.Count == 1 ? "s" : "")} another open milestone";
        var past = overtaken.Count == 0 ? "" : $"; {string.Join(", ", overtaken)} ended with it, its own walk never finished here";
        return new JobOutcome((moved.Count == 0 ? $"{tag} walked: no Merged story it holds" : $"{tag} walked: {string.Join(", ", moved.Select(n => $"#{n}"))} Released") + keeps + past);
    }

    // The open release issue whose build this is and whose ship is still to say its word, with the milestone it stamps
    // and the release's build before it.
    async Task<(Issue Issue, int Milestone, string? Before)?> Building(string tag, IReadOnlyList<Issue> open, CancellationToken ct)
    {
        foreach (var (n, run) in await ReleaseRun.All(ctx.Board, ctx.Options, ctx.Markers, ctx.Repo.Login, open, ct))
        {
            if (run.Builds.Any(b => b.Tag == tag && b.Shipped is null) && open.First(i => i.Number == n) is { Milestone: { } worn } issue) return (issue, worn.Number, run.Builds.TakeWhile(b => b.Tag != tag).LastOrDefault()?.Tag);
        }
        return null;
    }

    // Whether the story is planned for no version: it wears an open milestone that names none, a sprint's.
    bool OfNoVersion(Issue story)
    {
        return story.Milestone is { Open: true } worn && !Prefixes().Any(q => ReleaseVersion.Titled(q.Value, worn.Title) is not null);
    }

    async Task Shipped(int release, string tag, IReadOnlyCollection<int> brought, List<int> kept, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        if (ReleaseRun.Read(await ctx.Board.Comments(release, ct), ctx.Markers, login).Builds.Any(b => b.Tag == tag && b.Shipped is not null)) return;
        var left = kept.Count == 0 ? "" : HarnessTexts.Fill(ctx.Texts.BuildKept, ("stories", ReleaseBrief.Refs(kept.Order())));
        await ctx.Board.Comment(release, $"{HarnessTexts.Fill(ctx.Texts.BuildShipped, ("tag", tag), ("kept", left))} {ctx.Texts.Signature}\n{Markers.BuildShipped(tag, brought)}");
    }

    // The end of a tag's walk, which is what says it was walked: the word on the release issue it is of (Stamped),
    // else its version closed; and the previews it is the cut of are told. A release given up, whose walk another
    // goes past, ends here too.
    async Task Walked(string tag, (Issue Issue, int Milestone)? release, List<int> kept, string p, IReadOnlyList<Issue> open, string dir, CancellationToken ct)
    {
        if (release is null) await ctx.Board.CloseVersion(tag, ct);
        else await Stamped(release.Value.Issue.Number, tag, kept, release.Value.Milestone, ct);
        foreach (var preview in await Previews(tag, p, open, dir, ct)) await Stamped(preview, tag, [], null, ct);
        SnapshotReader.MarkShipped(tag);
    }

    // The open release issue the walk is of, with the milestone that stamps what shipped: the issue whose
    // published word names the tag and the milestone it wore at its cut (Markers.ReleaseMilestone), or
    // whose press of its workflow asked for the tag's version and recorded that milestone,
    // whatever it wears and however that milestone is titled since; else the one whose milestone names the
    // tag's version for the product. Null for a preview's cut and a day's, and where no issue is a release.
    async Task<(Issue Issue, int Milestone)?> Asked(string tag, string p, IReadOnlyList<Issue> open, CancellationToken ct)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 } label) return null;
        if (Prefixes().FirstOrDefault(q => q.Key.Equals(p, StringComparison.OrdinalIgnoreCase)) is not { Key: { } product, Value: { } prefix }) return null;
        var products = ReleaseIssues.Products(ctx.Options);
        var releases = open.Where(i => i.Has(label) && string.Equals(ReleaseIssues.ProductOf(i.Labels, products), product, StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.Number).ToList();
        var login = await ctx.Repo.Login(ct);
        foreach (var issue in releases.Where(i => i.Stage is Stages.Qa or Stages.InProgress))
        {
            var said = await ctx.Board.Comments(issue.Number, ct);
            var word = said.LastOrDefault(c => ctx.Markers.Says(c, Markers.ReleasePublished, login));
            if (word is not null && Markers.ReleaseTagOf(word.Body) == tag && Markers.ReleaseMilestoneOf(word.Body) is { } recorded) return (issue, recorded);
            // Pressed and not yet said published: what the press recorded stands for what the issue wears now.
            if (ReleaseDispatch.Last(said, ctx.Markers, login) is { Version: { } pressed, Milestone: { } worn } && ReleaseVersion.TagOf(prefix, pressed) == tag) return (issue, worn);
        }
        if (ReleaseVersion.Titled(prefix, tag) is not { } version) return null;
        return releases.FirstOrDefault(i => i.Milestone is not null && ReleaseVersion.Titled(prefix, i.Milestone.Title) == version) is { } paired ? (paired, paired.Milestone!.Number) : null;
    }

    IReadOnlyDictionary<string, string> Prefixes()
    {
        return ReleaseIssues.PrefixesOf(ctx.Options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)));
    }

    // The story ships in the version: it takes the milestone of the release issue that asked for the cut,
    // by its number, else the one titled as the tag. Where an issue may be a release, an open milestone
    // is somebody's plan and is never replaced. `named`: the range only names the story — a mention
    // ships nothing, so it is stamped when it has landed, is this product's or no product's, and wears no
    // milestone. Else it is a Merged story the tag holds, shipping now: a closed milestone on it is
    // another cut's stamp and gives way, and one that keeps an open milestone that is not this cut's
    // goes to `kept`.
    // True where it was given one.
    async Task<bool> Stamp(int n, string tag, int? mine, IReadOnlyList<Issue> open, bool named, string p, IReadOnlySet<string> products, List<int> kept, TextWriter w, CancellationToken ct)
    {
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 })
        {
            await ctx.Board.SetVersion(n, tag, ct);
            return true;
        }
        var read = open.FirstOrDefault(s => s.Number == n);
        // Asked of the board right before the write: a person may have planned the story since the read.
        var worn = await ctx.Board.MilestoneOf(n, ct);
        if (named)
        {
            // A closed story is in no read of the open ones.
            var why = read is not null && !Stages.Landed.Contains(read.Stage) ? "it has not landed"
                : worn is not null ? "it wears a milestone"
                : Waits(read?.Labels ?? await ctx.Board.Labels(n, ct), p, products) ? "it is another product's"
                : null;
            if (why is not null)
            {
                await w.WriteLineAsync($"{ctx.Names.Ref(n)} named, not stamped: {why}");
                return false;
            }
        }
        else if (worn is { Open: true })
        {
            if (worn.Number == mine || mine is null && worn.Title == tag) return false;
            if (!kept.Contains(n)) kept.Add(n);
            await w.WriteLineAsync($"{ctx.Names.Ref(n)}: shipped in {tag} and keeps the open milestone it wears");
            return false;
        }
        if (mine is not null) await ctx.Board.SetMilestone(n, mine, ct);
        else await ctx.Board.SetVersion(n, tag, ct);
        return true;
    }

    // The walk of an issue's release is said on the issue, once, with the tag walked and the milestone
    // that stamped what shipped, which stays open until the issue closes. `milestone`: none for a preview,
    // whose stories wear the one titled as the tag.
    async Task Stamped(int release, string tag, List<int> kept, int? milestone, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        if ((await ctx.Board.Comments(release, ct)).Any(c => ctx.Markers.Says(c, Markers.ReleaseStamped, login))) return;
        var left = kept.Count == 0 ? "" : HarnessTexts.Fill(ctx.Texts.ReleaseKept, ("stories", ReleaseBrief.Refs(kept.Order())));
        var said = milestone is null ? HarnessTexts.Fill(ctx.Texts.ReleasePreviewStamped, ("tag", tag)) : HarnessTexts.Fill(ctx.Texts.ReleaseStamped, ("tag", tag), ("kept", left));
        await ctx.Board.Comment(release, $"{said} {ctx.Texts.Signature}\n{Markers.ReleaseStamped}\n{Markers.ReleaseTag(tag)}{(milestone is { } stamp ? $"\n{Markers.ReleaseMilestone(stamp)}" : "")}");
    }

    // The previews of the product no walk has stamped and whose cut the tag holds: a preview wears no
    // milestone and its cut numbers it, so the commit it published at is what ties it to a tag — or, for
    // one a workflow cuts that has not said it published yet, the commit it pressed the workflow at. One a
    // machine cuts says nothing between the start of its cut and its word: the tag that stands on the commit it
    // said its cut started at is that cut (ReleaseJob.Unsaid), whose word the release job says when it finds it.
    async Task<IReadOnlyList<int>> Previews(string tag, string p, IReadOnlyList<Issue> open, string dir, CancellationToken ct)
    {
        // The preview of a product whose releases have rings is a build of its own, and no version is the cut of it.
        if (ctx.Options.Board.ReleaseLabel is not { Length: > 0 } label || ctx.Options.RingOf(p) is not null) return [];
        var products = ReleaseIssues.Products(ctx.Options);
        var login = await ctx.Repo.Login(ct);
        var previews = new List<int>();
        foreach (var issue in open.Where(i => i.Has(label) && i.Milestone is null && i.Stage is Stages.Qa or Stages.InProgress && string.Equals(ReleaseIssues.ProductOf(i.Labels, products), p, StringComparison.OrdinalIgnoreCase)))
        {
            var said = await ctx.Board.Comments(issue.Number, ct);
            if (said.Any(c => ctx.Markers.Says(c, Markers.ReleaseStamped, login))) continue;
            var cut = said.Where(c => ctx.Markers.Says(c, Markers.ReleasePublished, login)).Select(c => Markers.ReleaseCutOf(c.Body)).LastOrDefault(sha => sha is not null)
                ?? ReleaseDispatch.Last(said, ctx.Markers, login)?.Sha;
            if (cut is null)
            {
                if (ctx.StepOf(Item).Worker.Ships && await StartedAt(said, login, tag, dir, ct)) previews.Add(issue.Number);
                continue;
            }
            if ((await Shell.Run("git", ["merge-base", "--is-ancestor", cut, tag], dir)).ExitCode == 0) previews.Add(issue.Number);
        }
        return previews;
    }

    // Whether the tag stands on a commit the issue said its cut started at, since it last closed with nothing published.
    async Task<bool> StartedAt(IReadOnlyList<Board.StoryComment> said, string login, string tag, string dir, CancellationToken ct)
    {
        var started = new List<string>();
        foreach (var c in said.Where(c => ctx.Markers.Wrote(c, login)))
        {
            if (ctx.Markers.Says(c, Markers.ReleaseNothingNew, login)) started.Clear();
            else if (Markers.ReleaseStartedOf(c.Body) is { } at) started.Add(at);
        }
        if (started.Count == 0) return false;
        var tip = await Shell.Run("git", ["rev-parse", "--verify", "-q", $"{tag}^{{commit}}"], dir, ct: ct, stdoutOnly: true);
        return tip.ExitCode == 0 && tip.Output.Trim() is { Length: > 0 } stood && started.Any(sha => stood.StartsWith(sha, StringComparison.Ordinal));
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

    // A fix made on a line's branch is two PRs of one story: the one into the line, and its carry to the default
    // branch. A tag holds that work when it holds either half whole: the line's patch holds the first, a later
    // version the second.
    bool Paired(PrRef pr)
    {
        return ReleaseJob.IsLineBranch(pr.Base) || ctx.Names.IsCarry(pr.Head);
    }

    async Task<bool> HoldsEitherHalf(IReadOnlyList<PrRef> pair, string tag, string log, string dir, CancellationToken ct)
    {
        if (pair.Count == 0) return true;
        foreach (var half in pair.GroupBy(pr => ctx.Names.IsCarry(pr.Head)))
        {
            var held = true;
            foreach (var pr in half) held &= await Holds(pr, tag, log, dir, ct);
            if (held) return true;
        }
        return false;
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
