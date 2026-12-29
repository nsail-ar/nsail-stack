// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A check that names Publish puts what its command wrote on a branch of its own once its suite is
// green: one commit, the output alone, forced over the last one; a red publishes nothing.
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class CheckPublishTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-publish-" + Guid.NewGuid().ToString("N"));

    string Remote => Path.Combine(_root, "remote.git");

    string Other => Path.Combine(_root, "other.git");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    sealed class Unmarked(string remote, string name = "acme/app") : DevJobRunTests.FileRepository(remote), IRepository
    {
        public new string Name => name;

        public new Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<StatusMark>>([]);
        }

        public new Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<Release>>([]);
        }
    }

    async Task<(JobOutcome Outcome, string Head)> Check(string script, bool elsewhere = false, int? red = null, MemoryBoard? board = null)
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Other);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "head");
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:main");
        var head = await Shell.Git(seed, "rev-parse", "HEAD");

        var command = Path.Combine(_root, "map.sh");
        Executable.Write(command, script);
        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }, new RepositoryOptions { Name = "acme/lib", Label = "area:lib" }],
            Workers =
            {
                ["map"] = new WorkerOptions
                {
                    Type = "Release", Product = "Map", Command = command,
                    Publish = new PublishOptions { Branch = "map", Path = "artifacts/map" },
                    Repository = elsewhere ? "acme/lib" : null,
                },
            },
        };
        // The checked repository is the one at Remote: the default one, or acme/lib when elsewhere.
        var repo = new Unmarked(elsewhere ? Other : Remote);
        if (red is { } fixedRed) repo.Merges[fixedRed] = new Merge(head, DateTimeOffset.UtcNow);
        var lib = new Unmarked(elsewhere ? Remote : Other, "acme/lib");
        var workspaces = new Dictionary<string, Workspace>
        {
            [repo.Name] = new Workspace(Path.Combine(_root, "ws"), elsewhere ? Other : Remote, null, 1, "Gru", "gru@example.com"),
            [lib.Name] = new Workspace(Path.Combine(_root, "ws-lib"), elsewhere ? Remote : Other, null, 1, "Gru", "gru@example.com"),
        };
        var ctx = new JobContext(board ?? new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0]), (lib, options.Repositories[1])]), workspaces,
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var job = new ReleaseJob(new WorkItem(WorkKind.Release, red, null, "release", "a hand's", "suite:map", null, Worker: "map", ProductName: "Map"), ctx);
        return (await job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None), head);
    }

    [FactOn("linux")]
    public async Task AGreenChecksOutputIsTheOneCommitOfItsBranch()
    {
        var (outcome, head) = await Check("#!/bin/sh\nmkdir -p artifacts/map/deep\necho \"$1\" > artifacts/map/map.tsv\necho x > artifacts/map/deep/more.txt\n");

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal("1", await Shell.Git(Remote, "rev-list", "--count", "map"));
        Assert.Equal("Map", await Shell.Git(Remote, "show", "map:map.tsv"));
        Assert.Equal("x", await Shell.Git(Remote, "show", "map:deep/more.txt"));
        Assert.Equal($"map at {head}", await Shell.Git(Remote, "log", "-1", "--format=%s", "map"));
    }

    [FactOn("linux")]
    public async Task ACheckOfAnotherRepositoryPublishesOnThatRepository()
    {
        var (outcome, head) = await Check("#!/bin/sh\nmkdir -p artifacts/map\necho \"$1\" > artifacts/map/map.tsv\n", elsewhere: true);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal($"map at {head}", await Shell.Git(Remote, "log", "-1", "--format=%s", "map"));
        Assert.Empty(await Shell.Git(Other, "branch", "--list", "map"));
    }

    [FactOn("linux")]
    public async Task ARedCheckPublishesNothing()
    {
        var (outcome, _) = await Check("#!/bin/sh\nmkdir -p artifacts/map\necho red > artifacts/map/map.tsv\nexit 1\n");

        Assert.True(outcome.Failed);
        Assert.Empty(await Shell.Git(Remote, "branch", "--list", "map"));
    }

    [FactOn("linux")]
    public async Task AGreenCheckThatWroteNothingFailsSayingSoAndPublishesNothing()
    {
        var (outcome, _) = await Check("#!/bin/sh\nexit 0\n");

        Assert.True(outcome.Failed);
        Assert.Contains("not published: nothing under artifacts/map", outcome.Summary);
        Assert.Empty(await Shell.Git(Remote, "branch", "--list", "map"));
    }

    // A check's red whose fix is on main closes on the check's green there, whose output is published as any green's.
    [FactOn("linux")]
    public async Task ARedsFixGreenOnMainPublishesTheChecksOutputAndClosesIt()
    {
        var board = new MemoryBoard();
        var card = board.Add(7, title: "Regression red on main (Map)", stage: Stages.Merged);

        var (outcome, head) = await Check("#!/bin/sh\nmkdir -p artifacts/map\necho \"$1\" > artifacts/map/map.tsv\n", red: 7, board: board);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal($"map at {head}", await Shell.Git(Remote, "log", "-1", "--format=%s", "map"));
        Assert.NotNull(card.ClosedAt);
    }

    // A red's cut green on its tests whose publication fails says the step on the red, once, and puts
    // `hand` on it: its cut is not planned again until a hand lifts it (WaitsTests). The day's cut has no red.
    [FactOn("linux")]
    public async Task ARedsCutThatFailsToPublishSaysTheStepOnTheRedAndPutsHandOnIt()
    {
        var board = new MemoryBoard();
        var card = board.Add(7, title: "Regression red on main (Map)", stage: Stages.Merged);

        var (outcome, _) = await Check("#!/bin/sh\nexit 0\n", red: 7, board: board);

        Assert.True(outcome.Failed);
        var said = Assert.Single(card.Comments);
        Assert.Contains("its output was not published: nothing under artifacts/map", said.Body);
        Assert.Contains(Labels.Hand, card.Labels);
    }

    [FactOn("linux")]
    public async Task TheDaysCutThatFailsToPublishWritesOnNoStory()
    {
        var board = new MemoryBoard();
        var card = board.Add(7, title: "Regression red on main (Map)", stage: Stages.Merged);

        var (outcome, _) = await Check("#!/bin/sh\nexit 0\n", board: board);

        Assert.True(outcome.Failed);
        Assert.Empty(card.Comments);
        Assert.DoesNotContain(Labels.Hand, card.Labels);
    }
}
