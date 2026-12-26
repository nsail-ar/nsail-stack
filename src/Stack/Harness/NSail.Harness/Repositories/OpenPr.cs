// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Repositories;

// An open, non-draft PR as a whole-repository read sees it: Ci is the CI that runs outside the
// harness (Conflict when the head does not merge), UpdatedAt moves whenever anything on it does,
// GreenAt is when a green head's CI finished (null when it is not green).
// HeadRepo is where the head lives, Author who opened it, Base the branch it merges into (none read: the
// default), and CreatedAt when it was opened (none read: unknown).
public sealed record OpenPr(int Number, string Title, string Head, string Sha, CiState Ci, string Repo, string UpdatedAt, DateTimeOffset? GreenAt = null, string HeadRepo = "", string Author = "", string Base = "",
    DateTimeOffset? CreatedAt = null);
