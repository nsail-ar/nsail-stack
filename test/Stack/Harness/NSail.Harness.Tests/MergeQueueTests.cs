// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// Only a head read clean holds a place in the merge queue: an approved head waits for the approved ones
// before it and for no unread one, and a gate stacks a head on them: each that merges, in order, then the head.
public sealed class MergeQueueTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("queue").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    static List<string> Lines(Fixture f)
    {
        return SampleWorkers.Plan(f.Build(), new PlannerOptions(Gate: true)).Items.Select(i => i.ToString()).ToList();
    }

    [Theory]
    [InlineData(null, CiState.Green)]
    [InlineData(null, null)]
    [InlineData("findings", CiState.Green)]
    public void AnApprovedHeadBehindAnOlderOneNotReadCleanLandsAtOnce(string? word, CiState? gate)
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10, word: word, sha: "a10", gate: gate, queued: true)
            .Story(2, "In-Progress").Pr(2, 20, word: "approved", gate: CiState.Green, queued: true);

        Assert.Contains("review PR #20 (story #2)", Lines(f));
    }

    // The older one green, or gated again after its green lapsed: its clean read keeps its place.
    [Theory]
    [InlineData(CiState.Green)]
    [InlineData(null)]
    public void AnApprovedHeadBehindAnApprovedOlderOneWaitsForIt(CiState? gate)
    {
        var f = new Fixture().Story(1, "In-Progress").Pr(1, 10, word: "approved", sha: "a10", gate: gate, queued: true)
            .Story(2, "In-Progress").Pr(2, 20, word: "approved", gate: CiState.Green, queued: true);

        Assert.DoesNotContain("review PR #20 (story #2)", Lines(f));
    }

    [Fact]
    public async Task TheHeadGoesOnTheQueueAndOneThatDoesNotMergeIsLeftOut()
    {
        var main = await Base();
        var first = await Branch("q-1", main, "a.txt", "first");
        var clash = await Branch("q-2", main, "a.txt", "clash");
        var head = await Branch("head", main, "b.txt", "head");
        await Shell.Git(_dir, "checkout", "-q", "--detach", head);

        var (stacked, onStack) = await GateJob.Stack(_dir, head, main, [(1, first), (2, clash), (3, clash)], TextWriter.Null);

        Assert.Equal([(1, first)], stacked);
        Assert.Equal("first", File.ReadAllText(Path.Combine(_dir, "a.txt")));
        Assert.Equal("head", File.ReadAllText(Path.Combine(_dir, "b.txt")));
        Assert.Equal(onStack, (await Shell.Git(_dir, "rev-parse", "HEAD^1")).Trim());
    }

    [Fact]
    public async Task AHeadThatDoesNotMergeOntoTheQueueIsGatedOnMainAlone()
    {
        var main = await Base();
        var first = await Branch("q-1", main, "a.txt", "first");
        var head = await Branch("head", main, "a.txt", "other");
        await Shell.Git(_dir, "checkout", "-q", "--detach", head);

        var (stacked, onStack) = await GateJob.Stack(_dir, head, main, [(1, first)], TextWriter.Null);

        Assert.Empty(stacked);
        Assert.Null(onStack);
        Assert.Equal(head, (await Shell.Git(_dir, "rev-parse", "HEAD")).Trim());
    }

    async Task<string> Base()
    {
        await Shell.Git(_dir, "init", "-q", "-b", "main");
        await Shell.Git(_dir, "config", "user.name", "t");
        await Shell.Git(_dir, "config", "user.email", "t@example.com");
        await Commit("base.txt", "base", "base");
        return await Head();
    }

    async Task<string> Branch(string name, string from, string file, string text)
    {
        await Shell.Git(_dir, "checkout", "-q", "-b", name, from);
        await Commit(file, text, name);
        return await Head();
    }

    async Task Commit(string file, string text, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, file), text);
        await Shell.Git(_dir, "add", ".");
        await Shell.Git(_dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
    }

    async Task<string> Head()
    {
        return (await Shell.Git(_dir, "rev-parse", "HEAD")).Trim();
    }
}
