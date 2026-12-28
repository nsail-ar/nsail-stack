// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A cut that throws, for any reason, lets go of its claim on the head before the error leaves the job.
public sealed class ReleaseClaimTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-release-" + Guid.NewGuid().ToString("N"));

    string Remote => Path.Combine(_root, "remote.git");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    // The cut's first read throws; every status written is kept.
    sealed class Throwing(string remote, Exception e) : DevJobRunTests.FileRepository(remote), IRepository
    {
        public List<(string Context, string State)> Written { get; } = [];

        public new Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Written.Add((context, state));
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            throw e;
        }
    }

    public static TheoryData<Exception> Endings => [
        new ProviderTimeoutException("timed out GET /repos/acme/app/statuses/abc: canceled", new TaskCanceledException()),
        new OperationCanceledException(),
        new InvalidOperationException("boom"),
    ];

    [Theory]
    [MemberData(nameof(Endings))]
    public async Task ACutThatThrowsLetsGoOfItsClaim(Exception e)
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "M");
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:main");
        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["release"] = new WorkerOptions { Type = "Release", Product = "Shop" } },
        };
        var repo = new Throwing(Remote, e);
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var job = new ReleaseJob(new WorkItem(WorkKind.Release, null, null, "release", "the day's cut", "release-shop.yml", Worker: "release", ProductName: "Shop"), ctx);

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None));

        Assert.Same(e, thrown);
        Assert.Equal([(Markers.HeldContext("shop"), "failure"), (Markers.HeldContext("shop"), "success")], repo.Written);
    }

    // The last release is older than the newest page of releases: only the prefix's own lookup finds it.
    sealed class Idle(string remote, string tag) : DevJobRunTests.FileRepository(remote), IRepository
    {
        public List<string> Published { get; } = [];

        public new Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<Release>>([]);
        }

        public Task<Release?> LatestRelease(string tagPrefix, CancellationToken ct = default)
        {
            return Task.FromResult<Release?>(tag.StartsWith(tagPrefix, StringComparison.Ordinal) ? new Release(tag, DateTimeOffset.UtcNow.AddDays(-60), "") : null);
        }

        public new Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<StatusMark>>([]);
        }

        public new Task CreateRelease(string tag, CancellationToken ct = default, string? previous = null, bool latest = true)
        {
            Published.Add(tag);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AProductIdlePastTheNewestPageOfReleasesPublishesNothing()
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await File.WriteAllTextAsync(Path.Combine(seed, "paths.txt"), "src\n");
        Directory.CreateDirectory(Path.Combine(seed, "src"));
        await File.WriteAllTextAsync(Path.Combine(seed, "src", "a.txt"), "a");
        await Shell.Git(seed, "add", "-A");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "M");
        await Shell.Git(seed, "tag", "shop/v1.0.0");
        await File.WriteAllTextAsync(Path.Combine(seed, "other.txt"), "o");
        await Shell.Git(seed, "add", "-A");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "elsewhere");
        await Shell.Git(seed, "push", "-q", "origin", "HEAD:main", "shop/v1.0.0");
        var options = new HarnessOptions
        {
            Machine = "box",
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Workers = { ["release"] = new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml", Paths = "paths.txt" } },
        };
        var repo = new Idle(Remote, "shop/v1.0.0");
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        var job = new ReleaseJob(new WorkItem(WorkKind.Release, null, null, "release", "the day's cut", "release-shop.yml", Worker: "release", ProductName: "Shop"), ctx);

        var outcome = await job.Run(1, Path.Combine(_root, "job.log"), CancellationToken.None);

        Assert.True(outcome.Idle);
        Assert.Contains("nothing new for shop since shop/v1.0.0", outcome.Summary);
        Assert.Empty(repo.Published);
    }
}
