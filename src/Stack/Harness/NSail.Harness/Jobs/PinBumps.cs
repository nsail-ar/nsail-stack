// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Board;
using NSail.Harness.Builds;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// A pin's PR (PinOptions.Branch) once the gate has judged its head, every browser suite of the fleet
// included (GateJob, PinSuites). A whole run's green (Standing) lands with no read: it moves one line, and nothing of it is a builder's. A red
// with failed tests main does not have without it waits open (Hold): they go to the one story built on the pin's branch, which sorts
// each one — a test the release made stale is fixed there, a rule it breaks goes to the pinned
// repository — and the head is not sent again until it moves. Any other red is closed and goes to the
// story that owns the adaptation, whose PR moves the pin together with it: the open stories the released
// story blocks; else the ones an earlier red pin went to, still being built; else a new p1 in Ready. One
// whose branch holds merged work is not closed on it (HoldBuild). A green is of
// the main its gate merged and is not checked for a lapse before it lands: the pin reaches every
// project, so any later merge would lapse it, and main's own gate judges main after it. For the same
// reason its merge, and no other PR's, is sent again when main moved during the call.
public sealed class PinBumps(JobContext ctx)
{
    // The stages a story is still built in: a story past them is no owner of a new red.
    static readonly string[] Building = [Stages.Backlog, Stages.Analyze, Stages.Ready, Stages.InProgress, Stages.Review];

    // How many times a green's merge is sent while main moves during each call.
    const int MergeSends = 3;

    // A verdict as it judges a pin: a green that did not run the fleet's browser suites is none, whichever
    // machine gave it. A fleet that names no suite lands on any green.
    internal static CiState? Standing(HarnessOptions options, CiState? word, IEnumerable<string> bodies, string sha)
    {
        return word == CiState.Green && PinSuites.Fleet(options).Count > 0 && !Markers.WholeGreenAt(bodies, sha) ? null : word;
    }

    // The version main pins, when it is at or past this one: nothing left to move.
    public async Task<string?> PinnedAt(PinOptions pin, string version, CancellationToken ct)
    {
        if (await ctx.Repo.FileAt(pin.File, ctx.Repo.DefaultBranch, ct) is not { } text) return null;
        if (Regex.Match(text, pin.Pattern) is not { Success: true } m) return null;
        var at = m.Groups[1].Value;
        return AtOrPast(at, version) ? at : null;
    }

    internal static bool AtOrPast(string at, string version)
    {
        if (Version.TryParse(at, out var a) && Version.TryParse(version, out var v)) return a >= v;
        return at == version;
    }

    public async Task<JobOutcome> Close(PullRequest pr, string text, string summary, CancellationToken ct)
    {
        await ctx.Repo.ClosePr(pr.Number, $"{text}\n\n{ctx.Texts.Signature}", ct);
        return new JobOutcome($"pin PR #{pr.Number} closed — {summary}", Idle: true);
    }

    // worked: whether the PR's branch holds merged work (PinMeets.Worked), asked only of a red with no failed test.
    public async Task<JobOutcome> Land(PullRequest pr, (PinOptions Pin, string Repository, string Version) bump, CiState verdict, IReadOnlyList<string> bodies, ILogger log, CancellationToken ct, Func<CancellationToken, Task<bool>>? worked = null)
    {
        if (verdict == CiState.Green)
        {
            for (var sent = 1; ; sent++)
            {
                try
                {
                    await ctx.Repo.Merge(pr.Number, pr.HeadSha, ct);
                    return new JobOutcome($"pin to {bump.Version} landed");
                }
                catch (ProviderException e) when (e.BaseMoved && sent < MergeSends)
                {
                    log.LogInformation("pin PR #{Pr}: {Branch} moved during merge {Sent} of {Sends} — sent again", pr.Number, ctx.Repo.DefaultBranch, sent, MergeSends);
                }
                catch (ProviderException e)
                {
                    log.LogWarning("pin PR #{Pr} green and not merged: {Error}", pr.Number, e.Message);
                    var why = e.BaseMoved ? $"{ctx.Repo.DefaultBranch} kept moving, tried {sent} times" : e.Message;
                    return new JobOutcome($"pin to {bump.Version} green, not merged: {why}", Idle: true);
                }
                await ctx.Delay(TimeSpan.FromSeconds(sent), ct);
            }
        }

        var repo = bump.Repository.Split('/')[^1];
        var reference = bump.Pin.Ref.Replace("{version}", bump.Version, StringComparison.Ordinal);
        if (TestsOf(bodies, pr.HeadSha) is { Count: > 0 } tests) return await Hold(pr, repo, reference, tests, bodies, ct);
        var title = HarnessTexts.Fill(ctx.Texts.BumpRedTitle, ("repo", repo), ("ref", reference));
        var owners = await Owners(StoryOf(pr.Body, ctx.Names.Key), TitlePrefix(ctx.Texts.BumpRedTitle, repo), ct);
        if (Markers.PinHeldAt(bodies, pr.HeadSha) is not null || worked is not null && await worked(ct)) return await HoldBuild(pr, bump, owners, bodies, ct);
        if (owners.Count == 0)
        {
            var story = await ctx.Board.CreateStory(title, HarnessTexts.Fill(ctx.Texts.BumpRedStory, ("repo", repo)), [Labels.P1], ct);
            await ctx.Board.SetStage(story, Stages.Ready, ct);
            owners = [story];
        }
        var said = HarnessTexts.Fill(ctx.Texts.BumpRed, ("repo", repo), ("ref", reference), ("pr", pr.Number), ("owns", ctx.Texts.BumpOwns),
            ("file", bump.Pin.File), ("failed", FailedOf(bodies, pr.HeadSha)));
        foreach (var owner in owners) await ctx.Board.Comment(owner, $"{said}\n\n{ctx.Texts.Signature}");
        var list = string.Join(", ", owners.Select(o => $"#{o}"));
        await ctx.Repo.ClosePr(pr.Number, $"{HarnessTexts.Fill(ctx.Texts.BumpRedClosed, ("sha", pr.HeadSha[..Math.Min(8, pr.HeadSha.Length)]), ("owners", list))}\n\n{ctx.Texts.Signature}", ct);
        return new JobOutcome($"pin to {bump.Version} red — closed, to {list}", Failed: true);
    }

    // A red whose failures are tests: the PR stays open, and the tests go to the story built on its
    // branch, open and still being built, else a new p1 in Ready. Once per head.
    async Task<JobOutcome> Hold(PullRequest pr, string repo, string reference, IReadOnlySet<string> tests, IReadOnlyList<string> bodies, CancellationToken ct)
    {
        var sha = pr.HeadSha[..Math.Min(8, pr.HeadSha.Length)];
        if (Markers.PinHeldAt(bodies, pr.HeadSha) is { } held) return new JobOutcome($"pin PR #{pr.Number} red at {sha}, with #{held} already", Idle: true);
        var story = await RedStory(repo, ctx.Texts.BumpTestsRedStory, ct);
        var failed = string.Join('\n', tests.Order(StringComparer.Ordinal));
        var said = HarnessTexts.Fill(ctx.Texts.BumpTestsRed, ("repo", repo), ("ref", reference), ("pr", pr.Number), ("branch", pr.HeadRef), ("sha", sha), ("failed", failed));
        await ctx.Board.Comment(story, $"{said}\n\n{ctx.Texts.Signature}");
        await ctx.Repo.Comment(pr.Number, $"{HarnessTexts.Fill(ctx.Texts.BumpHeld, ("sha", sha), ("story", story))}\n\n{ctx.Texts.Signature}\n{Markers.PinHeld(pr.HeadSha, story, DateTimeOffset.UtcNow)}");
        return new JobOutcome($"pin to {reference} red — held open, its tests to #{story}", Failed: true);
    }

    // A red with no failed test, a build's, on a pin whose branch holds merged work: closed, that work
    // would stay on a closed PR's branch. It waits open as a red of its tests does, and what failed goes
    // to the story built on its branch, so a newer version is offered over it, carrying the work, while
    // nobody builds that story (PinOffers.Keep). The stories that own the adaptation are told as when the
    // PR closes, and none is filed for it: a PR of theirs that moves the pin lands this one's work once it
    // meets main (PinMeets). Once per head.
    async Task<JobOutcome> HoldBuild(PullRequest pr, (PinOptions Pin, string Repository, string Version) bump, IReadOnlyList<int> owners, IReadOnlyList<string> bodies, CancellationToken ct)
    {
        var sha = pr.HeadSha[..Math.Min(8, pr.HeadSha.Length)];
        if (Markers.PinHeldAt(bodies, pr.HeadSha) is { } held) return new JobOutcome($"pin PR #{pr.Number} red at {sha}, with #{held} already", Idle: true);
        var repo = bump.Repository.Split('/')[^1];
        var reference = bump.Pin.Ref.Replace("{version}", bump.Version, StringComparison.Ordinal);
        var failed = FailedOf(bodies, pr.HeadSha);
        var story = await RedStory(repo, ctx.Texts.BumpTestsRedStory, ct);
        var said = HarnessTexts.Fill(ctx.Texts.BumpBuildRed, ("repo", repo), ("ref", reference), ("pr", pr.Number), ("branch", pr.HeadRef), ("sha", sha), ("failed", failed));
        await ctx.Board.Comment(story, $"{said}\n\n{ctx.Texts.Signature}");
        var told = HarnessTexts.Fill(ctx.Texts.BumpRed, ("repo", repo), ("ref", reference), ("pr", pr.Number), ("owns", ctx.Texts.BumpOwns), ("file", bump.Pin.File), ("failed", failed));
        var kept = HarnessTexts.Fill(ctx.Texts.BumpRedKept, ("pr", pr.Number), ("story", story));
        foreach (var owner in owners.Where(o => o != story)) await ctx.Board.Comment(owner, $"{told}\n\n{kept}\n\n{ctx.Texts.Signature}");
        await ctx.Repo.Comment(pr.Number, $"{HarnessTexts.Fill(ctx.Texts.BumpBuildHeld, ("sha", sha), ("story", story))}\n\n{ctx.Texts.Signature}\n{Markers.PinHeld(pr.HeadSha, story, DateTimeOffset.UtcNow)}");
        return new JobOutcome($"pin to {reference} red on its build — held open with its merged work, to #{story}", Failed: true);
    }

    // A pin that holds merged work and does not merge with the default branch, its own line apart
    // (PinMeets): the PR stays open, and the conflict goes to the story built on its branch, whose PR
    // merges the default branch into it. Once per head, and no job is planned for the head after it.
    internal async Task<JobOutcome> Clash(PullRequest pr, (PinOptions Pin, string Repository, string Version) bump, IReadOnlyList<string> files, IReadOnlyList<string> bodies, CancellationToken ct)
    {
        var main = ctx.Repo.DefaultBranch;
        var sha = pr.HeadSha[..Math.Min(8, pr.HeadSha.Length)];
        if (Markers.PinClashAt(bodies, pr.HeadSha) is { } told) return new JobOutcome($"pin PR #{pr.Number} does not merge with {main} at {sha}, with #{told} already", Idle: true);
        var repo = bump.Repository.Split('/')[^1];
        var reference = bump.Pin.Ref.Replace("{version}", bump.Version, StringComparison.Ordinal);
        var story = await RedStory(repo, ctx.Texts.BumpClashStory, ct);
        var said = HarnessTexts.Fill(ctx.Texts.BumpClash, ("repo", repo), ("ref", reference), ("pr", pr.Number), ("branch", pr.HeadRef), ("sha", sha), ("main", main), ("files", string.Join('\n', files)));
        await ctx.Board.Comment(story, $"{said}\n\n{ctx.Texts.Signature}");
        await ctx.Repo.Comment(pr.Number, $"{HarnessTexts.Fill(ctx.Texts.BumpClashHeld, ("sha", sha), ("main", main), ("story", story))}\n\n{ctx.Texts.Signature}\n{Markers.PinClash(pr.HeadSha, story)}");
        return new JobOutcome($"pin to {reference} does not merge with {main} — held open, its conflict to #{story}", Failed: true);
    }

    // The story built on the pin's branch: the open one, still being built, else a new p1 in Ready that says why.
    async Task<int> RedStory(string repo, string body, CancellationToken ct)
    {
        var title = HarnessTexts.Fill(ctx.Texts.BumpTestsRedTitle, ("repo", repo));
        var ids = (await ctx.Board.Stories(ct)).Where(i => Building.Contains(i.Stage)).Select(i => i.Number).ToHashSet();
        if ((await ctx.Board.OpenTitled(title, ct)).Where(o => o.Title == title && ids.Contains(o.Number)).Select(o => (int?)o.Number).FirstOrDefault() is { } open) return open;
        var story = await ctx.Board.CreateStory(title, HarnessTexts.Fill(body, ("repo", repo), ("main", ctx.Repo.DefaultBranch)), [Labels.P1], ct);
        await ctx.Board.SetStage(story, Stages.Ready, ct);
        return story;
    }

    // A whole run's red over a green that ran less, found once the PR is no longer open. Merged: its failed
    // browser tests go to the board as a red suite's do (ReleaseJob.ReportRed), one red-suite story per
    // product, each test an open story already names left out — the product's red story, or one whose
    // comments say it (the board's search, for the first SearchedTests). A test of no fleet suite is
    // main's gate's to find after the merge. Each story's red quotes what its own tests said, out of the
    // run's output; a run its clock cut with no test red files nothing. Closed unmerged (a newer pin
    // superseded it): the log alone. Idle either way: nothing lands.
    internal async Task<JobOutcome> RedAfter(PullRequest pr, string sha, IReadOnlySet<string> failed, GateJob.WholeRun run, ILogger log, CancellationToken ct)
    {
        var version = run.Version;
        var at = sha[..Math.Min(8, sha.Length)];
        if (!pr.Merged)
        {
            log.LogWarning("pin PR #{Pr}: red at {Sha} over its green, closed unmerged — said here alone", pr.Number, at);
            return new JobOutcome($"pin to {version} red at {at} over its green — closed unmerged, said in the log alone", Idle: true);
        }
        var where = HarnessTexts.Fill(ctx.Texts.PinRedAfter, ("pr", pr.Number), ("version", version));
        var (filed, browser) = await File(pr.Number, sha, where, failed, run.Output, run, log, ct);
        var said = filed.Count > 0 ? $"reds filed: {string.Join(", ", filed)}" : browser > 0 ? "every red test already named" : failed.Count == 0 ? "its clock ran out with no test red" : "no red test of a browser suite";
        log.LogWarning("pin PR #{Pr}: red at {Sha} after it landed — {Said}", pr.Number, at, said);
        return new JobOutcome($"pin to {version} red at {at} after it landed — {said}", Idle: true);
    }

    // The tests a whole run found red on the main it merged without the pin: main's own, filed as above and
    // quoting what each said there. A board that refuses costs the report, never the verdict they came with.
    internal async Task MainsReds(int pr, IReadOnlySet<string> failed, GateJob.WholeRun run, ILogger log, CancellationToken ct)
    {
        try
        {
            var where = HarnessTexts.Fill(ctx.Texts.PinRedOnMain, ("pr", pr), ("version", run.Version));
            var (filed, _) = await File(pr, run.Main, where, failed, run.Again!.Output, run, log, ct);
            log.LogInformation("pin PR #{Pr}: {Count} test(s) red on main without it — {Filed}", pr, failed.Count, filed.Count > 0 ? $"filed: {string.Join(", ", filed)}" : "nothing new to file");
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogError(e, "pin PR #{Pr}: main's own reds were not filed: {Tests}", pr, string.Join(", ", failed));
        }
    }

    // The browser tests among these no open story names yet, one red-suite story per product, found on main:
    // the products filed, and how many were a browser suite's.
    async Task<(List<string> Filed, int Browser)> File(int pr, string sha, string where, IReadOnlySet<string> failed, string output, GateJob.WholeRun run, ILogger log, CancellationToken ct)
    {
        var suites = PinSuites.Fleet(ctx.Options);
        var filed = new List<string>();
        var browser = 0;
        var searched = 0;
        foreach (var group in SuiteRecords.Reds(failed).GroupBy(t => ProductOf(t, suites)))
        {
            if (group.Key is not { } product)
            {
                log.LogInformation("pin PR #{Pr}: {Tests} red at {Sha}, of no browser suite — main's gate judges them", pr, string.Join(", ", group), sha[..Math.Min(8, sha.Length)]);
                continue;
            }
            browser += group.Count();
            var named = await Named(product, ct);
            var fresh = new List<string>();
            foreach (var test in group.Where(t => !named.Contains(t)))
            {
                if (searched++ < SearchedTests && (await ctx.Board.OpenSaying(test, ct)).Count > 0) continue;
                fresh.Add(test);
            }
            if (fresh.Count == 0) continue;
            await ReleaseJob.ReportRed(ctx, product, sha, where, "red", GateJob.Only(output, fresh.ToHashSet(StringComparer.Ordinal)), run.LogPath, dir: run.Dir);
            filed.Add($"{product} ({fresh.Count})");
        }
        return (filed, browser);
    }

    // How many of a run's red tests the board's search is asked about: its budget is every job's.
    const int SearchedTests = 10;

    // The product whose fleet suite a test is of: the suite project's name opens the test's. A product's
    // other tests (NSail.<Product>.Domain.Tests…) are of no browser suite.
    internal static string? ProductOf(string test, IReadOnlyList<FleetSuite> suites)
    {
        return suites.FirstOrDefault(s => test.StartsWith(s.Project + ".", StringComparison.Ordinal))?.Product;
    }

    // Every test the product's open red-suite story names, in its body or any red said on it.
    async Task<IReadOnlySet<string>> Named(string product, CancellationToken ct)
    {
        if (await ctx.Board.FindOpen(HarnessTexts.Fill(ctx.Texts.SuiteRedTitle, ("product", product)), [], ct: ct) is not { } n) return new HashSet<string>();
        var named = ReleaseJob.FailedIn((await ctx.Board.Story(n, ct)).Body).ToHashSet(StringComparer.Ordinal);
        foreach (var c in (await ctx.Board.Comments(n, ct)).Where(c => c.Body.Contains(ReleaseJob.FailedMarker, StringComparison.Ordinal))) named.UnionWith(ReleaseJob.FailedIn(c.Body));
        return named;
    }

    // The failed tests the red verdict at the head packed (Markers.GateFailed); none for a build's red.
    internal static IReadOnlySet<string> TestsOf(IReadOnlyList<string> bodies, string sha)
    {
        return Markers.FailedAt(bodies, sha) is { } red ? red.Failed.Where(f => f.StartsWith("Failed ", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
    }

    // The branch the pin's red story is built on (DevJob): the head of the newest open pin PR of the
    // pinned repository whose title the story bears. Null for any other story.
    internal static async Task<string?> RedBranch(JobContext ctx, string title, CancellationToken ct)
    {
        if (!ctx.Options.Repositories.Any(r => r.Pin is { Branch: not null })) return null;
        return (await ctx.Repo.OpenPrs(ct))
            .Select(p => (p.Head, Bump: ctx.Repos.BumpOf(p.Head)))
            .Where(p => p.Bump is { } b && title == HarnessTexts.Fill(ctx.Texts.BumpTestsRedTitle, ("repo", b.Repository.Split('/')[^1])))
            .OrderByDescending(p => Version.TryParse(p.Bump!.Value.Version, out var v) ? v : new Version())
            .Select(p => p.Head).FirstOrDefault();
    }

    // The owners, in the order the class comment gives, among the stories still being built.
    internal async Task<List<int>> Owners(int? released, string titlePrefix, CancellationToken ct)
    {
        var building = (await ctx.Board.Stories(ct)).Where(i => Building.Contains(i.Stage) && !ctx.Repos.IsPinned(i.Labels)).ToList();
        var ids = building.Select(i => i.Number).ToHashSet();
        if (released is { } s && building.Where(i => i.OpenBlockers.Contains(s)).Select(i => i.Number).ToList() is { Count: > 0 } blocked) return blocked;
        if ((await ctx.Board.OpenSaying(ctx.Texts.BumpOwns, ct)).Select(o => o.Number).Where(ids.Contains).Take(5).ToList() is { Count: > 0 } earlier) return earlier;
        return [.. (await ctx.Board.OpenTitled(titlePrefix, ct)).Select(o => o.Number).Where(ids.Contains)];
    }

    // The story the release came from, as the PR's body names it (`{key}#{n}`).
    internal static int? StoryOf(string body, string key)
    {
        var m = Regex.Match(body, $@"(?<![\w/]){Regex.Escape(key)}#(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
    }

    // What the red verdict at the head listed, or its own words when it listed nothing.
    internal static string FailedOf(IReadOnlyList<string> bodies, string sha)
    {
        var verdict = bodies.LastOrDefault(b => b.Contains($"harness:gate:red:{sha}", StringComparison.Ordinal));
        if (verdict is null) return "";
        var block = Regex.Match(verdict, "```\\r?\\n(.*?)\\r?\\n```", RegexOptions.Singleline);
        return block.Success ? block.Groups[1].Value : verdict.Split('\n')[0].Trim();
    }

    static string TitlePrefix(string template, string repo)
    {
        var at = template.IndexOf("{ref}", StringComparison.Ordinal);
        return HarnessTexts.Fill(at < 0 ? template : template[..at], ("repo", repo));
    }
}
