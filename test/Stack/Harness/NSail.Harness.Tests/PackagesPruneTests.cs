// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Pruning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;
using NSail.Telemetry;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace NSail.Harness.Tests;

public class PackagesPruneTests
{
    static readonly DateTimeOffset T = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    static readonly DateTimeOffset Fired = new(2026, 12, 17, 6, 0, 0, TimeSpan.Zero);
    static readonly string Context = Markers.ScheduledContext(WorkKind.Packages, "prune");

    static ContainerVersion Tagged(long id, int day, params string[] tags)
    {
        return new ContainerVersion(id, T.AddDays(day), tags);
    }

    static ContainerVersion Untagged(long id, DateTimeOffset at)
    {
        return new ContainerVersion(id, at, []);
    }

    static string Ids(IEnumerable<ContainerVersion> versions)
    {
        return string.Join(",", versions.Select(v => v.Id).Order());
    }

    [Fact]
    public void TheNewestTaggedVersionsStayAndTheOlderGo()
    {
        var versions = Enumerable.Range(1, 7).Select(n => Tagged(n, n, $"0.{n}.0")).ToList();

        var plan = PackagePrune.Select(versions, 5, []);

        Assert.Equal("3,4,5,6,7", Ids(plan.Keep));
        Assert.Equal("1,2", Ids(plan.Delete));
    }

    // A release's builds are counted apart: however many it took, the versions before it stay.
    [Fact]
    public void TheBuildsOfAReleasePushNoVersionOut()
    {
        var versions = new List<ContainerVersion>
        {
            Tagged(1, 1, "0.36.0"), Tagged(2, 2, "0.37.0"), Tagged(3, 3, "0.38.0"),
            Tagged(4, 4, "0.39.0-rc.1"), Tagged(5, 5, "0.39.0-rc.2"), Tagged(6, 6, "0.39.0-rc.3"), Tagged(7, 7, "0.39.0-rc.4", "0.39.0"),
        };

        var plan = PackagePrune.Select(versions, 2, []);

        Assert.Equal("3,5,6,7", Ids(plan.Keep));
        Assert.Equal("1,2,4", Ids(plan.Delete));
    }

    [Fact]
    public void APinnedTagStaysWithItsSiblings()
    {
        var pinned = Tagged(1, 1, "0.36.0");
        var sibling = Untagged(11, pinned.CreatedAt.AddMinutes(-3));
        var versions = new List<ContainerVersion> { pinned, sibling, Tagged(2, 2, "0.37.0"), Tagged(3, 3, "0.38.0") };

        var plan = PackagePrune.Select(versions, 1, ["0.36.0"]);

        Assert.Equal("1,3,11", Ids(plan.Keep));
        Assert.Equal("2", Ids(plan.Delete));
    }

    [Fact]
    public void UntaggedSiblingsInsideTheWindowStayAndOlderOnesGo()
    {
        var tag = Tagged(1, 1, "0.1.0");
        var versions = new List<ContainerVersion>
        {
            tag,
            Untagged(10, tag.CreatedAt),
            Untagged(11, tag.CreatedAt - PackagePrune.SiblingWindow),
            Untagged(12, tag.CreatedAt - PackagePrune.SiblingWindow - TimeSpan.FromSeconds(1)),
            Untagged(13, tag.CreatedAt.AddDays(-3)),
        };

        var plan = PackagePrune.Select(versions, 5, []);

        Assert.Equal("1,10,11", Ids(plan.Keep));
        Assert.Equal("12,13", Ids(plan.Delete));
    }

    [Fact]
    public void AnUntaggedVersionNewerThanTheNewestTagIsAPushInFlight()
    {
        var versions = new List<ContainerVersion> { Tagged(1, 1, "0.1.0"), Tagged(2, 2, "0.2.0"), Untagged(20, T.AddDays(5)) };

        var plan = PackagePrune.Select(versions, 1, []);

        Assert.Equal("2,20", Ids(plan.Keep));
        Assert.Equal("1", Ids(plan.Delete));
    }

    [Fact]
    public void APackageWithNoTagIsNotTouched()
    {
        var versions = new List<ContainerVersion> { Untagged(1, T), Untagged(2, T.AddDays(-30)) };

        var plan = PackagePrune.Select(versions, 1, []);

        Assert.Equal("1,2", Ids(plan.Keep));
        Assert.Empty(plan.Delete);
    }

    [Fact]
    public async Task APackageWhoseVersionsFailedToReadLosesNothingAndTheOthersArePruned()
    {
        var registry = new Registry
        {
            ["broken"] = null,
            ["web"] = [Tagged(1, 1, "0.1.0"), Tagged(2, 2, "0.2.0")],
        };

        var tally = await PackagePrune.Run(registry, "acme", 1, new Dictionary<string, List<string>>(), dryRun: false, TextWriter.Null, CancellationToken.None);

        Assert.Equal(("web", 1L), Assert.Single(registry.Deleted));
        Assert.Equal(new PruneTally(2, 1, 1, 1), tally);
    }

    [Fact]
    public async Task AFailedListingOfThePackagesDeletesNothing()
    {
        var registry = new Registry { Unlisted = true, ["web"] = [Tagged(1, 1, "0.1.0"), Tagged(2, 2, "0.2.0")] };

        var tally = await PackagePrune.Run(registry, "acme", 1, new Dictionary<string, List<string>>(), dryRun: false, TextWriter.Null, CancellationToken.None);

        Assert.Empty(registry.Deleted);
        Assert.Equal(new PruneTally(0, 0, 0, 1), tally);
    }

    [Fact]
    public async Task ADryRunDeletesNothingAndCountsWhatItWould()
    {
        var registry = new Registry { ["web"] = [Tagged(1, 1, "0.1.0"), Tagged(2, 2, "0.2.0"), Tagged(3, 3, "0.3.0")] };
        var said = new StringWriter();

        var tally = await PackagePrune.Run(registry, "acme", 1, new Dictionary<string, List<string>>(), dryRun: true, said, CancellationToken.None);

        Assert.Empty(registry.Deleted);
        Assert.Equal(new PruneTally(1, 1, 2, 0), tally);
        Assert.Contains("would delete", said.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PinsAreReadByPackageName()
    {
        var registry = new Registry { ["ops"] = [Tagged(1, 1, "0.36.0"), Tagged(2, 2, "0.37.0"), Tagged(3, 3, "0.38.0")] };
        var pinned = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase) { ["OPS"] = ["0.36.0"] };

        await PackagePrune.Run(registry, "acme", 1, pinned, dryRun: false, TextWriter.Null, CancellationToken.None);

        Assert.Equal(("ops", 2L), Assert.Single(registry.Deleted));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSummaryReachesTheLogStoreAsNumbers(bool dryRun)
    {
        var records = new Recorder();
        using (var factory = LoggerFactory.Create(logging =>
        {
            logging.AddOpenTelemetry(telemetry =>
            {
                telemetry.AddProcessor(new LogScrubber());
                telemetry.AddProcessor(records);
            });
        }))
        {
            PackagePrune.Summarize(factory.CreateLogger("packages:prune"), new PruneTally(12, 40, 7, 1), dryRun);
        }

        var seen = Assert.Single(records.Seen);
        Assert.Equal(12, seen["Packages"]);
        Assert.Equal(40, seen["Kept"]);
        Assert.Equal(7, seen["Deleted"]);
        Assert.Equal(1, seen["Failed"]);
        Assert.Equal("{OriginalFormat}", Assert.Single(seen, a => a.Value is string).Key);
    }

    [Fact]
    public void AFiringIsDueUntilAPruneIsMarkedAfterIt()
    {
        Assert.True(HarnessLoop.ScheduledDue([], Context, Fired));
        Assert.True(HarnessLoop.ScheduledDue([Done(Fired.AddDays(-1))], Context, Fired));
        Assert.True(HarnessLoop.ScheduledDue([new StatusMark("abc", Markers.ScheduledContext(WorkKind.Standup, "prune"), true, Fired.AddMinutes(3))], Context, Fired));
        Assert.False(HarnessLoop.ScheduledDue([Done(Fired.AddMinutes(3))], Context, Fired));
    }

    [Fact]
    public void ADuePruneIsPlannedOnceAndOneNotDueIsNot()
    {
        var o = new HarnessOptions
        {
            Workers = { ["prune"] = new WorkerOptions { Type = "Packages", When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 3 * * *" } } } },
        };
        var workers = Worker.Compile(o);

        var due = WorkerPlanner.Make(new Fixture().Build() with { DueScheduled = ["prune"] }, workers, new PlannerOptions());
        var idle = WorkerPlanner.Make(new Fixture().Build(), workers, new PlannerOptions());

        var item = Assert.Single(due.Items);
        Assert.Equal(WorkKind.Packages, item.Kind);
        Assert.Equal("prune", item.Worker);
        Assert.Equal("packages-prune", HarnessLoop.CutOf(item));
        Assert.Empty(idle.Items);
    }

    [Fact]
    public void APackagesWorkerNeedsASchedule()
    {
        var o = new HarnessOptions { Workers = { ["prune"] = new WorkerOptions { Type = "Packages" } } };

        var refused = Assert.ThrowsAny<Exception>(() => Worker.Compile(o));

        Assert.Contains("When.Schedule", refused.Message, StringComparison.Ordinal);
    }

    // A prune that could not prune — a package failed, or there was no token to prune with — ends failed and
    // says so above the routine line. Its firing is marked all the same: it is tried once, not every pass.
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    public async Task APruneThatCouldNotPruneEndsFailedAndStillMarksItsFiring(bool token, bool listed, bool failed)
    {
        var o = new HarnessOptions
        {
            Machine = "box",
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Packages = new ContainerPackagesOptions { Token = token ? "t" : null },
            Workers = { ["prune"] = new WorkerOptions { Type = "Packages", When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 3 * * *" } } } },
        };
        var repo = new Marks();
        var logs = new DevJobRunTests.Lines();
        var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(repo, o.Repositories[0])]), new Dictionary<string, Workspace>(), new NoAgent(), o, [], logs, new BuildLeases(1))
        {
            Packages = new Registry { Unlisted = !listed },
        };
        var log = Path.Combine(Path.GetTempPath(), $"harness-prune-{Guid.NewGuid():N}.log");

        JobOutcome outcome;
        try
        {
            outcome = await new PackagesJob(new WorkItem(WorkKind.Packages, null, null, "packages", "due", Worker: "prune"), ctx).Run(1, log, CancellationToken.None);
        }
        finally
        {
            File.Delete(log);
        }

        Assert.Equal(failed, outcome.Failed);
        Assert.Equal(failed, logs.Written.Any(l => l.Level == LogLevel.Warning));
        Assert.Equal(Context, Assert.Single(repo.Written));
    }

    static StatusMark Done(DateTimeOffset at)
    {
        return new StatusMark("abc", Context, true, at);
    }

    // A package listed with null versions fails its read.
    sealed class Registry : Dictionary<string, List<ContainerVersion>?>, IContainerPackages
    {
        public bool Unlisted { get; init; }
        public List<(string, long)> Deleted { get; } = [];

        public Task<IReadOnlyList<string>> Names(string owner, CancellationToken ct = default)
        {
            if (Unlisted) throw new ProviderException("500 GET orgs/acme/packages");
            return Task.FromResult<IReadOnlyList<string>>(Keys.Order(StringComparer.Ordinal).ToList());
        }

        public Task<IReadOnlyList<ContainerVersion>> Versions(string owner, string package, CancellationToken ct = default)
        {
            return this[package] is { } versions
                ? Task.FromResult<IReadOnlyList<ContainerVersion>>(versions)
                : throw new ProviderException($"500 GET orgs/acme/packages/container/{package}/versions?page=2");
        }

        public Task Delete(string owner, string package, long version, CancellationToken ct = default)
        {
            Deleted.Add((package, version));
            return Task.CompletedTask;
        }
    }

    // No mark of any firing yet; every status written is kept.
    sealed class Marks() : DevJobRunTests.FileRepository("unused"), IRepository
    {
        public List<string> Written { get; } = [];

        public new Task<string> Head(string branch, CancellationToken ct = default)
        {
            return Task.FromResult("abc");
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Written.Add(context);
            return Task.CompletedTask;
        }

        public new Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<StatusMark>>([]);
        }
    }

    // LogRecord instances are pooled: what a test keeps is what it read on the way out.
    sealed class Recorder : BaseProcessor<LogRecord>
    {
        public List<Dictionary<string, object?>> Seen { get; } = [];

        public override void OnEnd(LogRecord data)
        {
            Seen.Add((data.Attributes ?? []).ToDictionary(a => a.Key, a => a.Value));
        }
    }
}
