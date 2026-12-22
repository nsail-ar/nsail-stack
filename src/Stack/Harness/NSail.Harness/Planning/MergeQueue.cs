// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// The heads for the default branch that can still land as they stand, in PR order, approved or not: gated
// green or not judged yet at their head, and not sent back by their read. A queued head is gated on top of
// the ones before it, its first gate too, and its green records the tree it tested (Markers.GateStack); it lands after them,
// when landing it makes that same tree, so one landing no longer lapses the greens behind it. Only a head
// that can land holds a place: one red, waiting on main's red, conflicting, or whose story is held or in a column no gate takes
// leaves the queue, and what was stacked on it no longer makes its tree and is gated again. The fix of
// a red, main's, a release suite's or a merge-back's that did not land, queues behind nothing: the
// red holds the line behind it.
public static class MergeQueue
{
    // The queued heads before this one, oldest first.
    public static IReadOnlyList<(int Pr, string Sha)> Ahead(StoryPr pr, BoardSnapshot board, Func<int, bool> free, bool fixesRed = false)
    {
        if (!pr.Queued || fixesRed) return [];
        return [.. board.Prs.Where(q => q.Queued && q.Repo == pr.Repo && q.Number < pr.Number && Holds(q) && free(q.Story))
            .OrderBy(q => q.Number).Select(q => (q.Number, q.Sha))];
    }

    // A head that can still land as it stands: gated green, or not judged yet, and not sent back by its read.
    static bool Holds(StoryPr q)
    {
        return q.Gate is null or CiState.Green && q.Ci != CiState.Conflict && q.Word != "findings";
    }
}
