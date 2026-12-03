// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// The heads its reviewer approved for the default branch, in PR order. A queued head is gated on top of
// the ones before it, and its green records the tree it tested (Markers.GateStack); it lands after them,
// when landing it makes that same tree, so one landing no longer lapses the greens behind it. A red
// one, or one that conflicts, leaves the queue: what was stacked on it no longer makes its tree and is
// gated again.
public static class MergeQueue
{
    // The queued heads before this one, oldest first.
    public static IReadOnlyList<(int Pr, string Sha)> Ahead(StoryPr pr, BoardSnapshot board)
    {
        if (!pr.Queued) return [];
        return [.. board.Prs.Where(q => q.Queued && q.Repo == pr.Repo && q.Number < pr.Number && q.Gate != CiState.Red && q.Ci != CiState.Conflict)
            .OrderBy(q => q.Number).Select(q => (q.Number, q.Sha))];
    }
}
