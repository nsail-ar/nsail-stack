// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// A release red with no fix merged that the release job acts on itself, on the product's newest
// release branch. Halving: no culprit was named (RedTriage.None), so the failed tests run on the cut's
// commits, halving, until the first that turns them red; that one is reverted by the red story's own
// PR, as a complex red's culprit is (CulpritRevert). Nothing turns them red, and once more they pass:
// a race — a `bug` story names each test, the red story closes, and the branch is cut. Capped: the
// andon stood two hours with no fix merged (ReleaseAndon.Cap): the culprit (the triage's, else the
// halving's) is reverted on the branch itself and the failed tests' green cuts it.
// A rehearsal's red (Labels.Rehearsal) does the same with main in the branch's place: the commits
// halved are main's since the suite's last green, and both the halving's revert and the two hours' are
// the red story's own PR onto main — main is never pushed to — whose merge runs the failed tests again
// (FixOnMain). Its race closes the red and ships nothing.
// An open PR of the red's own that is not red (SnapshotReader.AwaitedNow) ends either job before its next
// probe and before it acts on what it found: the PR's gate needs the story this job holds. A merged fix of
// the red (MergedFix) ends the search at the same points, and the job goes on as that fix's cut (Cut): the
// plan it came from may have been read before the merge.
public sealed partial class ReleaseJob
{
    public const string Halving = "the red's culprit halved";
    public const string Capped = "the andon's two hours";

    async Task<JobOutcome> Culprit(string p, string product, int red, string? last, JobStep step, string dir, TextWriter w, string logPath, CancellationToken ct)
    {
        var capped = Item.Why == Capped;
        var reader = new SnapshotReader(ctx.Board, ctx.Repos, ctx.Locks!, ctx.Options);
        await Answered(reader, red, ct);
        var comments = await ctx.Board.Comments(red, ct);
        var failed = FailedOf(comments, (await ctx.Board.Story(red, ct)).Body);
        var onMain = await Rehearsed(red, ct);
        var branch = onMain ? Repo.DefaultBranch : (await Branches(p, dir)).FirstOrDefault();
        if (branch is null || failed is null)
        {
            return await Unfound(red, capped, branch ?? BranchPrefix(p), branch is null ? $"no `{BranchPrefix(p)}*` branch" : "the red names no failed tests", ct);
        }
        if (onMain)
        {
            // The range a rehearsal's red halves over starts where the suite last stood green on main.
            last = StatusMark.Newest(await Repo.Statuses(ct: ct), Markers.SuiteContext(p), ok: true)?.Sha;
            if (last is null) return await Unfound(red, capped, branch, "the suite has no green on main to halve from", ct);
        }
        var login = await Repo.Login(ct);
        Triage triage;
        if (capped && ComplexOf(comments, failed, c => ctx.Markers.Wrote(c, login)) is { } named)
        {
            triage = named;
        }
        else
        {
            var halved = await Halve(product, branch, last, failed, step, dir, w, () => AnsweredMeanwhile(reader, red, w, ct), ct);
            await Answered(reader, red, ct);
            if (halved.Race) return await Race(p, product, red, branch, failed, step, dir, w, ct, onMain);
            if (halved.Culprit is not { } found) return await Unfound(red, capped, branch, halved.Why!, ct);
            triage = new Triage(failed.Select(t => new TriagedTest(t, RedTriage.Complex, Culprit: found)).ToList());
            var tests = string.Join(", ", failed.Select(t => $"`{t}`"));
            await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.HalvedTo, ("sha", found[..8]), ("branch", branch), ("tests", tests))} {ctx.Texts.Signature}\n{RedTriage.Marker(triage)}");
        }
        return capped && !onMain ? await CapRevert(p, product, red, branch, triage, failed, step, dir, w, logPath, ct)
            : await HalvedRevert(red, branch, triage, dir, ct, capped);
    }

    // The first commit of the cut — the branch's commits past the last release — that turns the failed
    // tests red. The tip is run first: green, it is run once more, and green again is a race. A fix of
    // the red's, asked for before each probe, ends it by throwing (Answered).
    async Task<(string? Culprit, bool Race, string? Why)> Halve(string product, string branch, string? last, IReadOnlyList<string> failed, JobStep step, string dir, TextWriter w, Func<Task> answered, CancellationToken ct)
    {
        if (last is null) return (null, false, "the product has no release to halve from");
        await Shell.Git(ct, dir, "checkout", "-q", "--detach", $"origin/{branch}");
        var bas = await Shell.Run("git", ["merge-base", last, "HEAD"], dir);
        if (bas.ExitCode != 0) return (null, false, $"`{branch}` shares no history with {last}");
        var commits = (await Shell.GitOut(ct, dir, "rev-list", "--reverse", "--first-parent", $"{bas.Output.Trim()}..HEAD")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (commits.Count == 0) return (null, false, $"`{branch}` carries no commit past {last}");
        // Null when no test runs by those names.
        async Task<bool?> RedAt(int i)
        {
            await answered();
            await Shell.Git(ct, dir, "checkout", "-q", "--detach", "-f", commits[i]);
            var result = await Suite(product, Filter(failed), dir, step, w, ct);
            bool? red = result.Output.Contains("No test matches the given testcase filter", StringComparison.Ordinal) ? null : result.ExitCode != 0;
            await w.WriteLineAsync($"halving: {commits[i][..8]} {red switch { true => "red", false => "green", null => "no such tests" }}");
            return red;
        }
        return await Probe(commits.Count, RedAt) switch
        {
            { First: { } first } => (commits[first], false, null),
            { Race: true } => (null, true, null),
            _ => (null, false, $"no failed test runs by its name at `{branch}`'s tip"),
        };
    }

    sealed class FixOpened(string pr) : Exception(pr)
    {
        public string Pr => pr;
    }

    sealed class FixMerged(Merge fix) : Exception(fix.Sha)
    {
        public Merge Fix => fix;
    }

    // Throws when the red needs no culprit: its own PR is open (FixOpened), or its fix has merged
    // (FixMerged). The open PR is read first, so one that merges between the two reads is seen as merged.
    async Task Answered(SnapshotReader reader, int red, CancellationToken ct)
    {
        if (await reader.AwaitedNow(red, ct) is { } open) throw new FixOpened(open);
        if (await MergedFix(red, ct) is { } fix) throw new FixMerged(fix);
    }

    // The same between two probes: a read the provider refuses costs no halving, since it is read again
    // before the next probe and before anything is reverted.
    async Task AnsweredMeanwhile(SnapshotReader reader, int red, TextWriter w, CancellationToken ct)
    {
        try
        {
            await Answered(reader, red, ct);
        }
        catch (ProviderException e)
        {
            await w.WriteLineAsync($"halving: #{red}'s PRs were not read: {e.Message}");
        }
    }

    // The red's landing, when it is newer than the red's newest failure: a product's reds share one story,
    // and an older landing fixed an earlier one, or did not fix this one.
    async Task<Merge?> MergedFix(int red, CancellationToken ct)
    {
        if (await ctx.LandingOf(red, ct) is not { } fix) return null;
        var login = await Repo.Login(ct);
        return fix.At > LitAt(await ctx.Board.Comments(red, ct), DateTimeOffset.MinValue, c => ctx.Markers.Wrote(c, login)) ? fix : null;
    }

    // The red taken as its merged fix's: off its halving and in Merged, where the cut's verdict finds it,
    // whoever merged the PR. The checkout goes to the default branch's tip, fetched again: the merge may be
    // newer than the job's first fetch. That tip comes back.
    async Task<string> TakeFix(int red, Merge fix, string dir, TextWriter w, CancellationToken ct)
    {
        await w.WriteLineAsync($"#{red}'s fix merged ({fix.Sha[..8]}): no culprit looked for, cut as its fix");
        await ctx.Board.RemoveLabel(red, Labels.Halving);
        var stage = await ctx.Board.StageOf(red, ct);
        if (!Stages.Landed.Contains(stage)) await ctx.Board.SetStage(red, Stages.Merged, ct);
        await Workspace.Fetch(dir, prune: true, "+refs/heads/*:refs/remotes/origin/*");
        await Shell.Git(ct, dir, "checkout", "-q", "--detach", "-f", $"origin/{Repo.DefaultBranch}");
        return await Shell.Git(ct, dir, "rev-parse", "HEAD");
    }

    // The red's own PR is open: said on the red, whose hold comes off so its gate takes it. Nothing was cut
    // and the two hours did not act, and the outcome is not Idle, which would back the story's gate off too.
    async Task<JobOutcome> Awaits(int red, string pr, CancellationToken ct)
    {
        _waited = true;
        await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.CulpritAwaits, ("pr", pr))} {ctx.Texts.Signature}");
        await ctx.Board.RemoveLabel(red, Labels.Halving);
        return new JobOutcome($"#{red} waits for its own {pr} — no culprit looked for");
    }

    // The halving's probes of `count` commits, `red` null where no failed test runs by its name. The tip
    // has to run them to say anything of them: red, the first red commit is halved for, a commit older
    // than the tests counting green; green twice, a race; running none, neither.
    internal static async Task<(int? First, bool Race)> Probe(int count, Func<int, Task<bool?>> red)
    {
        for (var run = 0; run < 2; run++)
        {
            switch (await red(count - 1))
            {
                case null:
                    return (null, false);
                case true:
                    return (await FirstRed(count, async i => await red(i) == true), false);
            }
        }
        return (null, true);
    }

    // The complex triage that sorted the red's newest failed tests: said after its newest red (LitAt) and
    // naming each of them. An older one sorted another red.
    internal static Triage? ComplexOf(IReadOnlyList<Board.StoryComment> comments, IReadOnlyList<string> failed, Func<Board.StoryComment, bool> trusted)
    {
        var since = LitAt(comments, DateTimeOffset.MinValue, trusted);
        return RedTriage.Of(comments, trusted) is { Kind: RedTriage.Complex } triage && triage.At >= since
            && failed.All(f => triage.Tests.Any(t => t.Test == f)) ? triage : null;
    }

    // The index of the first red of `count` commits whose last is red and whose parent of the first is
    // green (the last release), each probe one run.
    internal static async Task<int> FirstRed(int count, Func<int, Task<bool>> red)
    {
        var (lo, hi) = (0, count - 1);
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) / 2);
            if (await red(mid)) hi = mid;
            else lo = mid + 1;
        }
        return hi;
    }

    // The halving's culprit reverted by the red story's own PR onto the branch, which lands on its
    // gate's green with no read (ReviewJob); its story goes back to Ready and the red to Review. A
    // rehearsal's two hours open it too, on main, and say the cap acted.
    async Task<JobOutcome> HalvedRevert(int red, string branch, Triage triage, string dir, CancellationToken ct, bool capped = false)
    {
        var revert = new CulpritRevert(ctx);
        var (pr, refused) = await revert.Open(red, branch, triage, dir, ct);
        if (pr is not { } opened)
        {
            if (capped) return await Unfound(red, true, branch, refused!, ct);
            await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.RevertRefused, ("why", refused))} {ctx.Texts.Signature}");
            await ctx.Board.RemoveLabel(red, Labels.Halving);
            return new JobOutcome($"#{red}'s culprit does not revert on {branch}", Failed: true);
        }
        await revert.SendBack(red, $"PR #{opened}", triage, dir, ct);
        var head = await Shell.GitOut(ct, dir, "rev-parse", "HEAD");
        await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.RevertOpened, ("pr", opened), ("branch", branch))} {ctx.Texts.Signature}\n{Markers.Revert(head)}{(capped ? $"\n{Markers.Capped}" : "")}");
        await ctx.Board.SetStage(red, Stages.Review, ct);
        await ctx.Board.RemoveLabel(red, Labels.Halving);
        return new JobOutcome($"#{red} halved to {triage.Culprits[0][..8]} — reverted on {branch} by PR #{opened}");
    }

    // The andon's two hours: the culprits reverted on the branch itself, newest first, their stories sent
    // back, and the failed tests run again there — green cuts it.
    async Task<JobOutcome> CapRevert(string p, string product, int red, string branch, Triage triage, IReadOnlyList<string> failed, JobStep step, string dir, TextWriter w, string logPath, CancellationToken ct)
    {
        await Shell.Git(ct, dir, "checkout", "-q", "--detach", "-f", $"origin/{branch}");
        var history = (await Shell.GitOut(ct, dir, "rev-list", "--topo-order", "HEAD")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var culprits = CulpritRevert.Newest(triage.Culprits, history);
        foreach (var sha in culprits)
        {
            if (await CulpritRevert.Revert(ctx.Options, sha, branch, dir) is { } refused) return await Unfound(red, true, branch, refused, ct);
        }
        await Shell.Git(ct, dir, [.. Workspace.Guard, "push", "-q", Workspace.Url, $"HEAD:refs/heads/{branch}"]);
        var tip = await Shell.Git(ct, dir, "rev-parse", "HEAD");
        var shas = string.Join(", ", culprits.Select(c => $"`{c[..8]}`"));
        await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.CapReverted, ("shas", shas), ("branch", branch))} {ctx.Texts.Signature}\n{Markers.Capped}");
        await new CulpritRevert(ctx).SendBack(red, $"by the andon's two hours on `{branch}`", triage, dir, ct);
        await w.WriteLineAsync($"the andon's two hours: reverted {shas} on {branch} at {tip[..8]}; again: {string.Join(", ", failed)}");
        return await Again(p, product, branch, tip, failed, $"the revert of #{red}'s culprits", $"`{branch}`, with its culprits reverted", dir, step, w, logPath, ct)
            ?? new JobOutcome($"#{red}'s failed tests are gone by those names on {branch}", Failed: true);
    }

    // No commit turns the failed tests red and they pass once more: each is filed as a `bug` that must
    // pass under load, the red story closes, and the branch's tip — green twice — is cut.
    async Task<JobOutcome> Race(string p, string product, int red, string branch, IReadOnlyList<string> failed, JobStep step, string dir, TextWriter w, CancellationToken ct, bool onMain = false)
    {
        var area = (await ctx.Board.Labels(red, ct)).Where(l => l.StartsWith(Labels.AreaPrefix, StringComparison.Ordinal)).ToList();
        var bugs = new List<string>();
        foreach (var test in failed)
        {
            var bug = await ctx.Board.CreateStory(HarnessTexts.Fill(ctx.Texts.RaceTitle, ("test", test)),
                $"{HarnessTexts.Fill(ctx.Texts.RaceBody, ("test", test), ("story", ctx.Names.Ref(red)), ("branch", branch))}\n\n{ctx.Texts.Signature}", [Labels.Bug, .. area], ct);
            await ctx.Board.SetStage(bug, Stages.Ready, ct);
            bugs.Add(ctx.Names.Ref(bug));
        }
        var tests = string.Join(", ", failed.Select(t => $"`{t}`"));
        await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.Race, ("branch", branch), ("tests", tests), ("bug", string.Join(", ", bugs)))} {ctx.Texts.Signature}{(Item.Why == Capped ? $"\n{Markers.Capped}" : "")}");
        await ctx.Board.RemoveLabel(red, Labels.Halving);
        await ctx.Board.Close(red, ct);
        var tip = await Shell.Git(ct, dir, "rev-parse", "HEAD");
        var what = $"#{red}'s red, a race ({string.Join(", ", bugs)})";
        if (onMain) return new JobOutcome($"{what}: closed — a rehearsal ships nothing");
        var unpublished = ReleaseImages.Unpublished(step.Worker, ctx.Options.Registry);
        if (unpublished is null) return await Publish(p, product, await NextVersion(p, dir, step, w, ct), tip, dir, step, w, $"{what}: {branch} cut at {tip[..8]}", ct);
        await Repo.Dispatch(Item.Workflow!, new { tested_sha = tip }, ct);
        return new JobOutcome($"{what}: {branch} at {tip[..8]} — {Item.Workflow} dispatched");
    }

    // No culprit to revert: said on the red story, which a builder takes (a halving's) or a hand (the cap's).
    async Task<JobOutcome> Unfound(int red, bool capped, string branch, string why, CancellationToken ct)
    {
        var said = capped ? HarnessTexts.Fill(ctx.Texts.CapUnfound, ("why", why)) : HarnessTexts.Fill(ctx.Texts.HalvedNone, ("branch", branch), ("why", why));
        await ctx.Board.Comment(red, $"{said} {ctx.Texts.Signature}{(capped ? $"\n{Markers.Capped}" : "")}");
        if (capped) await ctx.Board.AddLabels(red, Labels.Hand);
        await ctx.Board.RemoveLabel(red, Labels.Halving);
        return new JobOutcome($"#{red}: no culprit — {why}", Failed: true);
    }
}
