// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Tests;

// A fact that writes to the real GitHub, skipped unless the environment names a token and a repository.
public sealed class FactWithGitHubAttribute : FactAttribute
{
    internal const string TokenVariable = "HARNESS_TEST_GITHUB_TOKEN";
    internal const string RepositoryVariable = "HARNESS_TEST_GITHUB_REPOSITORY";

    internal static string? Token => Environment.GetEnvironmentVariable(TokenVariable);
    internal static string? Repository => Environment.GetEnvironmentVariable(RepositoryVariable);

    public FactWithGitHubAttribute()
    {
        Skip = Missing(Token, Repository);
    }

    internal static string? Missing(string? token, string? repository)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(token)) missing.Add(TokenVariable);
        if (string.IsNullOrWhiteSpace(repository)) missing.Add($"{RepositoryVariable} (owner/name)");
        return missing.Count == 0 ? null : $"writes to the real GitHub: missing {string.Join(" and ", missing)}";
    }
}
