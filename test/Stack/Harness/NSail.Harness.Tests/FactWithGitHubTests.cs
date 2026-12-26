// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Tests;

public class FactWithGitHubTests
{
    [Theory]
    [InlineData(null, "o/r", "writes to the real GitHub: missing HARNESS_TEST_GITHUB_TOKEN")]
    [InlineData("t", " ", "writes to the real GitHub: missing HARNESS_TEST_GITHUB_REPOSITORY (owner/name)")]
    [InlineData("", null, "writes to the real GitHub: missing HARNESS_TEST_GITHUB_TOKEN and HARNESS_TEST_GITHUB_REPOSITORY (owner/name)")]
    [InlineData("t", "o/r", null)]
    public void TheSkipNamesWhatIsMissing(string? token, string? repository, string? skip)
    {
        Assert.Equal(skip, FactWithGitHubAttribute.Missing(token, repository));
    }
}
