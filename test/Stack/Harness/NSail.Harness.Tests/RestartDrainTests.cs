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
