// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Repositories;

// A story's PR, in whichever of the repositories it was built in; a merged one names its merge commit and
// the branch it merged into (Base; empty reads as the default branch).
public sealed record PrRef(int Number, string Title, string Head, DateTimeOffset? MergedAt, string Repo, string? MergeSha = null, string Base = "")
{
    // Whether it merges into the repository's default branch, given by name.
    public bool OntoDefault(string defaultBranch)
    {
        return Base.Length == 0 || Base == defaultBranch;
    }
}

public sealed record MergedPr(PrRef Pr, string Body);
