// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// An open PR that moves a pin (PinOptions.Branch) as the planner weighs it: Gate is the harness's
// verdict at Sha (null: none yet, Pending: red only where main is red), Conflict when it does not
// merge with main.
public sealed record PinBump(int Number, string Sha, string Version, CiState? Gate, bool Conflict = false);
