// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;

namespace NSail.Harness.Tests;

// A pin's whole run is cut when its PR is closed unmerged: it lands, files and says nothing.
public partial class PinBumpTests
{
    [Fact]
    public async Task APinClosedUnmergedMidSuiteEndsItsRunAndSaysNothing()
    {
        BumpRepo? repo = null;
        using var bench = await Bench.Of(new SaidBuilder(Green(), AllRan, OnMain(), async ct =>
        {
            repo!.IsOpen = false;
            await Task.Delay(TimeSpan.FromMinutes(5), ct);
        }));
        repo = bench.Repo;

        var outcome = await bench.Run().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal($"pin to {Version} at {bench.Sha} \u2014 its PR closed unmerged, ended", outcome.Summary);
        Assert.True(outcome.Idle);
        Assert.Empty(bench.Repo.Said);
        Assert.Empty(bench.Repo.Merges);
        Assert.Empty(bench.Board.Cards);
        Assert.Equal(0, bench.Leases.Held);
    }

    [Fact]
    public async Task APinMergedMidRunHasItsWholeRunFinished()
    {
        BumpRepo? repo = null;
        using var bench = await Bench.Of(new SaidBuilder(Green(), AllRan, OnMain(), async ct =>
        {
            repo!.IsOpen = false;
            repo.IsMerged = true;
            await Task.Delay(200, ct);
        }));
        repo = bench.Repo;

        var outcome = await bench.Run();

        Assert.DoesNotContain("ended", outcome.Summary);
        Assert.Equal(1, bench.Builder.Gates);
        Assert.Equal(0, bench.Leases.Held);
    }

    [Fact]
    public async Task AReadOfThePrsStateThatFailsNeverEndsTheRun()
    {
        BumpRepo? repo = null;
        using var bench = await Bench.Of(new SaidBuilder(Green(), AllRan, OnMain(), async ct =>
        {
            repo!.Unreadable = true;
            await Task.Delay(200, ct);
            repo.Unreadable = false;
        }));
        repo = bench.Repo;

        var outcome = await bench.Run();

        Assert.Contains("landed", outcome.Summary);
        Assert.Single(bench.Repo.Merges);
    }
}
