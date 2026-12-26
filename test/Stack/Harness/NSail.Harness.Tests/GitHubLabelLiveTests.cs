// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// The label's creation against the real GitHub, whose answers a fake only repeats. Run by hand, by filter,
// with a token that may write the repository's issues.
public class GitHubLabelLiveTests
{
    [FactWithGitHub]
    public async Task ALabelIsCreatedOnceAndCreatingItAgainIsNoError()
    {
        var repo = FactWithGitHubAttribute.Repository!;
        using var http = new HttpClient();
        GitHubClient.Configure(http, FactWithGitHubAttribute.Token!);
        var gh = new GitHubClient(http);
        var board = new GitHubBoard(gh, repo, new GitHubBoardOptions { Repository = repo, Project = 1 });
        var label = $"harness-test-{Guid.NewGuid():N}";
        try
        {
            await board.CreateLabel(label);
            await board.CreateLabel(label);
            await board.CreateLabel(label.ToUpperInvariant());

            // By its own address: the listing may lag a write.
            Assert.Equal(label, (await gh.Get($"repos/{repo}/labels/{label}")).GetProperty("name").GetString());
        }
        finally
        {
            await gh.Send(HttpMethod.Delete, $"repos/{repo}/labels/{label}");
        }
        var gone = await Assert.ThrowsAsync<GitHubException>(() => gh.Get($"repos/{repo}/labels/{label}"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, gone.HttpStatus);
    }
}

// A fact that writes to the real GitHub, skipped unless the environment names a token and a repository.
public sealed class FactWithGitHubAttribute : FactAttribute
{
    const string TokenVariable = "HARNESS_TEST_GITHUB_TOKEN";
    const string RepositoryVariable = "HARNESS_TEST_GITHUB_REPOSITORY";

    internal static string? Token => Environment.GetEnvironmentVariable(TokenVariable);
    internal static string? Repository => Environment.GetEnvironmentVariable(RepositoryVariable);

    public FactWithGitHubAttribute()
    {
        Skip = string.IsNullOrWhiteSpace(Token) || string.IsNullOrWhiteSpace(Repository) ? $"writes to the real GitHub: needs {TokenVariable} and {RepositoryVariable} (owner/name)" : null;
    }
}
