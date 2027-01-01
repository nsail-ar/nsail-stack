// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

public class BuildLeasesTests
{
    static readonly TimeSpan Soon = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task TurnsUpToTheLimitAreGrantedAtOnce()
    {
        var leases = new BuildLeases(2);

        await leases.Acquire("a", 5, default);
        await leases.Acquire("b", 5, default);

        Assert.Equal(2, leases.Held);
        Assert.Equal(0, leases.Waiting);
    }

    [Fact]
    public async Task AFreedTurnGoesToTheMostUrgentWaiterNotTheFirstToAsk()
    {
        var leases = new BuildLeases(1);
        var first = await leases.Acquire("holder", 5, default);
        var lazy = leases.Acquire("rest", 9, default);
        var urgent = leases.Acquire("red", 0, default);
        var middle = leases.Acquire("round", 3, default);

        Assert.Equal(3, leases.Waiting);
        leases.Release(first.Id);
        Assert.Equal("red", (await urgent.WaitAsync(Soon)).Holder);
        Assert.False(lazy.IsCompleted);
        Assert.False(middle.IsCompleted);
    }

    [Fact]
    public async Task EqualUrgencyKeepsTheOrderOfArrival()
    {
        var leases = new BuildLeases(1);
        var held = await leases.Acquire("holder", 1, default);
        var a = leases.Acquire("a", 4, default);
        var b = leases.Acquire("b", 4, default);

        leases.Release(held.Id);

        Assert.Equal("a", (await a.WaitAsync(Soon)).Holder);
        Assert.False(b.IsCompleted);
    }

    [Fact]
    public async Task AWaiterPastTheBoundIsGrantedBeforeANewerGateOfBetterRank()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("holder", 1, BuildTurn.Gate, default, t0);
        var lane = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0);
        var later = t0 + BuildLeases.Aged + TimeSpan.FromMinutes(1);
        var gate = leases.Acquire("gate", 1, BuildTurn.Gate, default, later);

        leases.Release(held.Id, later);

        Assert.Equal("rest", (await lane.WaitAsync(Soon)).Holder);
        Assert.False(gate.IsCompleted);
    }

    [Fact]
    public async Task UnderTheBoundTheBetterRankStillGoesFirst()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("holder", 1, BuildTurn.Gate, default, t0);
        var lane = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0);
        var later = t0 + BuildLeases.Aged - TimeSpan.FromMinutes(1);
        var gate = leases.Acquire("gate", 1, BuildTurn.Gate, default, later);

        leases.Release(held.Id, later);

        Assert.Equal("gate", (await gate.WaitAsync(Soon)).Holder);
        Assert.False(lane.IsCompleted);
    }

    [Fact]
    public async Task AgedWaitersGoOldestFirst()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("holder", 1, default);
        var younger = leases.Acquire("younger", 3, BuildTurn.Lane, default, t0 + TimeSpan.FromMinutes(5));
        var older = leases.Acquire("older", 9, BuildTurn.Lane, default, t0);

        leases.Release(held.Id, t0 + BuildLeases.Aged + TimeSpan.FromMinutes(10));

        Assert.Equal("older", (await older.WaitAsync(Soon)).Holder);
        Assert.False(younger.IsCompleted);
    }

    // A seat's shell cuts a `dotnet` that waits too long; the retry is still as old as the first ask.
    [Fact]
    public async Task AHolderWhoseWaitIsCutKeepsItsAgeAndPassesANewerGate()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("holder", 1, BuildTurn.Gate, default, t0);
        using (var cut = new CancellationTokenSource())
        {
            var first = leases.Acquire("rest", 9, BuildTurn.Lane, cut.Token, t0);
            await cut.CancelAsync();
            await Assert.ThrowsAsync<TaskCanceledException>(() => first);
        }
        var retry = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0 + TimeSpan.FromMinutes(12));
        var gate = leases.Acquire("gate", 1, BuildTurn.Gate, default, t0 + TimeSpan.FromMinutes(12));

        leases.Release(held.Id, t0 + BuildLeases.Aged + TimeSpan.FromMinutes(1));

        Assert.Equal("rest", (await retry.WaitAsync(Soon)).Holder);
        Assert.False(gate.IsCompleted);
    }

    [Fact]
    public async Task AGrantMakesTheHoldersNextAskYoung()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var first = await leases.Acquire("rest", 9, BuildTurn.Lane, default, t0);
        leases.Release(first.Id, t0 + TimeSpan.FromMinutes(1));
        var held = await leases.Acquire("holder", 1, BuildTurn.Gate, default, t0 + TimeSpan.FromMinutes(19));
        var again = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0 + TimeSpan.FromMinutes(20));
        var gate = leases.Acquire("gate", 1, BuildTurn.Gate, default, t0 + TimeSpan.FromMinutes(20));

        leases.Release(held.Id, t0 + TimeSpan.FromMinutes(21));

        Assert.Equal("gate", (await gate.WaitAsync(Soon)).Holder);
        Assert.False(again.IsCompleted);
    }

    [Fact]
    public async Task ReleaseHolderForgetsTheHoldersAge()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("holder", 1, BuildTurn.Gate, default, t0);
        using (var cut = new CancellationTokenSource())
        {
            var first = leases.Acquire("rest", 9, BuildTurn.Lane, cut.Token, t0);
            await cut.CancelAsync();
            await Assert.ThrowsAsync<TaskCanceledException>(() => first);
        }
        leases.ReleaseHolder("rest", t0 + TimeSpan.FromMinutes(1));
        var again = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0 + TimeSpan.FromMinutes(20));
        var gate = leases.Acquire("gate", 1, BuildTurn.Gate, default, t0 + TimeSpan.FromMinutes(20));

        leases.Release(held.Id, t0 + TimeSpan.FromMinutes(21));

        Assert.Equal("gate", (await gate.WaitAsync(Soon)).Holder);
        Assert.False(again.IsCompleted);
    }

    [Fact]
    public async Task ASweepForgetsTheAgeOfAHolderThatNeitherWaitsNorHolds()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("holder", 1, BuildTurn.Gate, default, t0);
        using (var cut = new CancellationTokenSource())
        {
            var first = leases.Acquire("rest", 9, BuildTurn.Lane, cut.Token, t0);
            await cut.CancelAsync();
            await Assert.ThrowsAsync<TaskCanceledException>(() => first);
        }
        var late = t0 + 2 * BuildLeases.Aged + TimeSpan.FromMinutes(1);
        leases.Sweep(TimeSpan.FromHours(10), late);
        var again = leases.Acquire("rest", 9, BuildTurn.Lane, default, late);
        var gate = leases.Acquire("gate", 1, BuildTurn.Gate, default, late);

        leases.Release(held.Id, late + TimeSpan.FromMinutes(1));

        Assert.Equal("gate", (await gate.WaitAsync(Soon)).Holder);
        Assert.False(again.IsCompleted);
    }

    [Fact]
    public async Task ASuiteIsStillAloneAgainstGatesWithAnAgedLaneInLine()
    {
        var leases = new BuildLeases(2);
        var t0 = DateTimeOffset.UtcNow;
        var gateHeld = await leases.Acquire("gate-held", 1, BuildTurn.Gate, default, t0);
        var laneHeld = await leases.Acquire("lane-held", 5, BuildTurn.Lane, default, t0);
        var suite = leases.Acquire("release-optical", 5, BuildTurn.Suite, default, t0);
        var gate = leases.Acquire("gate", 1, BuildTurn.Gate, default, t0);
        var lane = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0);
        var later = t0 + BuildLeases.Aged + TimeSpan.FromMinutes(5);

        leases.Release(laneHeld.Id, later);
        Assert.Equal("rest", (await lane.WaitAsync(Soon)).Holder);
        Assert.False(suite.IsCompleted);
        Assert.False(gate.IsCompleted);

        leases.Release(gateHeld.Id, later);
        Assert.Equal("release-optical", (await suite.WaitAsync(Soon)).Holder);
        Assert.False(gate.IsCompleted);
    }

    [Fact]
    public async Task AReleaseTakesTheFirstTurnFreedBeforeAnAgedHolderAndABetterRank()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("dev-1", 5, BuildTurn.Lane, default, t0);
        var aged = leases.Acquire("dev-2", 5, BuildTurn.Lane, default, t0);
        var later = t0 + BuildLeases.Aged + TimeSpan.FromMinutes(5);
        var release = leases.Acquire("release-ops", 5, BuildTurn.Release, default, later);
        var better = leases.Acquire("dev-3", 0, BuildTurn.Lane, default, later);

        leases.Release(held.Id, later);

        var turn = await release.WaitAsync(Soon);
        Assert.False(aged.IsCompleted);
        Assert.False(better.IsCompleted);
        leases.Release(turn.Id, later);
        Assert.Equal("dev-2", (await aged.WaitAsync(Soon)).Holder);
    }

    // What it waits for is the gates that already run: the lanes take the other turns meanwhile, and no gate enters.
    [Fact]
    public async Task AReleaseWaitsOnceForTheGatesThatRunAndHoldsTheNextOnesBack()
    {
        var leases = new BuildLeases(2);
        var running = await leases.Acquire("gate-a", 3, BuildTurn.Gate, default);
        var release = leases.Acquire("release-ops", 5, BuildTurn.Release, default);
        var gate = leases.Acquire("gate-b", 0, BuildTurn.Gate, default);
        var lane = await leases.Acquire("dev-1", 9, BuildTurn.Lane, default).WaitAsync(Soon);

        Assert.False(release.IsCompleted);
        leases.Release(running.Id);
        var turn = await release.WaitAsync(Soon);
        leases.Release(lane.Id);

        Assert.False(gate.IsCompleted);
        await leases.Acquire("dev-2", 9, BuildTurn.Lane, default).WaitAsync(Soon);
        leases.Release(turn.Id);
        Assert.Equal("gate-b", (await gate.WaitAsync(Soon)).Holder);
    }

    [Fact]
    public async Task ACancelledWaitLeavesTheLineAndTakesNothing()
    {
        var leases = new BuildLeases(1);
        var held = await leases.Acquire("holder", 1, default);
        using var cts = new CancellationTokenSource();
        var gone = leases.Acquire("gone", 0, cts.Token);
        var stays = leases.Acquire("stays", 5, default);

        await cts.CancelAsync();
        await Assert.ThrowsAsync<TaskCanceledException>(() => gone);
        leases.Release(held.Id);

        Assert.Equal("stays", (await stays.WaitAsync(Soon)).Holder);
        Assert.Equal(1, leases.Held);
    }

    [Fact]
    public async Task ReleasingTwiceIsHarmless()
    {
        var leases = new BuildLeases(1);
        var l = await leases.Acquire("a", 1, default);

        Assert.True(leases.Release(l.Id));
        Assert.False(leases.Release(l.Id));
        Assert.Equal(0, leases.Held);
    }

    [Fact]
    public void ALimitBelowOneStillGrantsOne()
    {
        Assert.Equal(1, new BuildLeases(0).Limit);
    }

    [Fact]
    public async Task ASweepLeavesATurnInsideTheLongestStepAndReturnsADeadOne()
    {
        var leases = new BuildLeases(1);
        await leases.Acquire("release", 5, default);
        var age = HarnessLoop.TurnAge(SampleWorkers.Workers);

        Assert.True(age >= TimeSpan.FromMinutes(150));
        Assert.True(age >= TimeSpan.FromMinutes(SampleWorkers.Workers.Where(w => w.Kind == WorkKind.Main).Max(w => (w.Options.Minutes ?? w.Type.Minutes) * 2)));
        Assert.Equal(0, leases.Sweep(age, DateTimeOffset.UtcNow.AddMinutes(90)));
        Assert.Equal(1, leases.Held);
        Assert.Equal(1, leases.Sweep(age, DateTimeOffset.UtcNow.AddMinutes(400)));
        Assert.Equal(0, leases.Held);
    }

    // A pin's gate holds its turn past the longest step by its browser suites' time: the sweep leaves it that long.
    [Fact]
    public async Task ATurnAskedBeyondTheLongestStepOutlastsTheSweepByThatMuch()
    {
        var leases = new BuildLeases(1);
        await leases.Acquire("pin", 5, BuildTurn.Suite, default, beyond: TimeSpan.FromHours(3));
        var age = HarnessLoop.TurnAge(SampleWorkers.Workers);

        Assert.Equal(0, leases.Sweep(age, DateTimeOffset.UtcNow.Add(age).AddMinutes(1)));
        Assert.Equal(0, leases.Sweep(age, DateTimeOffset.UtcNow.Add(age).AddHours(2)));
        Assert.Equal(1, leases.Held);
        Assert.Equal(1, leases.Sweep(age, DateTimeOffset.UtcNow.Add(age).AddHours(3).AddMinutes(1)));
    }

    [Fact]
    public async Task ATurnWhoseProcessIsGoneGoesToTheNextInLine()
    {
        var leases = new BuildLeases(3);
        var killed = await leases.Acquire("dev-1", 9, BuildTurn.Lane, default, pid: 101);
        await leases.Acquire("dev-2", 9, BuildTurn.Lane, default, pid: 202);
        await leases.Acquire("gate", 1, BuildTurn.Gate, default);
        var waiting = leases.Acquire("dev-3", 9, BuildTurn.Lane, default, pid: 303);

        // A turn asked with no process (a job's own) is the job's to give back, whatever is alive.
        Assert.Equal(1, leases.SweepDead(pid => pid != killed.Pid));

        Assert.Equal("dev-3", (await waiting.WaitAsync(Soon)).Holder);
        Assert.Equal(3, leases.Held);
        Assert.Equal(0, leases.SweepDead(_ => true));
    }

    [Fact]
    public async Task AGateIsNotGrantedWhileAReleaseSuiteHoldsATurn()
    {
        var leases = new BuildLeases(3);
        var suite = await leases.Acquire("release-optical", 5, BuildTurn.Suite, default);

        var gate = leases.Acquire("gate-main", 0, BuildTurn.Gate, default);
        var lane = leases.Acquire("dev-7", 4, default);

        Assert.Equal("dev-7", (await lane.WaitAsync(Soon)).Holder);
        Assert.False(gate.IsCompleted);
        Assert.True(leases.Waits("gate-main"));
        leases.Release(suite.Id);
        Assert.Equal("gate-main", (await gate.WaitAsync(Soon)).Holder);
    }

    [Fact]
    public async Task AWaitingSuiteTakesOnlyTheGatesHeldBackAndNoLaterGateGoesAhead()
    {
        var leases = new BuildLeases(3);
        var a = await leases.Acquire("gate-a", 3, BuildTurn.Gate, default);
        var b = await leases.Acquire("gate-b", 3, BuildTurn.Gate, default);

        var suite = leases.Acquire("release-optical", 5, BuildTurn.Suite, default);
        var later = leases.Acquire("gate-c", 0, BuildTurn.Gate, default);

        Assert.False(suite.IsCompleted);
        Assert.False(later.IsCompleted);
        leases.Release(a.Id);
        Assert.False(suite.IsCompleted);
        Assert.False(later.IsCompleted);
        leases.Release(b.Id);
        var held = await suite.WaitAsync(Soon);
        Assert.Equal("release-optical", held.Holder);
        Assert.False(later.IsCompleted);
        leases.Release(held.Id);
        Assert.Equal("gate-c", (await later.WaitAsync(Soon)).Holder);
    }

    [Fact]
    public async Task ACancelledSuiteWaitLetsTheGatesBehindItIn()
    {
        var leases = new BuildLeases(2);
        var held = await leases.Acquire("gate-a", 3, BuildTurn.Gate, default);
        using var cts = new CancellationTokenSource();
        var suite = leases.Acquire("release-optical", 5, BuildTurn.Suite, cts.Token);
        var gate = leases.Acquire("gate-b", 3, BuildTurn.Gate, default);

        Assert.False(gate.IsCompleted);
        await cts.CancelAsync();
        await Assert.ThrowsAsync<TaskCanceledException>(() => suite);

        Assert.Equal("gate-b", (await gate.WaitAsync(Soon)).Holder);
        Assert.Equal(2, leases.Held);
        leases.Release(held.Id);
    }

    [Fact]
    public async Task ASweepLeavesAGateWaitingBehindASuiteInLine()
    {
        var leases = new BuildLeases(2);
        await leases.Acquire("release-optical", 5, BuildTurn.Suite, default);
        var gate = leases.Acquire("gate-main", 0, BuildTurn.Gate, default);
        var age = HarnessLoop.TurnAge(SampleWorkers.Workers);

        Assert.Equal(0, leases.Sweep(age, DateTimeOffset.UtcNow.AddMinutes(90)));
        Assert.True(leases.Waits("gate-main"));
        Assert.Equal(1, leases.Sweep(age, DateTimeOffset.UtcNow.Add(age).AddMinutes(1)));
        Assert.Equal("gate-main", (await gate.WaitAsync(Soon)).Holder);
        Assert.Equal(1, leases.Held);
    }

    // A gate's build starves a suite's browser timing even where the gate opens no database.
    [Fact]
    public async Task AGateWaitsForASuiteWhateverTheBuildNames()
    {
        var leases = new BuildLeases(2);
        var suite = await leases.Acquire("release-integration", 5, BuildTurn.Suite, default).WaitAsync(Soon);
        var gate = leases.Acquire("gate-7", 0, BuildTurn.Gate, default);
        var lane = await leases.Acquire("story-1", 9, BuildTurn.Lane, default).WaitAsync(Soon);

        Assert.True(leases.Waits("gate-7"));
        Assert.False(gate.IsCompleted);
        leases.Release(lane.Id);
        Assert.False(gate.IsCompleted);
        leases.Release(suite.Id);
        Assert.Equal("gate-7", (await gate.WaitAsync(Soon)).Holder);
    }

    [Fact]
    public void AReleaseThatOpensNoBrowserTakesNoBrowserTurn()
    {
        var limits = new Limits(Agents: 5, Builds: 3, Browsers: 1);
        WorkItem Cut(string product, bool browserless = false) => new(WorkKind.Release, null, null, "release", "the day's cut", $"release-{product}.yml", ProductName: product, Browserless: browserless);

        var picked = Capacity.Pick([Cut("integration", browserless: true), Cut("web"), Cut("api")], new Dictionary<Resource, int>(), limits);

        Assert.Equal(["integration", "web"], picked.Select(i => i.Product));
        Assert.Equal([Resource.Build], Capacity.Needs(picked[0]));
    }

    [Fact]
    public void ACutThatNeedsASuiteWaitsForItsGreenOfTheDay()
    {
        var fired = DateTimeOffset.UtcNow.AddMinutes(-200);
        StatusMark Said(string sha, bool ok, int minutes) => new(sha, Markers.SuiteContext("integration"), ok, fired.AddMinutes(minutes));

        string? Why(string? needs, params StatusMark[] marks)
        {
            return HarnessLoop.NeedWaits(marks, needs, fired, TimeZoneInfo.Utc);
        }
        var none = $"no verdict since the firing at {fired:HH:mm}";

        Assert.Null(Why(null));
        Assert.Null(Why("Integration", Said("b", true, 60)));
        Assert.Equal(none, Why("Integration"));
        Assert.Equal("red at bbbbbbbb", Why("Integration", Said("bbbbbbbbbbbb", false, 60)));
        // Yesterday's green is not the day's; a red on a newer commit hides the green under it.
        Assert.Equal(none, Why("Integration", Said("a", true, -600)));
        Assert.Equal("red at b", Why("Integration", Said("b", false, 60), Said("a", true, 30)));
    }

    [Fact]
    public void ACutHeldByAnotherHarnessIsNotDueUntilItsClaimLapsesOrIsLetGo()
    {
        var worker = SampleWorkers.Workers.First(w => w.Kind == WorkKind.Release && w.Options.Product is not null);
        var p = worker.Options.Product!.ToLowerInvariant();
        var fired = DateTimeOffset.UtcNow.AddMinutes(-200);
        var now = fired.AddMinutes(200);
        StatusMark Held(bool ok, int minutes) => new("c", Markers.HeldContext(p), ok, fired.AddMinutes(minutes));

        Assert.True(HarnessLoop.CutHeld([Held(false, 190)], p, fired, now));
        Assert.False(HarnessLoop.CutHeld([Held(false, 10)], p, fired, now));
        Assert.False(HarnessLoop.CutHeld([Held(false, 150), Held(true, 160)], p, fired, now));
        Assert.False(HarnessLoop.CutHeld([], p, fired, now));
        Assert.True(HarnessLoop.CutHeld([Held(true, 100), Held(false, 195)], p, fired, now));
    }

    // A voyage may give up asking long before it ends: what it never got is still known, from its first request, past
    // the sweep that forgets its place in the line.
    [Fact]
    public async Task AnUnansweredRequestIsKnownPastTheSweepUntilAGrantOrTheJobsEnd()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("gate", 1, BuildTurn.Gate, default, t0);
        foreach (var minute in new[] { 1, 12 })
        {
            using var cut = new CancellationTokenSource();
            var asked = leases.Acquire("rest", 9, BuildTurn.Lane, cut.Token, t0.AddMinutes(minute));
            await cut.CancelAsync();
            await Assert.ThrowsAsync<TaskCanceledException>(() => asked);
        }

        leases.Sweep(TimeSpan.FromHours(10), t0.AddHours(2));

        Assert.Equal(t0.AddMinutes(1), leases.UnansweredSince("rest"));
        Assert.Null(leases.UnansweredSince("gate"));

        var again = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0.AddHours(3));
        leases.Release(held.Id, t0.AddHours(3));
        await again.WaitAsync(Soon);
        Assert.Null(leases.UnansweredSince("rest"));

        _ = leases.Acquire("other", 9, BuildTurn.Lane, default, t0.AddHours(4));
        leases.ReleaseHolder("other");
        Assert.Null(leases.UnansweredSince("other"));
    }

    // Two requests of one holder at once: the grant of the first leaves the second unanswered, from its own ask.
    [Fact]
    public async Task AGrantLeavesTheHoldersOtherRequestUnanswered()
    {
        var leases = new BuildLeases(1);
        var t0 = DateTimeOffset.UtcNow;
        var held = await leases.Acquire("gate", 1, BuildTurn.Gate, default, t0);
        var first = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0.AddMinutes(1));
        var second = leases.Acquire("rest", 9, BuildTurn.Lane, default, t0.AddMinutes(5));

        leases.Release(held.Id, t0.AddMinutes(6));

        await first.WaitAsync(Soon);
        Assert.False(second.IsCompleted);
        Assert.Equal(t0.AddMinutes(5), leases.UnansweredSince("rest"));
    }
}
