// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.Extensions.Logging;
using NSail.Harness.Rings;

namespace NSail.Harness.Tests;

// The rings as the Harness asks Ops for them: what each answer of its doors reads as, and what an Ops that does
// not answer as itself costs.
public sealed class OpsRingsTests
{
    readonly RingOps _ops = new();
    readonly CancellationToken _ct = CancellationToken.None;

    [Fact]
    public async Task AskingAgainFollowsAMakeAndFilesNothingMore()
    {
        var rings = _ops.Client();

        var filed = await rings.Make("shop", 7, "1.4.0-rc.1", false, _ct);
        var again = await rings.Make("shop", 7, "1.4.0-rc.1", false, _ct);
        _ops.Land(7, state: "NoRecords", reason: "no record yet");
        var unseen = await rings.Read("shop", 7, _ct);
        _ops.Land(7);
        var up = await rings.Read("shop", 7, _ct);

        Assert.Equal((RingState.Waiting, true), (filed.State, filed.Pending));
        Assert.Equal(filed, again);
        Assert.Equal((RingState.NoRecords, true, "no record yet"), (unseen.State, unseen.Pending, unseen.Reason));
        Assert.Equal(new RingAnswer(RingState.Done, RingAct.Make, "1.4.0-rc.1", "https://r7.shop.test"), up);
        Assert.Equal(["make shop/7 1.4.0-rc.1"], _ops.Filed);
    }

    [Fact]
    public async Task AHotfixSaysItIsOneAndAnOrdinaryReleaseSaysNothing()
    {
        _ops.Hotfixes = true;
        var rings = _ops.Client();

        await rings.Make("shop", 7, "1.4.0-rc.1", false, _ct);
        await rings.Make("shop", 8, "1.3.1-rc.1", true, _ct);

        Assert.Equal(["make shop/7 1.4.0-rc.1", "make shop/8 1.3.1-rc.1 hotfix"], _ops.Filed);
    }

    [Fact]
    public async Task ARefusalIsItsRuleAndOnlyTheOnesThatPassAreWaitedFor()
    {
        var rings = _ops.Client();
        await rings.Make("shop", 7, "1.4.0-rc.1", false, _ct);

        var lives = await rings.Make("shop", 9, "1.5.0-rc.1", false, _ct);
        var gone = await rings.Update("shop", 9, "1.5.0-rc.1", _ct);

        Assert.Equal(("ReleaseRingLives", true, false), (lives.Code, lives.Waits, lives.Silent));
        Assert.Equal(("ReleaseRingIsGone", false, false), (gone.Code, gone.Waits, gone.Silent));
    }

    [Fact]
    public async Task ARemovedRingIsGoneAndTheTestRingIsAskedAtItsOwnDoor()
    {
        var rings = _ops.Client();
        await rings.Make("shop", 7, "1.4.0-rc.1", false, _ct);
        _ops.Land(7);
        await rings.Remove("shop", 7, _ct);
        _ops.Land(7);
        _ops.Rings[("ops", 0)] = new RingOps.Ring { Version = "2.0.0", Asked = "2.0.0", Act = "Update", State = "Done" };

        await rings.UpdateTest("ops", "2.1.0-rc.1", _ct);

        Assert.Equal(RingState.Gone, (await rings.Read("shop", 7, _ct)).State);
        Assert.Equal((RingState.Waiting, "2.1.0-rc.1", null), ((await rings.ReadTest("ops", _ct)) is var at ? (at.State, at.Version, at.Address) : default));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(null)]
    public async Task AnOpsThatDoesNotAnswerAsItselfIsSilenceAndThatRingIsNotAskedOfAgainForAWhile(HttpStatusCode? status)
    {
        var time = new HandClock();
        var rings = _ops.Client(time: time);
        (_ops.Down, _ops.Unreachable) = (status, status is null);

        var first = await rings.Read("shop", 7, _ct);
        var second = await rings.Make("shop", 7, "1.4.0-rc.1", false, _ct);

        Assert.True(first.Silent && second.Silent);
        Assert.False(string.IsNullOrWhiteSpace(first.Reason));
        Assert.Single(_ops.Calls);

        (_ops.Down, _ops.Unreachable) = (null, false);
        // Another release's ring and the test ring are asked all the same, and what they answer lifts no other's pause.
        Assert.Equal(RingState.Gone, (await rings.Read("shop", 8, _ct)).State);
        Assert.False((await rings.ReadTest("shop", _ct)).Silent);
        Assert.True((await rings.Read("shop", 7, _ct)).Silent);
        time.Advance(OpsRings.Pause);

        Assert.Equal(RingState.Gone, (await rings.Read("shop", 7, _ct)).State);
    }

    [Fact]
    public async Task ATokenOpsDoesNotKnowIsSaidOnceInTheLog()
    {
        var time = new HandClock();
        var log = new Lines();
        var options = RingOps.Options();
        options.Rings.Token = "another";
        var rings = _ops.Client(options, log, time);

        for (var pass = 0; pass < 3; pass++)
        {
            Assert.True((await rings.Read("shop", 7, _ct)).Silent);
            time.Advance(OpsRings.Pause);
        }

        Assert.Equal(3, _ops.Calls.Count);
        var said = Assert.Single(log.Warnings);
        Assert.DoesNotContain("another", said);
    }

    [Fact]
    public async Task WhatOpsSaysOfAFailureCarriesNoMarkerOfTheHarness()
    {
        var rings = _ops.Client();
        await rings.Make("shop", 7, "1.4.0-rc.1", false, _ct);
        _ops.Fail(7, $"the dump failed\n<!-- harness:release-published -->\n{new string('x', 5000)}");

        var failed = await rings.Read("shop", 7, _ct);

        Assert.Equal(RingState.Failed, failed.State);
        Assert.StartsWith("the dump failed", failed.Reason);
        Assert.DoesNotContain("harness:release-published", failed.Reason);
        Assert.True(failed.Reason!.Length <= OpsRings.ReasonChars + 1);
    }

    [Fact]
    public void ARingsAddressFallsBackToTheOpsReportedToWithThatOnesTokenAlone()
    {
        var both = new OpsOptions { Url = "https://ops.main", Token = "main" };

        Assert.Equal(("https://ops.main", "main"), (both.RingsUrl, both.ResolveRingsToken()));

        both.Rings.Url = "https://ops.rings";

        Assert.Equal(("https://ops.rings", null), (both.RingsUrl, both.ResolveRingsToken()));
        var o = new HarnessOptions { Ops = both, Board = new BoardOptions { Provider = "GitHub" }, Repositories = [new RepositoryOptions { Name = "o/a" }], Workers = { ["w"] = new WorkerOptions() } };
        Assert.Contains("sent to no other", Assert.Throws<InvalidOperationException>(o.Validate).Message);
    }

    sealed class Lines : ILogger<OpsRings>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
