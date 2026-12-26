// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A complex red's culprit is reverted on the release branch as the red story's own PR onto that branch,
// the cut's other commits left standing, and the culprit's story is reopened in Ready, told why.
public sealed class CulpritRevertTests : IDisposable
{
    const string Release = "release/shop/20261222";
    const string Test = "Shop.E2E.TabTitleTests.ScreenWithNoTitleShowsTheApp";

    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-revert-" + Guid.NewGuid().ToString("N"));

    string Remote => Path.Combine(_root, "remote.git");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    static async Task<string> Commit(string seed, string file, string text, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(seed, file), text);
        await Shell.Git(seed, "add", file);
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
        return (await Shell.Git(seed, "rev-parse", "HEAD")).Trim();
    }

    [Fact]
    public async Task TheCulpritIsRevertedOnTheBranchAndItsStoryGoesBackToReady()
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Shell.Git(seed, "checkout", "-q", "-b", "main");
        await Commit(seed, "title.txt", "the app's name", "the start");
        await Shell.Git(seed, "checkout", "-q", "-b", Release);
        var culprit = await Commit(seed, "title.txt", "the router's title", "app#5: the router writes the tab's title (#50)");
        await Commit(seed, "other.txt", "kept", "app#6: another story of the cut (#51)");
        await Shell.Git(seed, "push", "-q", "origin", "main", Release);
        var dir = Path.Combine(_root, "work");
        await Shell.Git(_root, "clone", "-q", Remote, dir);

        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }], CommitName = "harness", CommitEmail = "harness@example.com" };
        var board = new MemoryBoard();
        board.Add(1, title: "Regression red on main (Shop)", stage: Stages.Analyze);
        board.Add(5, stage: Stages.Released, closedAt: DateTimeOffset.UtcNow.AddHours(-1));
        var repo = new DevJobRunTests.FileRepository(Remote);
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new DevJobRunTests.NoSeat(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        var triage = new Triage([new TriagedTest(Test, RedTriage.Complex, Culprit: culprit)]);
        var revert = new CulpritRevert(ctx);

        var (pr, refused) = await revert.Open(1, Release, triage, dir, CancellationToken.None);
        await revert.SendBack(1, $"PR #{pr}", triage, dir, CancellationToken.None);

        Assert.Null(refused);
        Assert.Equal(101, pr);
        Assert.Equal([Release], repo.Onto);
        Assert.Equal("story/app-1", Assert.Single(repo.Opened).Branch);
        var check = Path.Combine(_root, "check");
        await Shell.Git(_root, "clone", "-q", "-b", "story/app-1", Remote, check);
        Assert.Equal("the app's name", await File.ReadAllTextAsync(Path.Combine(check, "title.txt")));
        Assert.Equal("kept", await File.ReadAllTextAsync(Path.Combine(check, "other.txt")));
        var sent = board.Cards[5];
        Assert.Null(sent.ClosedAt);
        Assert.Equal(Stages.Ready, sent.Stage);
        Assert.Contains(sent.Comments, c => c.Body.Contains(Test, StringComparison.Ordinal) && c.Body.Contains("PR #101", StringComparison.Ordinal));
    }

    // A commit this branch cannot revert, and why Open says so: what a halving's comment and an analysis's quote.
    async Task<(string Sha, string Refused, string Dir)> Refused(bool merge)
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Shell.Git(seed, "checkout", "-q", "-b", Release);
        await Commit(seed, "título.txt", "the app's name", "the start");
        string culprit;
        if (merge)
        {
            await Shell.Git(seed, "checkout", "-q", "-b", "side");
            await Commit(seed, "side.txt", "side", "a side");
            await Shell.Git(seed, "checkout", "-q", Release);
            await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "merge", "-q", "--no-ff", "-m", "the side in", "side");
            culprit = (await Shell.Git(seed, "rev-parse", "HEAD")).Trim();
        }
        else
        {
            culprit = await Commit(seed, "título.txt", "the router's title", "the router writes the tab's title");
            await Commit(seed, "título.txt", "a later title", "a later change");
        }
        await Shell.Git(seed, "push", "-q", "origin", Release);
        var dir = Path.Combine(_root, "work");
        await Shell.Git(_root, "clone", "-q", "-b", Release, Remote, dir);
        var options = new HarnessOptions { CommitName = "harness", CommitEmail = "harness@example.com" };

        return (culprit, (await CulpritRevert.Revert(options, culprit, Release, dir))!, dir);
    }

    [Fact]
    public async Task ACulpritThatConflictsIsSaidByItsCommitAndItsFiles()
    {
        var (sha, refused, dir) = await Refused(merge: false);

        Assert.Equal($"`{sha[..8]}` does not revert cleanly on `{Release}`: it conflicts in `título.txt`", refused);
        Assert.Equal("", (await Shell.Git(dir, "status", "--porcelain")).Trim());
    }

    [Fact]
    public async Task ACulpritGitRefusesWithNoFileInConflictIsSaidByGitsFirstLine()
    {
        var (sha, refused, _) = await Refused(merge: true);

        Assert.Equal($"`{sha[..8]}` does not revert cleanly on `{Release}`: error: commit {sha} is a merge but no -m option was given.", refused);
        Assert.Equal("nothing to commit, working tree clean", CulpritRevert.Reason("HEAD detached at abc\nnothing to commit, working tree clean\n"));
    }
}
