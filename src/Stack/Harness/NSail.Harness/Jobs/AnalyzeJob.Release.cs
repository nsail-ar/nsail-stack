// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Jobs;

// The analysis of a release issue (ReleaseIssues): the same seat and prompt read `release.md` — what the
// release would cut — and end `ready`, which arms it, or `ruling`. Beside its comment and labels the seat
// may name blockers (`blockers.txt`) and stories to give the release's milestone (`scope.txt`), one issue
// a line (`#123`, `{key}#123`); a story's outputs mean nothing here and are left where they lie. Its word
// records what the issue asked for and the scope it read, with what its own `scope.txt` added: a story that
// joins the scope of a release in Ready after that sends it back here (ReleasePairs.Return).
public sealed partial class AnalyzeJob
{
    // What a story's analysis writes and a release's does not use.
    static readonly string[] StoryOutputs = ["parts", "root", "tests.txt", "fix.txt", "triage.txt", "protected.txt", "waits.txt", "body.md"];

    // How deep `release.md` follows what hangs from an issue of the release's milestone.
    const int TreeDepth = 4;

    // Whether the story is a release issue, read once when the job starts.
    bool _release;

    // What the release asked for when its seat's `release.md` was laid (ReleaseBrief.Asks).
    string? _asks;

    // The stories of the release's scope when its seat's `release.md` was laid, and the ones its
    // `scope.txt` gave the milestone since (Markers.ReleaseScope).
    HashSet<int>? _scope;

    bool IsRelease(IReadOnlySet<string> labels)
    {
        return ctx.Options.Board.ReleaseLabel is { Length: > 0 } label && labels.Contains(label);
    }

    // `release.md`: the product, the version its milestone names and whether its tag is free (or that it is
    // a preview, wearing none), the milestone with how many issues wear it and when it is due, the
    // product's last published version — for a fix its line's, with the branch it is cut from —, the milestone's issues — each with its stage and whether it merged,
    // the ones under it indented — the reds that hang from the release, its blockers, what the branch it is
    // cut from (the default one, or a fix's line's) carries beyond both since the last release, which ships and is walked with the rest, and the
    // epics the cut would ship half done, each with its stories that go in this cut and the ones still
    // open out of this release. Titles are the board's text: laid fenced, a line each under its reference.
    // What the seat is told of a release that comes back to its analysis: that an earlier one stands on
    // the issue, and what the scope took or lost since that one read it. Null on a first analysis.
    async Task<string?> Earlier(int n, CancellationToken ct)
    {
        var comments = await ctx.Board.Comments(n, ct);
        var login = await ctx.Repo.Login(ct);
        if (!comments.Any(c => ctx.Markers.Wrote(c, login) && Markers.ReleaseAnalyzedOf(c.Body) is not null)) return null;
        const string again = "Earlier analysis: this release was analyzed before and came back — its last analysis is a comment on the issue; read it, and say what changes.";
        if (ReleaseIssues.Analysis(comments, ctx.Markers, login) is not { } read) return $"{again} It recorded no scope: what joined since is not known.";
        var joined = _scope!.Except(read).Order().Select(ctx.Names.Ref).ToList();
        var left = read.Except(_scope!).Order().Select(ctx.Names.Ref).ToList();
        return $"{again} Joined the scope since it read it: {(joined.Count == 0 ? "nothing" : string.Join(", ", joined))}. Left it: {(left.Count == 0 ? "nothing" : string.Join(", ", left))}.";
    }

    async Task<string> ReleaseDossier(int n, string dir, CancellationToken ct)
    {
        if (await ReleaseBrief.Read(ctx, n, ct) is not { } brief)
        {
            return "Product: none — it wears the label of no one product, or no release worker cuts the one it names. Nothing cuts it until it wears exactly one product's label.\n";
        }
        _asks = brief.Asks;
        _scope = [.. brief.Tree.InScope(brief.Issue)];
        // A fix is measured against its line: the version it follows is the line's, and its cut is of the line's branch.
        var mirror = brief.Fix ? await ctx.Workspace.Tags() : dir;
        var line = brief.Fix ? await ReleaseJob.LineAt(ctx.Options, brief.Product, brief.Version!, mirror, ct) : null;
        var last = brief.Fix ? await ReleaseJob.LastOfLine(brief.Prefix, brief.Version!, mirror, ct) : (await ctx.Repo.LatestRelease($"{brief.Prefix}v", ct))?.Tag;
        var lines = new List<string> { $"Product: {brief.Product}" };
        var fenced = new List<string>();
        if (brief.Issue.Milestone is not { } worn)
        {
            lines.Add("Version: none — it wears no milestone: a preview, which cuts the default branch as it is, numbered as the next cut is.");
        }
        else if (brief.Tag is not { } tag)
        {
            lines.Add($"Version: its milestone (below) does not read as a version of {brief.Product}, `{brief.Prefix}v1.3` or `{brief.Prefix}v1.3.0` — nothing is cut under it.");
            fenced.Add($"milestone — {worn.Title.ReplaceLineEndings(" ")}");
        }
        else
        {
            var taken = (await Shell.Run("git", ["ls-remote", "--tags", "origin", $"refs/tags/{tag}"], dir, new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(1), ct: ct, stdoutOnly: true)).Output.Trim().Length > 0;
            lines.Add($"Version: `{tag}` — its tag is {(taken ? "taken" : "free")}.");
        }
        if (brief.Issue.Milestone is { } plan)
        {
            var due = plan.Due is { } on ? $", due {on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" : ", with no due date";
            lines.Add($"Milestone: {(brief.Tag is null ? "the one below" : $"`{plan.Title.Trim()}`")}, worn by {plan.Issues} issue(s), this one among them{due}{(plan.Open ? "" : ", closed")}.");
        }
        lines.Add($"Last published{(brief.Fix ? " of its line" : "")}: {(last is null ? "none" : $"`{last}`")}");
        if (brief.Fix)
        {
            lines.Add(line is { } from
                ? $"Cut from: `{from.Branch}`, its line's branch{(from.There ? "" : $", born at `{last}` when its first story is taken")} — a fix: its stories are built on that branch and merge there, and what only the default branch holds is not in it. A story of it in {Stages.Backlog} that nothing holds goes to {Stages.Analyze} by itself."
                : $"Cut from: nothing — a fix, and the repository has neither the branch `{ReleaseJob.LineBranch(brief.Product.ToLowerInvariant(), brief.Version!)}` nor a version of that line.");
        }
        if (await Earlier(n, ct) is { } earlier) lines.Add(earlier);

        async Task Hang(FamilyStory story, int depth, string strays = "")
        {
            fenced.Add($"{ctx.Names.Ref(story.Number)} — {story.Title.ReplaceLineEndings(" ")}");
            var open = brief.Stories.FirstOrDefault(s => s.Number == story.Number);
            var stood = !story.Open || open is null ? "closed" : $"{(Stages.None(open.Stage) ? "no stage" : open.Stage)}, {(Stages.Landed.Contains(open.Stage) ? "merged" : "not merged")}";
            lines.Add($"{new string(' ', depth * 2)}- {ctx.Names.Ref(story.Number)} ({stood}){(brief.IsRed(story.Title) ? " — a red of this release's cut, no scope" : strays)}");
            if (depth >= TreeDepth) return;
            var below = brief.Below.Where(b => b.Parent == story.Number).Select(b => b.Story).ToList();
            // A blocker and a red are in no milestone's tree: what hangs from each is asked for.
            if (below.Count == 0 && open is { SubIssues: > 0 }) below = [.. await ctx.Board.SubIssues(story.Number, ct)];
            foreach (var child in below) await Hang(child, depth + 1);
        }
        lines.Add("");
        if (brief.Issue.Milestone is null)
        {
            lines.Add("The milestone's issues: none — a preview has no scope but its blockers.");
        }
        else
        {
            // What a closed release issue or a closed red of the milestone left open under it is placed by
            // that milestone, and is scope as the pass reads it.
            var listed = brief.Members.SelectMany(m => brief.Under(m.Number).Select(u => u.Number).Prepend(m.Number)).ToHashSet();
            var left = brief.Below.Select(b => b.Story).Where(s => s.Open && _scope.Contains(s.Number) && !listed.Contains(s.Number)).DistinctBy(s => s.Number).ToList();
            lines.Add(brief.Members.Count == 0 && left.Count == 0 ? "The milestone's issues: none but this one." : "The milestone's issues, the release's scope:");
            foreach (var member in brief.Members) await Hang(member, 0);
            foreach (var story in left) await Hang(story, 0, " — left open under a closed issue of this milestone");
        }
        lines.Add("");
        lines.Add(brief.Children.Count == 0 ? "What hangs from it: nothing." : "What hangs from it (the reds of its cut; its scope is its milestone's issues):");
        foreach (var child in brief.Children)
        {
            await Hang(child, 0, brief.Members.Any(m => m.Number == child.Number) ? "" : " — it does not wear the release's milestone: no scope");
        }
        lines.Add("");
        lines.Add(brief.Blockers.Count == 0 ? "Blockers: none." : "Blockers:");
        foreach (var blocker in await brief.Titled(ctx.Board, brief.Blockers, ct)) await Hang(new FamilyStory(blocker.Number, blocker.Title, brief.Stories.Any(s => s.Number == blocker.Number)), 0);

        lines.Add("");
        var beyond = new List<int>();
        if (brief.Fix)
        {
            var all = line is { } at ? await brief.Beyond(dir, last, at.Sha, ctx.Names.Key, ct) : [];
            beyond.AddRange(all.Take(ReleaseBrief.Most));
            lines.Add(all.Count == 0 ? $"On its line's branch beyond both{(last is null ? "" : $", since `{last}`")}: nothing."
                : $"On its line's branch beyond both, since `{last}` — these ship in it too and are walked too: {string.Join(", ", beyond.Select(ctx.Names.Ref))}{(all.Count > ReleaseBrief.Most ? $" and {all.Count - ReleaseBrief.Most} more" : "")}");
        }
        else if (last is null)
        {
            lines.Add("On the default branch beyond both: no release of the product to count from.");
        }
        else
        {
            await Shell.Run("git", ["fetch", "-q", "origin", $"refs/tags/{last}:refs/tags/{last}"], dir, new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(2), ct: ct);
            var all = await brief.Beyond(dir, last, "HEAD", ctx.Names.Key, ct);
            beyond.AddRange(all.Take(ReleaseBrief.Most));
            lines.Add(all.Count == 0 ? $"On the default branch beyond both, since `{last}`: nothing."
                : $"On the default branch beyond both, since `{last}` — the cut is of the default branch whole, so these ship in it too and are walked too: {string.Join(", ", beyond.Select(ctx.Names.Ref))}{(all.Count > ReleaseBrief.Most ? $" and {all.Count - ReleaseBrief.Most} more" : "")}");
        }
        var half = brief.HalfEpics();
        lines.Add("");
        lines.Add(half.Count == 0 ? "Epics half done: none."
            : "Epics half done — the cut is of the default branch whole, so each ships the stories of it that merged while others of it are still open and are not this release's; a release that must not ship one so waits for it as a blocker (`blockers.txt`):");
        foreach (var (epic, merged, outside) in half)
        {
            lines.Add($"- {ctx.Names.Ref(epic.Number)}: in this cut (merged, in no release yet) {string.Join(", ", merged.Select(s => ctx.Names.Ref(s.Number)))}; open, out of this release {string.Join(", ", outside.Select(s => $"{ctx.Names.Ref(s.Number)} ({(Stages.None(s.Stage) ? "no stage" : s.Stage)}{(s.Milestone is null ? "" : ", wears another milestone")})"))}");
        }

        fenced.AddRange((await brief.Titled(ctx.Board, beyond.Concat(half.SelectMany(e => e.Merged.Concat(e.Outside).Select(s => s.Number).Prepend(e.Epic.Number))).Distinct(), ct)).Select(t => $"{ctx.Names.Ref(t.Number)} — {t.Title.ReplaceLineEndings(" ")}"));
        return $"{string.Join('\n', lines)}\n\nTitles:\n{Untrusted.Fence(string.Join('\n', fenced.Distinct()))}\n";
    }

    // The issues a release's list names, and the lines that name none.
    internal static (IReadOnlyList<int> Numbers, IReadOnlyList<string> Unread) Numbered(string written, string key)
    {
        var numbers = new List<int>();
        var unread = new List<string>();
        foreach (var line in written.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = Regex.Match(line, $@"^(?:(?:{Regex.Escape(key)})?#)?([0-9]+)$");
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0) numbers.Add(n);
            else unread.Add(line);
        }
        return (numbers.Distinct().ToList(), unread);
    }

    // What the comment says of the lines of a list the harness did not take: quoted without their backticks,
    // and one that then holds an edge of an HTML comment counted instead.
    string? NotTaken(string template, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return null;
        var bare = lines.Select(l => l.Replace("`", "")).ToList();
        var quoted = bare.Where(l => !l.Contains("<!--") && !l.Contains("-->")).ToList();
        var said = new List<string>();
        if (quoted.Count > 0) said.Add(HarnessTexts.Fill(template, ("lines", Markers.StripStory(string.Join(", ", quoted.Select(l => $"`{l}`"))))));
        if (quoted.Count < bare.Count) said.Add(HarnessTexts.Fill(ctx.Texts.TestsUnquoted, ("count", bare.Count - quoted.Count)));
        return string.Join(" ", said);
    }

    // `blockers.txt`: each open issue the board reads is linked as a blocker of the release. One that is
    // the release's own (ReleaseIssues.ReleaseOf) holds it as its scope already, and a link would hold that
    // story's own building.
    async Task<string?> LinkBlockers(int n, string written, CancellationToken ct)
    {
        var (numbers, unread) = Numbered(written, ctx.Names.Key);
        var refused = unread.ToList();
        var inside = new List<string>();
        var rings = new List<string>();
        var linked = await ctx.Board.BlockedBy(n, ct);
        var release = numbers.Any(b => !linked.Contains(b)) ? await ReleaseBrief.Read(ctx, n, ct) : null;
        var releases = release?.Tree;
        foreach (var blocker in numbers.Where(b => !linked.Contains(b)))
        {
            try
            {
                if (blocker == n || !(await ctx.Board.Story(blocker, ct)).Open) throw new ProviderException("not an open issue", 422);
                if (release?.Stories.FirstOrDefault(s => s.Number == blocker) is { } story && releases!.ReleaseOf(story)?.Number == n)
                {
                    inside.Add($"#{blocker}");
                    continue;
                }
                if (releases?.WaitsFor(blocker, n) is { } ring)
                {
                    rings.Add(ReleaseIssues.Said(ring));
                    continue;
                }
                await ctx.Board.Block(n, blocker, ct);
            }
            catch (ProviderException)
            {
                refused.Add($"#{blocker}");
            }
        }
        return string.Join(" ", new[] { NotTaken(ctx.Texts.ReleaseBlockersRefused, refused), NotTaken(ctx.Texts.ReleaseBlockersInside, inside), NotTaken(ctx.Texts.ReleaseBlockersRing, rings) }.OfType<string>()) is { Length: > 0 } said ? said : null;
    }

    // `scope.txt`: each open story that wears no milestone takes the release's, and keeps what it hangs
    // from. One that wears another is that milestone's: the release waits for it only as a blocker. One
    // that wears only other products' labels ships with theirs (ShipJob leaves it to that product's tag);
    // one of no product goes with whoever takes it. A preview wears no milestone, and has none to give.
    async Task<string?> GiveScope(int n, string written, CancellationToken ct)
    {
        var (numbers, unread) = Numbered(written, ctx.Names.Key);
        if (numbers.Count == 0 && unread.Count == 0) return null;
        var refused = unread.ToList();
        var stories = await ctx.Board.Stories(ct);
        var release = stories.FirstOrDefault(s => s.Number == n);
        var milestone = release?.Milestone;
        var products = ReleaseIssues.Products(ctx.Options);
        var product = release is null ? null : ReleaseIssues.ProductOf(release.Labels, products);
        foreach (var number in numbers)
        {
            try
            {
                if (milestone is null || number == n || stories.FirstOrDefault(s => s.Number == number) is not { } story || IsRelease(story.Labels)) throw new ProviderException("not an open story", 422);
                if (story.Milestone is { } worn)
                {
                    if (worn.Number != milestone.Number) throw new ProviderException("it wears another", 422);
                    _scope?.Add(number);
                    continue;
                }
                var its = products.Where(p => p.Value.Any(story.Has)).Select(p => p.Key).ToList();
                if (its.Count > 0 && (product is null || !its.Contains(product, StringComparer.OrdinalIgnoreCase))) throw new ProviderException("it is another product's", 422);
                await ctx.Board.SetMilestone(number, milestone.Number, ct);
                _scope?.Add(number);
            }
            catch (ProviderException)
            {
                refused.Add($"#{number}");
            }
        }
        return NotTaken(ctx.Texts.ReleaseScopeRefused, refused);
    }

    // A release's `ready` or `ruling`: its lists applied and what was not taken said under the seat's
    // comment, the labels it may wear but one that routes a story to another repository. The comment
    // records what the release asked for as the seat read it.
    async Task<string> ReleaseOutputs(int n, string comment, string outDir, string logPath, CancellationToken ct)
    {
        string Written(string file)
        {
            var path = Path.Combine(outDir, file);
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        // The scope first: a blocker it has just given the milestone is one of the release's own.
        var hung = await GiveScope(n, Written("scope.txt"), ct);
        foreach (var said in new[] { await LinkBlockers(n, Written("blockers.txt"), ct), hung })
        {
            if (said is not null) comment = $"{comment.TrimEnd()}\n\n{said}";
        }
        var routes = Elsewhere.Select(r => r.Label!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var label in SeatOutput.AllowedLabels(Written("labels.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), await KnownLabels(ct)).Where(l => !routes.Contains(l)))
        {
            try
            {
                await ctx.Board.AddLabels(n, label);
            }
            catch (ProviderException)
            {
            }
        }
        var left = StoryOutputs.Where(o => File.Exists(Path.Combine(outDir, o)) || Directory.Exists(Path.Combine(outDir, o))).ToList();
        if (left.Count > 0) await File.AppendAllTextAsync(logPath, $"== {ctx.Names.Ref(n)}: {string.Join(", ", left)} are a story's outputs, a release has none — ignored\n", ct);
        return _asks is null ? comment : $"{comment.TrimEnd()}\n\n{Markers.ReleaseAnalyzed(_asks)}{(_scope is null ? "" : $"\n{Markers.ReleaseScope(_scope)}")}";
    }
}
