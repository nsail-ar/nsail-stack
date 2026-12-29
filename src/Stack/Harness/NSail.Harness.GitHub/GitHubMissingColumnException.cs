// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.GitHub;

// The board has no column by that name: a move it refuses, not a provider failure.
public sealed class GitHubMissingColumnException(int project, string field, string stage, IEnumerable<string> columns)
    : InvalidOperationException($"project {project}'s {field} has no column {stage} ({string.Join(", ", columns)})")
{
}
