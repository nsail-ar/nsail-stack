// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Jobs;

// A complex red's fix is no builder's: the commits of the cut that broke a rule they never dropped
// (the triage's culprits) are reverted on the release branch, as the red story's own PR, newest first.
// The gate judges it and it lands on green with no read (ReviewJob); the red fix's cut runs the failed
// tests again on the branch, and the merge-back carries the revert to the default branch. Each
// culprit's story is opened again in Ready, told which test it turned red, to be built again.
public sealed class CulpritRevert(JobContext ctx)
{
    // The revert's PR onto the branch, or why there is none (a culprit that does not revert cleanly).
    public async Task<(int? Pr, string? Refused)> Open(int story, string release, Triage triage, string dir, CancellationToken ct)
    {
        var workspace = ctx.Workspace;
        var branch = ctx.Names.Branch(ctx.Repos.OptionsOf(ctx.Repo).BranchPrefix, story);
        var history = (await Shell.GitOut(ct, dir, "rev-list", "--topo-order", $"origin/{release}")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var culprits = Newest(triage.Culprits, history);
        await Shell.Git(ct, dir, "checkout", "-q", "-B", branch, $"origin/{release}");
        foreach (var sha in culprits)
        {
            if (await Revert(ctx.Options, sha, release, dir) is { } refused) return (null, refused);
        }
        await Shell.Git(ct, dir, [.. workspace.Guard, "push", "-q", "--force", workspace.Url, $"HEAD:refs/heads/{branch}"]);
        var tests = string.Join("\n", triage.Tests.Where(t => t.Culprit is not null).Select(t => $"- `{t.Test}` — `{t.Culprit![..8]}`"));
        var body = $"{HarnessTexts.Fill(ctx.Texts.RevertBody, ("branch", release), ("story", ctx.Names.Ref(story)), ("tests", tests))}\n\n{ctx.Texts.Signature}";
        var title = ctx.Names.PrTitle(story, HarnessTexts.Fill(ctx.Texts.RevertTitle, ("shas", string.Join(", ", culprits.Select(c => c[..8]))), ("branch", release)));
        var open = (await ctx.Repo.OpenPrs(ct)).FirstOrDefault(p => p.Head == branch);
        return (open?.Number ?? await ctx.Repo.CreatePr(branch, title, body, ct, onto: release), null);
    }

    // The commit reverted on the checkout, or why it was not, with nothing of it left there: the files in
    // conflict, or git's own reason when it names none.
    internal static async Task<string?> Revert(HarnessOptions options, string sha, string branch, string dir)
    {
        var reverted = await Shell.Run("git", ["-c", $"user.name={options.CommitName}", "-c", $"user.email={options.CommitEmail}", "revert", "--no-edit", sha], dir);
        if (reverted.ExitCode == 0) return null;
        var unmerged = await Shell.GitOut(dir, "-c", "core.quotePath=false", "diff", "--name-only", "--diff-filter=U");
        await Shell.Run("git", ["revert", "--abort"], dir);
        var files = Lines(unmerged).Distinct().Select(f => $"`{f}`").ToList();
        return $"`{sha[..8]}` does not revert cleanly on `{branch}`: {(files.Count > 0 ? $"it conflicts in {string.Join(", ", files)}" : Reason(reverted.Output))}";
    }

    // The first line git refuses with; a revert that would change nothing says so on its last line, after
    // the state of the checkout.
    internal static string Reason(string output)
    {
        var lines = Lines(output);
        return lines.FirstOrDefault(l => l.StartsWith("error:", StringComparison.Ordinal) || l.StartsWith("fatal:", StringComparison.Ordinal)) ?? lines.LastOrDefault() ?? "git gave no reason";
    }

    static string[] Lines(string output)
    {
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // Each culprit's story, read off its commit's subject, opened again in Ready with the tests it
    // turned red and where it was reverted. A culprit whose subject names no story has none to send
    // back: the revert's PR and the red story's comment name its sha.
    public async Task SendBack(int red, string where, Triage triage, string dir, CancellationToken ct)
    {
        foreach (var group in triage.Tests.Where(t => t.Culprit is not null).GroupBy(t => t.Culprit!))
        {
            var subject = await Shell.GitOut(ct, dir, "log", "-1", "--format=%s", group.Key);
            if (PinBumps.StoryOf(subject, ctx.Names.Key) is not { } story || story == red) continue;
            var tests = string.Join(", ", group.Select(t => $"`{t.Test}`"));
            await ctx.Board.Reopen(story, ct);
            await ctx.Board.SetStage(story, Stages.Ready, ct);
            await ctx.Board.Comment(story, $"{HarnessTexts.Fill(ctx.Texts.CulpritReverted, ("sha", group.Key[..8]), ("tests", tests), ("story", ctx.Names.Ref(red)), ("where", where))} {ctx.Texts.Signature}");
        }
    }

    // The culprits newest first, as the branch's history orders them; one the history does not hold last.
    internal static IReadOnlyList<string> Newest(IReadOnlyList<string> culprits, IReadOnlyList<string> history)
    {
        var order = history.Select((sha, i) => (sha, i)).ToDictionary(h => h.sha, h => h.i);
        return culprits.OrderBy(c => order.GetValueOrDefault(c, int.MaxValue)).ToList();
    }
}
