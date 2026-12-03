// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Repositories;

namespace NSail.Harness.Planning;

// An open PR that merges a release branch back (MergeBack) as the planner weighs it: Gate is the
// harness's verdict at Sha (null: none yet, Pending: red only where main is red), Conflict when it
// does not merge with main.
public sealed record MergeBackPr(int Number, string Sha, string Branch, CiState? Gate, bool Conflict = false);
