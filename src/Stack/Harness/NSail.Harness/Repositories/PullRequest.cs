// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Repositories;

// Base is the branch the PR merges into; empty reads as the default branch. Merged: closed by its merge.
// Author: the login that opened it, whose description's markers count only when it is the harness's.
public sealed record PullRequest(int Number, string Title, bool Open, string HeadRef, string HeadSha, bool Conflicting, string Body = "", string HeadRepo = "", string Base = "")
{
    public bool Merged { get; init; }

    public string Author { get; init; } = "";

    // How many commits its head holds that its base does not.
    public int Commits { get; init; }
}
