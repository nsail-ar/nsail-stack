// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Board;

// A story as the planner reads it. InVersion: the board names the version it shipped in (on GitHub,
// a milestone). ParentPercent is -1 when the story has no parent epic; Blockers
// counts every blocker, closed ones too, and OpenBlockers lists the open ones. TouchedAt is the
// last comment, label change or column move on it; null when the board does not say.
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

    // What the board's version field says on it (a release issue's: ReleaseIssues); null where it says nothing.
    public string? Version { get; init; }

    // The board's version field holds on it a value that is no text: the field configured is of another
    // type, and no version can be read from it.
    public bool VersionMistyped { get; init; }

    // How many of its sub-issues are open, wherever they live.
    public int OpenSubIssues { get; init; }

    public bool Has(string label)
    {
        return Labels.Contains(label);
    }
}
