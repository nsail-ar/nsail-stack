// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Board;

// A story as the planner reads it. InVersion: it wears a milestone — the version it shipped in or, where
// an issue may be a release, the one it is planned for (Milestone). ParentPercent is -1 when the story
// has no parent epic; Blockers counts every blocker, closed ones too, and OpenBlockers lists the open
// ones. TouchedAt is the last comment, label change or column move on it; null when the board does not say.
public sealed record Issue(
    int Number,
    string Title,
    IReadOnlySet<string> Labels,
    string Stage,
    int SubIssues,
    IReadOnlyList<int> OpenBlockers,
    double ParentPercent,
    bool InVersion,
    int Parent,
    double OwnPercent,
    int Blockers = 0)
{
    public DateTimeOffset? TouchedAt { get; init; }

    // When the board says the story was filed.
    public DateTimeOffset? CreatedAt { get; init; }

    // Who the story is assigned to, by their login on the board.
    public IReadOnlyList<string> Assignees { get; init; } = [];

    // The milestone it wears; null with none. A release issue's names its version (ReleaseIssues).
    public Milestone? Milestone { get; init; }

    // The milestone its parent wears; null with none, and with no parent. It places the story where the
    // parent is closed, and so in no read of the open ones.
    public Milestone? ParentMilestone { get; init; }

    // How many of its sub-issues are open, wherever they live.
    public int OpenSubIssues { get; init; }

    public bool Has(string label)
    {
        return Labels.Contains(label);
    }
}
