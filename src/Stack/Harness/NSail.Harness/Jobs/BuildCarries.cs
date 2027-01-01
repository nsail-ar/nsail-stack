// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// An open story a build carries. Whole: nothing it landed is out of the build, so its walk there is of all of it.
internal sealed record Carry(Issue Story, bool Whole);

// A story it cannot be told of whether a build carries it, with why and what settles it; 0 for all of them.
internal sealed record Unsure(int Story, string Why);

// `Strays`: the merged PRs it holds that nothing places on a story, of the default repository.
internal sealed record Carried(IReadOnlyList<Carry> Stories, IReadOnlyList<Unsure> Unsure, IReadOnlyList<PrRef> Strays);

// The open stories a build carries, read from its commits and from no milestone: the ones a release whose builds are
// walked (ProductOptions.Ring) has walked before its version, and what its version is asked of last (ReleaseJob.Version).
// Yes, no, or it cannot be told, which is no no: nothing is published over it.
// A story is carried by what landed of it since the last version the product published under the build's own: a merged
// PR or a commit its analysis named that the build holds, or a commit that says it is of it (Claims). A PR is a story's by
// its title, its branch or a line of its description (Told). A mere mention
// carries a landed story that has none of these, and leaves in doubt one being built. A landed one nothing ties to a
// commit is in doubt whatever the commits say. What a later commit reverted is carried still: the revert is no story's word that it is out.
// Left out: another product's alone, a story carried by its own stories alone, a release issue, and a red, which the build's
// own suite answers.
internal static class BuildCarries
{
    // How many tags under a version are asked for their release: past them the whole history is read, which carries more.
    const int Asked = 10;

    const char Ends = '\x1e';

    public static async Task<Carried> Open(JobContext ctx, string prefix, string p, string version, string at, string dir, IReadOnlyList<Issue> open, CancellationToken ct)
    {
        try
        {
            return await Read(ctx, prefix, p, version, at, dir, open, ct);
        }
        catch (Exception e) when (e is ProviderException or InvalidOperationException)
        {
            return new Carried([], [new Unsure(0, $"what it carries could not be read ({e.Message.Split('\n')[0]})")], []);
        }
    }

    static async Task<Carried> Read(JobContext ctx, string prefix, string p, string version, string at, string dir, IReadOnlyList<Issue> open, CancellationToken ct)
    {
        var last = await Last(ctx, prefix, version, dir, ct);
        var commits = (await Log(dir, $"--format=%H%n%B%x{(int)Ends:x2}", last is null ? at : $"{last}..{at}", ct)).Split(Ends, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => (Sha: c.Split('\n')[0].Trim(), Text: c[Math.Min(c.Length, 40)..].Trim())).ToList();
        var log = string.Join('\n', commits.Select(c => c.Text));
        // A bare `#N` is a story where the board is the repository's own.
        var bare = ctx.Options.Key == ctx.Repo.Name.Split('/').Last();
        var claims = commits.SelectMany(c => Claims(c.Text, ctx.Names.Key, bare).Select(n => (Story: n, c.Sha))).ToLookup(c => c.Story, c => c.Sha);
        var merged = new List<MergedPr>();
        foreach (var repo in ctx.Repos.All) merged.AddRange(await repo.MergedPrs(ct));
        var told = merged.SelectMany(m => Told(m.Body, ctx.Names.Key, bare && ctx.Repos.IsDefault(m.Pr.Repo)).Select(n => (Story: n, m.Pr))).ToLookup(t => t.Story, t => t.Pr);
        var named = ShipJob.Named(log, ctx.Names.Key).ToHashSet();
        var products = ctx.Options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)).Select(w => w.Product?.ToLowerInvariant()).OfType<string>().ToHashSet();
        var labels = ctx.Options.ProductOf(p)?.Labels ?? [];
        var login = await ctx.Repo.Login(ct);
        var (carried, unsure) = (new List<Carry>(), new List<Unsure>());
        var fixedBy = new HashSet<string>();
        foreach (var story in open.Where(s => !s.Has(ctx.Options.Board.ReleaseLabel ?? "") && !ReleaseJob.IsSuiteRed(ctx.Options, s.Title) && (!ShipJob.Waits(s.Labels, p, products) || labels.Any(s.Has))).OrderBy(s => s.Number))
        {
            var n = story.Number;
            var (prs, off) = Reached(ctx, [.. (await ctx.Repos.PrsOf(n, "merged", ct)).Concat(told[n]).DistinctBy(pr => (pr.Repo, pr.Number))], merged);
            var fixes = prs.Count > 0 ? [] : await ctx.FixesOf(story, login, ct);
            fixedBy.UnionWith(fixes);
            var linked = prs.Count + fixes.Count > 0;
            await Fetch(ctx, prs.Where(pr => ctx.Repos.IsDefault(pr.Repo)).Select(pr => pr.MergeSha).OfType<string>().Concat(fixes), dir);
            // A PR's own merge is judged as the PR, by what the last version holds of it too.
            if (claims[n].Any(sha => prs.All(pr => pr.MergeSha != sha)))
            {
                carried.Add(new Carry(story, !linked || (await Whole(ctx, prs, fixes, at, log, dir, ct)).Held == true));
                continue;
            }
            if (!linked)
            {
                if (off is not null)
                {
                    unsure.Add(new Unsure(n, $"{off}. It is held until a person closes it"));
                    continue;
                }
                if (story.SubIssues > 0) continue;
                var landed = Stages.Landed.Contains(story.Stage);
                if (landed && named.Contains(n)) carried.Add(new Carry(story, true));
                else if (landed) unsure.Add(new Unsure(n, $"it stands in {story.Stage}, and no merged PR links to it nor did an analysis name its commit. It is held until a person names its commit — its merged PR titled `{ctx.Names.Ref(n)}: …` — or closes it"));
                else if (named.Contains(n) && Stages.Building(story.Stage)) unsure.Add(new Unsure(n, Mentioned(story, "no merged PR links to it")));
                continue;
            }
            if (last is not null && (await Whole(ctx, prs, fixes, last, "", dir, ct)).Held == true)
            {
                if (off is not null) unsure.Add(new Unsure(n, $"{off}. It is held until a person closes it"));
                else if (named.Contains(n) && Stages.Building(story.Stage)) unsure.Add(new Unsure(n, Mentioned(story, $"what links to it is in `{last}` already")));
                continue;
            }
            var (any, why) = await Any(ctx, prs, fixes, at, log, dir, ct);
            if (any == true) carried.Add(new Carry(story, (await Whole(ctx, prs, fixes, at, log, dir, ct)).Held == true));
            else if ((why ?? off) is { } doubt) unsure.Add(new Unsure(n, $"{doubt}. It is held until that can be told or a person closes it"));
        }
        // The number a squash closes its title with is its PR's, and no story's.
        var numbers = merged.Where(m => ctx.Repos.IsDefault(m.Pr.Repo)).Select(m => m.Pr.Number).ToHashSet();
        var placed = claims.Where(c => !(bare && numbers.Contains(c.Key))).SelectMany(c => c).Concat(fixedBy).Concat(told.SelectMany(t => t).Select(pr => pr.MergeSha).OfType<string>()).ToHashSet();
        var inside = commits.Select(c => c.Sha).ToHashSet();
        var strays = merged.Select(m => m.Pr).Where(pr => ctx.Repos.IsDefault(pr.Repo) && pr.MergeSha is { } sha && inside.Contains(sha) && !placed.Contains(sha) && ctx.Names.StoryOf(pr.Title, pr.Head) is null);
        return new Carried(carried, unsure, [.. strays.OrderBy(pr => pr.Number)]);
    }

    static string Mentioned(Issue story, string linked)
    {
        return $"a commit mentions it while it stands in {story.Stage}, and {linked}. It is held until its work lands or a person closes it, or puts it back in {Stages.Ready} where that commit brought nothing of it";
    }

    // The PRs a story's work reached a build's branches by. One merged into another PR's branch reached them as that PR did,
    // whose commit its own is no word of; where that one is not merged and the branch is a story's, nothing did. `Off`: one
    // merged into any other branch, which no PR merged since.
    static (IReadOnlyList<PrRef> Prs, string? Off) Reached(JobContext ctx, IReadOnlyList<PrRef> prs, IReadOnlyList<MergedPr> merged)
    {
        var reached = new List<PrRef>();
        string? off = null;
        foreach (var pr in prs)
        {
            var repo = ctx.Repos.IsDefault(pr.Repo) ? ctx.Repo : ctx.Repos.Of(pr.Repo);
            PrRef? at = pr;
            for (var depth = 0; at is not null && !at.OntoDefault(repo.DefaultBranch) && !ReleaseJob.IsLineBranch(at.Base); depth++)
            {
                var over = at;
                at = depth == Asked ? null : merged.Select(m => m.Pr).Where(q => q.Repo == pr.Repo && q.Head == over.Base && !(q.MergedAt < over.MergedAt)).MinBy(q => q.MergedAt);
                if (at is null && ctx.Names.BranchStory(over.Base) is null) off ??= $"its PR {pr.Repo}#{pr.Number} merged into `{over.Base}`, and what became of that branch is not known";
            }
            if (at is not null) reached.Add(at);
        }
        return (reached, off);
    }

    // The commits this clone does not have, asked of the remote: one merged since it was fetched is there. One the remote does
    // not give either stays unread.
    static async Task Fetch(JobContext ctx, IEnumerable<string> shas, string dir)
    {
        foreach (var sha in shas)
        {
            if ((await Shell.Run("git", ["cat-file", "-e", $"{sha}^{{commit}}"], dir)).ExitCode == 0) continue;
            try
            {
                await ctx.Workspace.Fetch(dir, prune: false, sha);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    // The history whole, however long: Shell gives back the tail of a long output, which loses the newest commits.
    static async Task<string> Log(string dir, string format, string range, CancellationToken ct)
    {
        var r = await Shell.Run("git", ["log", format, range], dir, timeout: TimeSpan.FromMinutes(10), ct: ct, tailChars: int.MaxValue, stdoutOnly: true);
        return r is { ExitCode: 0, TimedOut: false } ? r.Output : throw new GitFault($"git log {range} exited {r.ExitCode}: {r.Error.Trim()}");
    }

    // The stories a commit says it is of. Its title, and each `* ` line under it, which is the title of a commit it was
    // squashed from: the ones named before the colon, or alone in parentheses with the key or without. And a line that
    // opens with the story's name and ends there, or that closes it.
    internal static IReadOnlySet<int> Claims(string text, string key, bool bare)
    {
        var name = NameOf(key, bare);
        var stories = new HashSet<int>();
        var lines = text.Split('\n').Select(l => l.Trim()).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i == 0 || lines[i].StartsWith("* ", StringComparison.Ordinal))
            {
                stories.UnionWith(ShipJob.Named(lines[i].Split(':')[0], key));
                Add(Regex.Matches(lines[i], $@"\({name}#(\d+)\)"));
            }
            Add(Regex.Matches(lines[i], $@"^{Regex.Escape(key)}#(\d+)(?:[.:]\s|[.:]?$)"));
            Add(Regex.Matches(lines[i], $@"^(?:story|closes|closed|fixes|fixed|resolves|resolved):?\s+{name}#(\d+)\b", RegexOptions.IgnoreCase));
        }
        return stories;

        void Add(MatchCollection matches)
        {
            foreach (Match m in matches)
            {
                if (int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)) stories.Add(n);
            }
        }
    }

    static string NameOf(string key, bool bare)
    {
        return bare ? $"(?:{Regex.Escape(key)})?" : Regex.Escape(key);
    }

    // The stories a PR's description says it is of, on a line of its own: `Story: #N`, one or several.
    internal static IReadOnlySet<int> Told(string body, string key, bool bare)
    {
        var name = $@"{NameOf(key, bare)}#(\d+)";
        return Regex.Matches(body, $@"^[ \t>*-]*story:\**[ \t]*{name}(?:[ \t]*(?:,|and|&)[ \t]*{name})*[ \t]*\.?[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline)
            .SelectMany(m => m.Groups[1].Captures.Concat(m.Groups[2].Captures))
            .Select(c => int.TryParse(c.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).Where(n => n > 0).ToHashSet();
    }

    // Each PR of no story said once on the release's issue, at the first build that holds it.
    public static async Task SayStrays(JobContext ctx, int release, string build, IReadOnlyList<PrRef> strays, CancellationToken ct)
    {
        if (strays.Count == 0) return;
        var login = await ctx.Repo.Login(ct);
        var said = (await ctx.Board.Comments(release, ct)).Where(c => ctx.Markers.Wrote(c, login)).SelectMany(c => Markers.BuildStraysOf(c.Body)).ToHashSet();
        var left = strays.Where(pr => !said.Contains(pr.Number)).ToList();
        if (left.Count == 0) return;
        var prs = string.Join('\n', left.Select(pr => $"- {pr.Repo}#{pr.Number}"));
        await ctx.Board.Comment(release, $"{HarnessTexts.Fill(ctx.Texts.BuildStrays, ("build", build), ("prs", prs))}\n\n{ctx.Texts.Signature}\n{Markers.BuildStrays(left.Select(pr => pr.Number))}");
    }

    // Said once on the release's issue for the same stories at the same build; true where it was said now.
    public static async Task<bool> Say(JobContext ctx, int release, string build, IReadOnlyList<Unsure> unsure, CancellationToken ct)
    {
        var marker = Markers.BuildUnsure(build, unsure.Select(u => u.Story));
        var login = await ctx.Repo.Login(ct);
        if ((await ctx.Board.Comments(release, ct)).Any(c => ctx.Markers.Says(c, marker, login))) return false;
        var stories = string.Join('\n', unsure.Select(u => u.Story == 0 ? $"- {u.Why}" : $"- #{u.Story}: {u.Why}."));
        await ctx.Board.Comment(release, $"{HarnessTexts.Fill(ctx.Texts.BuildUnsure, ("build", build), ("stories", stories))}\n\n{ctx.Texts.Signature}\n{marker}");
        return true;
    }

    // The newest version of the product under this one that was published: a tag whose cut died before that reached nobody.
    static async Task<string?> Last(JobContext ctx, string prefix, string version, string dir, CancellationToken ct)
    {
        var under = (await Shell.GitOut(ct, dir, "tag", "--list", $"{prefix}v*")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => !ReleaseVersion.PreRelease(t) && ReleaseVersion.Read(t[$"{prefix}v".Length..]) is { } v && ReleaseVersion.Compare(v, version) < 0).ToList();
        for (var asked = 0; asked < Asked && ReleaseVersion.Last(prefix, under) is { } newest; asked++)
        {
            if (await ctx.Repo.ReleaseAt(newest, ct) is not null) return newest;
            under.Remove(newest);
        }
        return null;
    }

    static async Task<(bool? Held, string? Why)> Any(JobContext ctx, IReadOnlyList<PrRef> prs, IReadOnlyList<string> fixes, string at, string log, string dir, CancellationToken ct)
    {
        string? doubt = null;
        foreach (var pr in prs)
        {
            var (held, why) = await Holds(ctx, pr, at, log, dir, ct);
            if (held == true) return (true, null);
            if (held is null) doubt ??= why;
        }
        foreach (var sha in fixes)
        {
            var (held, why) = await Reads(sha, at, log, dir);
            if (held == true) return (true, null);
            if (held is null) doubt ??= why;
        }
        return doubt is null ? (false, null) : (null, doubt);
    }

    // Whether the commit holds all a story landed: each of its merged PRs, of a fix made on a line either half, and each commit
    // its analysis named. Null where one of them cannot be told and none is out.
    public static async Task<(bool? Held, string? Why)> Whole(JobContext ctx, IReadOnlyList<PrRef> prs, IReadOnlyList<string> fixes, string at, string log, string dir, CancellationToken ct)
    {
        var parts = new List<(bool? Held, string? Why)>();
        foreach (var pr in prs.Where(pr => !Paired(ctx, pr))) parts.Add(await Holds(ctx, pr, at, log, dir, ct));
        parts.Add(await HoldsEitherHalf(ctx, prs.Where(pr => Paired(ctx, pr)).ToList(), at, log, dir, ct));
        foreach (var sha in fixes) parts.Add(await HoldsNamed(dir, at, sha, ct) ? (true, null) : await Reads(sha, at, log, dir));
        return All(parts);
    }

    static (bool? Held, string? Why) All(IReadOnlyList<(bool? Held, string? Why)> parts)
    {
        return parts.Any(p => p.Held == false) ? (false, null) : parts.FirstOrDefault(p => p.Held is null) is { Why: { } why } ? (null, why) : (true, null);
    }

    static async Task<(bool? Held, string? Why)> Holds(JobContext ctx, PrRef pr, string tag, string log, string dir, CancellationToken ct)
    {
        var name = $"{pr.Repo}#{pr.Number}";
        if (pr.MergeSha is not { } sha) return (null, $"its merged PR {name} says no commit it merged as");
        if (ctx.Repos.IsDefault(pr.Repo))
        {
            var (here, unread) = await Reads(sha, tag, log, dir);
            return (here, unread is null ? null : $"{unread}, which its PR {name} merged as");
        }
        var repo = ctx.Repos.Of(pr.Repo);
        if (ctx.Repos.OptionsOf(repo).Pin is not { } pin) return (true, null);
        var file = await Shell.Run("git", ["show", $"{tag}:{pin.File}"], dir);
        if (file.ExitCode != 0) return (null, $"its PR {name} comes in by the pin, and `{pin.File}` does not read at `{tag}`");
        if (Regex.Match(file.Output, pin.Pattern) is not { Success: true } m) return (null, $"its PR {name} comes in by the pin, and `{pin.File}` names no version of {pr.Repo} at `{tag}`");
        var reference = pin.Ref.Replace("{version}", m.Groups[1].Value, StringComparison.Ordinal);
        return await repo.Reaches(reference, sha, ct) switch
        {
            true => (true, null),
            false => (false, null),
            null => (null, $"its PR {name} comes in by the pin, and {pr.Repo} does not answer for `{reference}` and `{sha[..Math.Min(8, sha.Length)]}`"),
        };
    }

    // A fix made on a line's branch is two PRs of one story: the one into the line, and its carry to the default
    // branch. A tag holds that work when it holds either half whole: the line's patch holds the first, a later
    // version the second.
    static bool Paired(JobContext ctx, PrRef pr)
    {
        return ReleaseJob.IsLineBranch(pr.Base) || ctx.Names.IsCarry(pr.Head);
    }

    static async Task<(bool? Held, string? Why)> HoldsEitherHalf(JobContext ctx, IReadOnlyList<PrRef> pair, string tag, string log, string dir, CancellationToken ct)
    {
        if (pair.Count == 0) return (true, null);
        string? doubt = null;
        foreach (var half in pair.GroupBy(pr => ctx.Names.IsCarry(pr.Head)))
        {
            var parts = new List<(bool? Held, string? Why)>();
            foreach (var pr in half) parts.Add(await Holds(ctx, pr, tag, log, dir, ct));
            var (held, why) = All(parts);
            if (held == true) return (true, null);
            doubt ??= why;
        }
        return doubt is null ? (false, null) : (null, doubt);
    }

    // A commit of the default repository: in the tag's history, or carried by a cherry-pick naming it.
    public static async Task<bool> Holds(string sha, string tag, string log, string dir)
    {
        return (await Reads(sha, tag, log, dir)).Held == true;
    }

    // A commit an analysis named: in the history, or the same change there under another sha — the fix of the
    // default branch brought to a line by another story's PR, whose squash says nothing of where it came from.
    public static async Task<bool> HoldsNamed(string dir, string at, string sha, CancellationToken ct = default)
    {
        if ((await Shell.Run("git", ["merge-base", "--is-ancestor", sha, at], dir, ct: ct)).ExitCode == 0) return true;
        // `-` before a commit whose patch `at` has and this commit's history has not.
        var same = await Shell.Run("git", ["cherry", at, sha, $"{sha}^"], dir, stdoutOnly: true, ct: ct);
        return same.ExitCode == 0 && same.Output.StartsWith("- ", StringComparison.Ordinal);
    }

    // The same as Holds, null where git does not answer: it exits 1 for a commit that is not in the history, and with anything else for one it could not look for.
    static async Task<(bool? Held, string? Why)> Reads(string sha, string tag, string log, string dir)
    {
        var ancestor = await Shell.Run("git", ["merge-base", "--is-ancestor", sha, tag], dir);
        if (ancestor.ExitCode == 0 || log.Contains($"cherry picked from commit {sha}", StringComparison.Ordinal)) return (true, null);
        return ancestor is { ExitCode: 1, TimedOut: false } ? (false, null) : (null, $"git does not read the commit `{sha[..Math.Min(8, sha.Length)]}`");
    }
}
