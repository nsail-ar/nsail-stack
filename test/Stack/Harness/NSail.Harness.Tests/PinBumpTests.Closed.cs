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

        Assert.Equal($"pin to {Version} at {bench.Sha[..8]} \u2014 its PR closed unmerged, ended", outcome.Summary);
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
            repo!.IsMerged = true;
            repo.IsOpen = false;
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
            while (repo.FailedReads == 0) await Task.Delay(10, ct);
            repo.Unreadable = false;
        }));
        repo = bench.Repo;

        var outcome = await bench.Run();

        Assert.True(bench.Repo.FailedReads > 0);
        Assert.Contains("landed", outcome.Summary);
        Assert.Single(bench.Repo.Merges);
    }

    [Fact]
    public async Task APinClosedUnmergedWhileItsRedsRunAgainOnMainSaysNothing()
    {
        BumpRepo? repo = null;
        var red = "NSail.Optical.E2E.Tests.Checkout.Pays";
        using var bench = await Bench.Of(new SaidBuilder(RedRun(red), AllRan, OnMain(), rerun: async ct =>
        {
            repo!.IsOpen = false;
            await Task.Delay(TimeSpan.FromMinutes(5), ct);
        }));
        repo = bench.Repo;

        var outcome = await bench.Run().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.EndsWith("its PR closed unmerged, ended", outcome.Summary);
        Assert.Single(bench.Builder.Again);
        Assert.Empty(bench.Repo.Said);
        Assert.Empty(bench.Board.Cards);
        Assert.Equal(0, bench.Leases.Held);
    }

    [Fact]
    public async Task APinClosedUnmergedBetweenTwoReadsSaysNothing()
    {
        BumpRepo? repo = null;
        using var bench = await Bench.Of(new SaidBuilder(Green(), AllRan, OnMain(), _ =>
        {
            repo!.IsOpen = false;
            return Task.CompletedTask;
        }));
        repo = bench.Repo;
        bench.Watch = TimeSpan.FromHours(1);

        var outcome = await bench.Run();

        Assert.EndsWith("its PR closed unmerged, ended", outcome.Summary);
        Assert.Empty(bench.Repo.Said);
        Assert.Empty(bench.Repo.Merges);
    }
}
