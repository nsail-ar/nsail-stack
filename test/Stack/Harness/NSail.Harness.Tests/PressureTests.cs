// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Builds;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// While the kernel reports the machine saturated, or its memory available is under the floor, no new
// job starts, of any kind, and the plan says why; with no reading nothing is held. The build turns are
// what the machine's memory holds.
public sealed class PressureTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("pressure").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    static readonly Plan Work = new(
    [
        new WorkItem(WorkKind.Gate, 1, 10, "gate", "no gate at this head"),
        new WorkItem(WorkKind.Dev, 2, null, "bug", "bug"),
        new WorkItem(WorkKind.Main, null, null, "red", "main moved"),
    ], [], ["an earlier note"]);

    static readonly Limits Room = new(Agents: 4, Builds: 3, Browsers: 1);

    [Fact]
    public void TheKernelsLinesAreReadAtTheirMinuteAverage()
    {
        File.WriteAllText(Path.Combine(_root, "memory"), "some avg10=40.00 avg60=35.10 avg300=20.00 total=1\nfull avg10=30.00 avg60=23.40 avg300=10.00 total=1\n");
        File.WriteAllText(Path.Combine(_root, "cpu"), "some avg10=90.00 avg60=81.00 avg300=70.00 total=1\nfull avg10=0.00 avg60=0.00 avg300=0.00 total=0\n");

        Assert.Equal(new PressureReading(23.4, 81), new ProcPressure(_root, Path.Combine(_root, "meminfo")).Read());
    }

    [Fact]
    public void AMachineWithNoPressureFilesReadsNothingAndHoldsNothing()
    {
        var reading = new ProcPressure(Path.Combine(_root, "absent"), Path.Combine(_root, "absent", "meminfo")).Read();

        Assert.Null(reading);
        var (plan, held) = HarnessLoop.Saturated(Work, reading, new PressureOptions());
        Assert.False(held);
        Assert.Same(Work, plan);
    }

    [Fact]
    public void OverEitherBoundNothingStartsAndThePlanSaysTheReading()
    {
        var o = new PressureOptions();

        var (memory, heldOnMemory) = HarnessLoop.Saturated(Work, new PressureReading(23.4, 5), o);
        var (cpu, heldOnCpu) = HarnessLoop.Saturated(Work, new PressureReading(0, 80), o);

        Assert.True(heldOnMemory);
        Assert.Equal(["an earlier note", "machine saturated (memory full avg60 23.4 ≥ 10) — no new job starts"], memory.Notes);
        Assert.True(heldOnCpu);
        Assert.Contains("machine saturated (cpu some avg60 80.0 ≥ 80) — no new job starts", cpu.Notes);
    }

    // The same plan, read again once the pressure fell: what fits starts.
    [Fact]
    public void BelowTheBoundsAgainTheJobsStart()
    {
        var o = new PressureOptions();
        var readings = new[] { new PressureReading(23.4, 85), new PressureReading(9.9, 79.9) };

        var starts = readings.Select(r => HarnessLoop.Saturated(Work, r, o)).Select(s => s.Held ? Array.Empty<WorkItem>() : Capacity.Pick(s.Plan.Items, new Dictionary<Resource, int>(), Room)).ToList();

        Assert.Empty(starts[0]);
        Assert.Equal(Work.Items, starts[1]);
    }

    [Fact]
    public void TheBoundsAreSettings()
    {
        var o = new PressureOptions { MemoryFull = 30, CpuSome = 95 };

        Assert.Null(o.Saturated(new PressureReading(23.4, 85)));
        Assert.Equal("memory full avg60 30.0 ≥ 30", o.Saturated(new PressureReading(30, 0)));
        Assert.Equal(10, new HarnessOptions().Pressure.MemoryFull);
        Assert.Equal(80, new HarnessOptions().Pressure.CpuSome);
    }

    [Fact]
    public void TheMemoryIsReadInMegabytes()
    {
        File.WriteAllText(Path.Combine(_root, "meminfo"), "MemTotal:       32768000 kB\nMemFree:         1024000 kB\nMemAvailable:    8192000 kB\nSwapTotal:      16777216 kB\n");

        Assert.Equal(new PressureReading(null, null, 8000, 32000), new ProcPressure(Path.Combine(_root, "absent"), Path.Combine(_root, "meminfo")).Read());
    }

    [Fact]
    public void UnderTheMemoryFloorNothingStarts()
    {
        var o = new PressureOptions();

        var (plan, held) = HarnessLoop.Saturated(Work, new PressureReading(0, 0, 3500, 32000), o);

        Assert.True(held);
        Assert.Contains("machine saturated (memory available MB 3500 < 4096) — no new job starts", plan.Notes);
        Assert.Null(o.Saturated(new PressureReading(0, 0, 4096, 32000)));
    }

    // A build takes NodeMb at each of its nodes: a machine grants the turns its memory beyond the floor
    // holds, never fewer than one nor more than Builds.
    [Theory]
    [InlineData(16384, 4, 1)]
    [InlineData(32000, 4, 2)]
    [InlineData(32000, 2, 3)]
    [InlineData(32000, 1, 3)]
    [InlineData(49152, 2, 3)]
    [InlineData(4096, 4, 1)]
    public void TheBuildTurnsAreWhatTheMemoryHolds(double totalMb, int nodes, int turns)
    {
        Assert.Equal(turns, new PressureOptions().Turns(3, nodes, 0, new PressureReading(0, 0, totalMb, totalMb)));
    }

    // The width gives way only where not even one build at BuildNodes fits, and never under one node.
    [Theory]
    [InlineData(2048.0, 4, 1)]
    [InlineData(7944.0, 4, 1)]
    [InlineData(10240.0, 4, 2)]
    [InlineData(16383.0, 4, 3)]
    [InlineData(16384.0, 4, 4)]
    [InlineData(49152.0, 4, 4)]
    [InlineData(10240.0, 1, 1)]
    [InlineData(null, 4, 4)]
    public void ABuildIsNoWiderThanTheMemoryHolds(double? totalMb, int nodes, int width)
    {
        Assert.Equal(width, new PressureOptions().Width(nodes, totalMb is { } total ? new PressureReading(0, 0, total, total) : null));
        Assert.Equal(nodes, new PressureOptions().Width(nodes, new PressureReading(0, 0)));
    }

    // The builds the harness runs itself, the default repository's and another's, take that width.
    [Theory]
    [InlineData(7944, "-maxcpucount:1")]
    [InlineData(16384, "-maxcpucount:4")]
    public void TheHarnessOwnBuildsRunAtTheWidthTheMemoryHolds(double totalMb, string width)
    {
        var o = new HarnessOptions
        {
            Repositories =
            [
                new RepositoryOptions { Name = "acme/app", Build = new BuildOptions { Solution = "S.sln" } },
                new RepositoryOptions { Name = "acme/lib", Label = "area:lib", Build = new BuildOptions { Solution = "L.sln" } },
            ],
        };
        var repos = o.Repositories.Select(r => (Repo: (IRepository)new GitHubRepository(null!, r, o.Names(), "t"), Options: r)).ToList();
        var ctx = new JobContext(new MemoryBoard(), new RepositorySet([.. repos]), new Dictionary<string, Workspace>(), new NoAgent(), o, [], NullLoggerFactory.Instance, new BuildLeases(1))
        {
            Pressure = new FixedPressure(new PressureReading(0, 0, totalMb, totalMb)),
        };

        foreach (var (repo, _) in repos)
        {
            var builder = Assert.IsType<DotNetBuilder>(ctx.BuilderOf(repo));
            Assert.Equal(width, builder.PublishArgs("src/App/App.csproj", "1.4.0", "/work/publish/app")[^1]);
        }
    }

    // Under the floor no turn is granted beyond those held, and one always is, so a lane is never stuck.
    [Fact]
    public void UnderTheFloorTheTurnsHeldAreTheLimit()
    {
        var o = new PressureOptions();
        var low = new PressureReading(0, 0, 2048, 49152);

        Assert.Equal(2, o.Turns(3, 2, 2, low));
        Assert.Equal(1, o.Turns(3, 2, 0, low));
        Assert.Equal(3, o.Turns(3, 2, 0, null));
        Assert.Equal(4096, new HarnessOptions().Pressure.MemoryFloorMb);
        Assert.Equal(3072, new HarnessOptions().Pressure.NodeMb);
    }

    // The building stories held by the turns are said with both numbers; with none held the plan is left as it was.
    [Fact]
    public void TheStoriesTheTurnsHoldBackAreSaidWithBothNumbers()
    {
        var limits = Room with { Builds = 1, Stories = 2 };

        var held = HarnessLoop.Unserved(Work, [new WorkItem(WorkKind.Dev, 7, null, "p1", "p1"), new WorkItem(WorkKind.Dev, 8, null, "rest", "rest")], 3, limits);

        Assert.Equal(["an earlier note", "3 building stories here, and its 1 build turn(s) serve 2 at most: no new story starts — #7 would be next"], held.Notes);
        Assert.Same(Work, HarnessLoop.Unserved(Work, [], 3, limits));
        Assert.Equal(2, new HarnessOptions().StoriesPerTurn);
    }
}
