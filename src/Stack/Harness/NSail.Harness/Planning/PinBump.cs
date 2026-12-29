// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// An open PR that moves a pin (PinOptions.Branch) as the planner weighs it: Gate is the harness's
// verdict at Sha (null: none yet, or a green that ran less than the fleet's browser suites, PinBumps.Standing;
// Pending: red only where main is red), Conflict when it does not
// merge with main. Waits outside the pin's window (PinOptions.Lands), and Story is the released story
// its body names, read only then: a failed release's fix goes at once. Held is the story a red head's
// tests, or its build's red over merged work, went to (PinBumps.Hold, HoldBuild), and HeldSince the PR's first such red; Clash is the story the head's
// conflict with main went to (PinBumps.Clash). Repository is the pinned one.
// Based: an open PR merges into the pin's branch, where the story its red tests went to is built.
public sealed record PinBump(int Number, string Sha, string Version, CiState? Gate, bool Conflict = false, bool Waits = false, int? Story = null)
{
    public string Repository { get; init; } = "";

    public bool Based { get; init; }

    public int? Held { get; init; }

    public DateTimeOffset? HeldSince { get; init; }

    public int? Clash { get; init; }
}
