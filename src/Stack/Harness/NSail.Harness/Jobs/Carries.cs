// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// What the default branch is still owed of a story fixed on a line's branch (ReleaseJob.LineBranch): each merge of
// the story into a line that nothing settled, oldest first. A merge is settled by a carry merged onto the default
// branch whose description names it, or by the harness's word on the story that the default branch takes no
// carry of it (Markers.Carried). When a carry merged says nothing: one opened while a later merge into the line
// was on its way carried the earlier one alone.
internal static class Carries
{
    public static Task<IReadOnlyList<PrRef>> Owed(RepositorySet repos, IBoard board, Markers markers, StoryNames names, int story, CancellationToken ct = default)
    {
        return repos.Lined ? Unsettled(repos, board, markers, names, story, ct) : Task.FromResult<IReadOnlyList<PrRef>>([]);
    }

    // What the default branch is owed of every merge into a line's branch, whatever became of its story — closed,
    // split, landed: the debt is the merge's. Asked of the code host for real, whatever line's work this process
    // has seen. `settled` keeps the merges found settled, which stay so: a later call does not ask for them.
    public static async Task<IReadOnlyList<(int Story, string Line, IReadOnlyList<PrRef> Prs)>> Debts(RepositorySet repos, IBoard board, Markers markers, StoryNames names, CancellationToken ct = default,
        ISet<int>? settled = null)
    {
        var debts = new List<(int, string, IReadOnlyList<PrRef>)>();
        var onLines = (await repos.Default.MergedInto("release/", ct)).Where(m => m.Pr.MergeSha is not null && ReleaseJob.IsLineBranch(m.Pr.Base)).ToList();
        foreach (var of in onLines.Where(m => settled?.Contains(m.Pr.Number) != true).GroupBy(m => m.Story).OrderBy(g => g.Key))
        {
            var owed = await Unsettled(repos, board, markers, names, of.Key, ct);
            foreach (var merge in of.Where(m => owed.All(pr => pr.Number != m.Pr.Number))) settled?.Add(merge.Pr.Number);
            if (owed.Count > 0) debts.Add((of.Key, owed[^1].Base, owed));
        }
        return debts;
    }

    static async Task<IReadOnlyList<PrRef>> Unsettled(RepositorySet repos, IBoard board, Markers markers, StoryNames names, int story, CancellationToken ct)
    {
        var home = repos.Default;
        var merged = await home.PrsOf(story, "merged", ct);
        var onLines = merged.Where(pr => pr.MergeSha is not null && ReleaseJob.IsLineBranch(pr.Base)).OrderBy(pr => pr.MergedAt).ToList();
        if (onLines.Count == 0) return onLines;
        var settled = new HashSet<int>();
        foreach (var carry in merged.Where(pr => names.IsCarry(pr.Head) && pr.OntoDefault(home.DefaultBranch)))
        {
            settled.UnionWith(Markers.CarriedIn((await home.Pr(carry.Number, ct)).Body));
        }
        if (onLines.Any(pr => !settled.Contains(pr.Number)))
        {
            var login = await home.Login(ct);
            foreach (var comment in (await board.Comments(story, ct)).Where(c => markers.Wrote(c, login)))
            {
                settled.UnionWith(Markers.CarriedIn(comment.Body));
            }
        }
        return [.. onLines.Where(pr => !settled.Contains(pr.Number))];
    }

    // What a story that wears `no-carry` still had owed, settled in the harness's words for its thread; null with
    // nothing owed. The label is honoured whenever it is put on, not only at the merge into the line.
    public static async Task<string?> Waived(JobContext ctx, int story, CancellationToken ct)
    {
        var owed = await Owed(ctx.Repos, ctx.Board, ctx.Markers, ctx.Names, story, ct);
        if (owed.Count == 0) return null;
        var said = HarnessTexts.Fill(ctx.Texts.CarryWaived, ("branch", owed[^1].Base), ("default", ctx.Repos.Default.DefaultBranch), ("prs", string.Join(", ", owed.Select(pr => $"#{pr.Number}"))));
        return $"{said} {ctx.Texts.Signature}\n{Markers.Carried(owed.Select(pr => pr.Number))}";
    }
}
