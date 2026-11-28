// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Tests;

// A restart's drain: as long as the jobs running when it was asked may last, and open meanwhile to
// whatever ends before them.
public class RestartDrainTests
{
    static readonly DateTimeOffset Now = new(2026, 11, 28, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheDrainEndsWhenTheLastRunningJobMayEndAtTheLatest()
    {
        (DateTimeOffset, TimeSpan)[] running =
        [
            (Now.AddMinutes(-100), TimeSpan.FromMinutes(240)),
            (Now.AddMinutes(-10), TimeSpan.FromMinutes(45)),
        ];

        Assert.Equal(Now.AddMinutes(140), HarnessLoop.DrainEnd(running, Now));
        Assert.Equal(Now, HarnessLoop.DrainEnd([], Now));
        // A job past its own limit holds nothing beyond now.
        Assert.Equal(Now, HarnessLoop.DrainEnd([(Now.AddMinutes(-300), TimeSpan.FromMinutes(240))], Now));
    }

    // A product's cut runs under one lock across the fleet, named by the product, however it was planned.
    [Fact]
    public void ACutIsLockedByItsProductAndNothingElseIs()
    {
        var cut = new WorkItem(WorkKind.Release, null, null, "release", "the day's cut", "release-web.yml", ProductName: "Web");
        var fix = cut with { Story = 12, Why = "the red fix #12 merged" };
        var check = new WorkItem(WorkKind.Release, null, null, "release", "a hand", "suite:integration", ProductName: "Integration");

        Assert.Equal("release-web", HarnessLoop.CutOf(cut));
        Assert.Equal("release-web", HarnessLoop.CutOf(fix));
        Assert.Equal("release-integration", HarnessLoop.CutOf(check));
        Assert.Null(HarnessLoop.CutOf(new WorkItem(WorkKind.Gate, 12, 34, "gate", "no gate at this head")));
        Assert.Null(HarnessLoop.CutOf(new WorkItem(WorkKind.Ship, null, null, "release", "web/v1 published", "release-web.yml", ProductName: "Web", Tag: "web/v1")));
    }

    [Fact]
    public void ADrainStillStartsWhatEndsBeforeItAndNothingThatWouldOutlastIt()
    {
        var by = Now.AddMinutes(140);

        Assert.True(HarnessLoop.DrainTakes(Now, TimeSpan.FromMinutes(45), by));
        Assert.True(HarnessLoop.DrainTakes(Now.AddMinutes(95), TimeSpan.FromMinutes(45), by));
        Assert.False(HarnessLoop.DrainTakes(Now.AddMinutes(96), TimeSpan.FromMinutes(45), by));
        Assert.False(HarnessLoop.DrainTakes(Now, TimeSpan.FromMinutes(240), by));
    }
}
