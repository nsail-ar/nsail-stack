// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Board;

// A story of another's family: the one it hangs under, or one that hangs under it.
public sealed record FamilyStory(int Number, string Title, bool Open)
{
    // How many issues hang from it, where the board said: with none, nobody asks for them.
    public int? SubIssues { get; init; }

    // The milestone it wears, where the board said.
    public Milestone? Milestone { get; init; }
}
