// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// The steps of a red whose fix no builder writes (Mend). No culprit was named (RedTriage.None): the failed
// tests run on the commits of the tree that went red, halving, until the first that turns them red. Those
// are the release branch's past the last release when the branch holds the red's commit, else main's since
// the suite's last green. Nothing turns them red, and once more they pass: a race — a `bug` story names each
// test, the red closes, and the branch, when there is one, is cut. Two hours with no fix on main
// (ReleaseAndon.Cap): the culprit, the triage's or the halving's, is reverted whatever the builder has.
// A culprit is reverted by the red story's own PR onto main (CulpritRevert), proved, landed and carried as
// any fix. One that moves a pin is not: the analysis files the part in the pinned repository.
// A fix merged, or a PR of the red's own opened by a hand, while the commits are halved ends the search
// before its next probe, and the red goes on from there.
public sealed partial class ReleaseJob
{
    // The culprit found and written down as the red's triage, for the next step to revert. What ends the red
    // instead comes back: a race, or no culprit to be found. Null: the red goes on.
    async Task<JobOutcome?> Halved(string p, string product, Red r, JobStep step, int slot, TextWriter w, List<string> tried, CancellationToken ct, bool past = false)
    {
        var red = r.Story;
        if (r.Failed is not { } failed) return await Stopped(red, "the red names no failed tests to look for a culprit with", tried, ct);
        var dir = await Fresh(p, step, slot);
        var held = await HoldingBranch(p, r, step, dir);
        var branch = held ?? Repo.DefaultBranch;
        var last = held is null ? StatusMark.Newest(await Repo.Statuses(ct: ct), Markers.SuiteContext(p), ok: true)?.Sha
            : await LastRelease(p, step.Worker.TagPrefixOf(p), dir, $"origin/{held}", ct);
        var reader = new SnapshotReader(ctx.Board, ctx.Repos, ctx.Locks!, ctx.Options);
        (string? Culprit, bool Race, string? Why) halved;
        try
        {
            halved = await Halve(product, branch, last, failed, step, dir, w, () => AnsweredMeanwhile(reader, r, past, w, ct), ct);
            await Answered(reader, r, past, ct);
        }
        catch (RedAnswered e)
        {
            await w.WriteLineAsync($"no culprit looked for any more: {e.Message}");
            return null;
        }
        if (halved.Race) return await Race(p, product, red, held, branch, failed, step, dir, w, ct);
        if (halved.Culprit is not { } found) return await Stopped(red, $"no culprit was found: {halved.Why}", tried, ct);
        tried.Add($"halving on `{branch}`: `{found[..8]}` is the first red commit");
        var tests = Tests(failed);
        var said = $"{HarnessTexts.Fill(ctx.Texts.HalvedTo, ("sha", found[..8]), ("branch", branch), ("tests", tests))} {ctx.Texts.Signature}";
        // The branch's commit is main's under another name when a fix was carried there.
        var own = CarriedFrom().Match(await Shell.GitOut(ct, dir, "log", "-1", "--format=%B", found)) is { Success: true } m ? m.Groups[1].Value : found;
        if (await CulpritRevert.MovesPin(ctx.Repos, own, dir, ct) is { } pinned)
        {
            await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.PinCulprit, ("sha", found[..8]), ("repo", pinned))} {ctx.Texts.Signature}\n{Markers.PinCulprit(own)}");
            await ctx.Board.SetStage(red, Stages.Analyze, ct);
            return null;
        }
        await ctx.Board.Comment(red, $"{said}\n{RedTriage.Marker(new Triage(failed.Select(t => new TriagedTest(t, RedTriage.Complex, Culprit: own)).ToList()))}");
        return null;
    }

    [GeneratedRegex(@"\(cherry picked from commit ([0-9a-f]{40})\)")] private static partial Regex CarriedFrom();

    // The triage's culprits reverted on main by the red's own PR, for the next steps to prove and land. What
    // ends the red instead comes back: a revert that does not apply.
    async Task<JobOutcome?> Reverted(Red r, Triage triage, JobStep step, string p, int slot, List<string> tried, CancellationToken ct)
    {
        var red = r.Story;
        var dir = await Fresh(p, step, slot);
        var revert = new CulpritRevert(ctx, Repo);
        var (pr, refused) = await revert.Open(red, triage, dir, ct);
        var shas = string.Join(", ", triage.Culprits.Select(c => $"`{c[..8]}`"));
        if (pr is not { } opened)
        {
            tried.Add($"reverting {shas}");
            return await Stopped(red, refused!, tried, ct);
        }
        tried.Add($"PR #{opened} reverts {shas}");
        await revert.SendBack(red, $"PR #{opened}", triage, dir, ct);
        var head = (await Shell.GitOut(ct, dir, "rev-parse", "HEAD")).Trim();
        await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.RevertOpened, ("pr", opened), ("branch", Repo.DefaultBranch))} {ctx.Texts.Signature}\n{Markers.Revert(head)}");
        await ctx.Board.SetStage(red, Stages.Review, ct);
        return null;
    }

    // The andon's two hours with no fix on main: said once, and the culprit found, when the triage named
    // none, and reverted.
    async Task<JobOutcome?> PastCap(string p, string product, Red r, JobStep step, int slot, TextWriter w, List<string> tried, CancellationToken ct)
    {
        await ctx.Board.Comment(r.Story, $"{ctx.Texts.CapReverted} {ctx.Texts.Signature}\n{Markers.Capped}");
        var triage = SortOf(r) is { Kind: RedTriage.Complex } named ? named : null;
        if (triage is null)
        {
            if (await Halved(p, product, r, step, slot, w, tried, ct, past: true) is { } ended) return ended;
            // A fix that merged meanwhile, or a pin's commit, leaves none: the red goes on from there.
            triage = SortOf((await ReadRed(r.Story, ct)) with { Lit = r.Lit });
            if (triage is not { Kind: RedTriage.Complex }) return null;
        }
        return await Reverted(r, triage, step, p, slot, tried, ct);
    }

    // The first commit of the branch past `last` — the last release, or main's last green — that turns the failed
    // tests red. The tip is run first: green, it is run once more, and green again is a race. A fix of
    // the red's, asked for before each probe, ends it by throwing (Answered).
    async Task<(string? Culprit, bool Race, string? Why)> Halve(string product, string branch, string? last, IReadOnlyList<string> failed, JobStep step, string dir, TextWriter w, Func<Task> answered, CancellationToken ct)
    {
        if (last is null) return (null, false, $"`{branch}` has no green or release to halve from");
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

    sealed class RedAnswered(string by) : Exception(by);

    // Throws when the red needs no culprit: a PR of its own is open and not red, or its fix has merged. Past
    // the two hours an open one is what the revert takes the place of. The open PR is read first, so one
    // that merges between the two reads is seen as merged.
    async Task Answered(SnapshotReader reader, Red r, bool past, CancellationToken ct)
    {
        if (!past && await reader.AwaitedNow(r.Story, ct) is { } open) throw new RedAnswered($"{open} is open");
        if ((await RedLanding.Of(ctx.Repos, ctx.Board, ctx.Markers, r.Story, r.Comments, r.Lit, r.Login, ct, Repo)).Fix is { } fix) throw new RedAnswered($"its fix merged ({fix.Sha[..Math.Min(8, fix.Sha.Length)]})");
    }

    // The same between two probes: a read the provider refuses costs no halving, since it is read again
    // before the next probe and before anything is reverted.
    async Task AnsweredMeanwhile(SnapshotReader reader, Red r, bool past, TextWriter w, CancellationToken ct)
    {
        try
        {
            await Answered(reader, r, past, ct);
        }
        catch (ProviderException e)
        {
            await w.WriteLineAsync($"halving: #{r.Story}'s PRs were not read: {e.Message}");
        }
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

    // No commit turns the failed tests red and they pass once more: each is filed as a `bug` that must
    // pass under load, the red story closes, and the release branch's tip — green twice — is cut.
    async Task<JobOutcome> Race(string p, string product, int red, string? held, string branch, IReadOnlyList<string> failed, JobStep step, string dir, TextWriter w, CancellationToken ct)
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
        await ctx.Board.Comment(red, $"{HarnessTexts.Fill(ctx.Texts.Race, ("branch", branch), ("tests", Tests(failed)), ("bug", string.Join(", ", bugs)))} {ctx.Texts.Signature}");
        await ctx.Board.Close(red, ct);
        var tip = (await Shell.Git(ct, dir, "rev-parse", "HEAD")).Trim();
        var what = $"#{red}'s red, a race ({string.Join(", ", bugs)})";
        if (held is null) return new JobOutcome($"{what}: closed — no release branch holds it, nothing is cut");
        if (Withheld is { } withheld) return new JobOutcome($"{what}: closed — {withheld}");
        var (version, numberless) = await VersionOf(p, dir, step, w, ct);
        if (numberless is not null) return new JobOutcome($"{what}: closed — {branch} is not cut: {numberless}", Failed: true);
        return await CutBranch(p, product, version, tip, dir, step, w, $"{what}: {branch} cut at {tip[..8]}", ct);
    }
}
