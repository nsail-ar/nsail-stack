// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// The heads for the default branch their reviewer read clean and that can still land as they stand, in PR
// order: gated green or not judged yet at their head. A head is gated on top of the approved ones before
// it, its first gate too, and its green records the tree it tested (Markers.GateStack); an approved one
// lands after them, when landing it makes that same tree, so one landing does not lapse the greens behind
// it. A head not read clean holds no place, so no approved head waits for a read: its green stands while
// what lands leaves its tree or, stacked on no head, touches nothing it builds on, and is gated again otherwise. Nor does one
// red, waiting on main's red, conflicting, or whose story is held or in a column no gate takes: what was
// stacked on it no longer makes its tree and is gated again. The fix of a red, main's, a release suite's
// or a merge-back's that did not land, queues behind nothing: the red holds the line behind it.
public static class MergeQueue
{
    // The heads before this one that hold a place, oldest first.
    public static IReadOnlyList<(int Pr, string Sha)> Ahead(StoryPr pr, BoardSnapshot board, Func<int, bool> free, bool fixesRed = false)
    {
        if (!pr.Queued || fixesRed) return [];
        return [.. board.Prs.Where(q => q.Queued && q.Repo == pr.Repo && q.Number < pr.Number && Holds(q) && free(q.Story))
            .OrderBy(q => q.Number).Select(q => (q.Number, q.Sha))];
    }

    // A head read clean that can still land as it stands: gated green, or not judged yet.
    static bool Holds(StoryPr q)
    {
        return q.Approved && q.Gate is null or CiState.Green && q.Ci != CiState.Conflict;
    }
}
