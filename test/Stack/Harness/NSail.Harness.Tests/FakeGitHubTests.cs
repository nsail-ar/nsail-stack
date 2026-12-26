// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// The fake refuses what GitHub refuses, so a test cannot go green on a call the fleet would lose.
public class FakeGitHubTests
{
    const string Move = """
        mutation UpdateRefs($r:ID!,$u:[RefUpdate!]!){updateRefs(input:{repositoryId:$r,refUpdates:$u}){clientMutationId}}
        """;

    static GitHubClient Client(string accept)
    {
        var http = new HttpClient(new FakeGitHub { Locked = [7] }) { BaseAddress = new Uri("https://api.github.com/") };
        http.DefaultRequestHeaders.Accept.ParseAdd(accept);
        return new GitHubClient(http) { Delay = (_, _) => Task.CompletedTask };
    }

    [Theory]
    [InlineData("0123456789012345678901234567890123456789")]
    [InlineData("0000000000000000000000000000000000000000")]
    public async Task UpdateRefsIsRefusedOnARefThatPointsAtATag(string after)
    {
        var update = new { r = "R_1", u = new[] { new { name = "refs/locks/app-7", afterOid = after, force = true } } };

        var e = await Assert.ThrowsAsync<GitHubException>(() => Client(FakeGitHub.UpdateRefsPreview).GraphQl(Move, update));

        Assert.Equal("GraphQL: Invalid object type tag, expected commit", e.Message);
    }

    [Fact]
    public async Task UpdateRefsIsNotInTheSchemaWithoutItsPreview()
    {
        var e = await Assert.ThrowsAsync<GitHubException>(() => Client("application/vnd.github+json").GraphQl(Move));

        Assert.Equal("GraphQL: Field 'updateRefs' doesn't exist on type 'Mutation'", e.Message);
    }

    [Fact]
    public async Task ACallTheFakeDoesNotKnowIsNeverAnsweredAsData()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Client("application/vnd.github+json").GraphQl("mutation{unheardOf}"));
    }
}
